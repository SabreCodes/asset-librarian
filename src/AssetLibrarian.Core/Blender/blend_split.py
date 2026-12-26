# Asset Librarian: splits one .blend (or one FBX/OBJ file) into one FBX per model.
# Run by the app as:  blender -b <file.blend> --factory-startup --python blend_split.py -- <out_dir> <mode>
#                or:  blender -b --factory-startup --python blend_split.py -- <out_dir> <mode> <file.fbx|file.obj>
# mode: "auto" (collections if the file uses them for models, else top-level objects), "collections", "objects",
#       or "whole" (everything in one FBX, for a preview).
# Reads the .blend and writes new FBX files only. It never saves the .blend.
import bpy, json, os, re, sys

KEEP = {"MESH", "ARMATURE", "CURVE", "SURFACE", "META", "FONT", "EMPTY"}


def args():
    a = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    return (a[0] if a else os.getcwd()), (a[1] if len(a) > 1 else "auto"), (a[2] if len(a) > 2 else None)


def import_model(path):
    """Empties the startup scene, then imports one FBX or OBJ file to split."""
    for o in list(bpy.data.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    ext = os.path.splitext(path)[1].lower()
    if ext == ".fbx":
        bpy.ops.import_scene.fbx(filepath=path)
    elif ext == ".obj":
        if hasattr(bpy.ops.wm, "obj_import"):
            bpy.ops.wm.obj_import(filepath=path)
        else:
            bpy.ops.import_scene.obj(filepath=path)
    else:
        raise RuntimeError("Only .fbx and .obj files can be split this way.")
    if not bpy.data.objects:
        raise RuntimeError("Blender found nothing in " + os.path.basename(path) + ".")


def plain_colours():
    """Materials whose colour is set on a node other than Principled BSDF (a Diffuse BSDF, say) export as grey, because
    the FBX and OBJ exporters only read Principled BSDF or the material's viewport colour. Copy the node's colour into
    the viewport colour, or its picture into a Principled BSDF, in memory only: the .blend is never saved."""
    for mat in bpy.data.materials:
        try:
            if not mat.use_nodes or mat.node_tree is None:
                continue
            nodes = mat.node_tree.nodes
            if any(n.type == "BSDF_PRINCIPLED" for n in nodes):
                continue
            for n in nodes:
                if n.type in ("BSDF_DIFFUSE", "EMISSION", "BSDF_TOON", "SUBSURFACE_SCATTERING", "BSDF_GLOSSY") and "Color" in n.inputs:
                    socket = n.inputs["Color"]
                    if not socket.is_linked:
                        c = socket.default_value
                        mat.diffuse_color = (c[0], c[1], c[2], 1.0)
                        break
                    picture = socket.links[0].from_node
                    output = next((o for o in nodes if o.type == "OUTPUT_MATERIAL" and o.is_active_output), None)
                    if picture.type == "TEX_IMAGE" and picture.image and output:
                        bsdf = nodes.new("ShaderNodeBsdfPrincipled")
                        mat.node_tree.links.new(bsdf.inputs["Base Color"], picture.outputs["Color"])
                        mat.node_tree.links.new(output.inputs["Surface"], bsdf.outputs["BSDF"])
                        break
        except Exception as e:
            print("colour copy failed", mat.name, e)


def safe(name):
    s = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "_", name).strip().rstrip(".")
    return s or "_"


def descendants(o):
    out = [o]
    for c in o.children:
        out += descendants(c)
    return out


def has_geometry(objs):
    return any(o.type in ("MESH", "CURVE", "SURFACE", "META", "FONT") for o in objs)


def collection_groups(scene):
    groups = []
    for col in scene.collection.children:
        if col.hide_render and col.hide_viewport:
            continue
        objs = [o for o in col.all_objects if o.type in KEEP]
        if has_geometry(objs):
            groups.append((col.name, objs))
    return groups


def object_groups(scene):
    groups = []
    for o in scene.objects:
        if o.parent is None and o.type in KEEP:
            objs = [d for d in descendants(o) if d.type in KEEP]
            if has_geometry(objs):
                groups.append((o.name, objs))
    return groups


def main():
    out_dir, mode, model = args()
    if model:
        import_model(model)
    # If Blender couldn't open the .blend it carries on with its default scene; never export that by mistake.
    elif not bpy.data.filepath:
        raise RuntimeError("Blender could not open the .blend file (damaged, or saved by a newer Blender).")
    os.makedirs(out_dir, exist_ok=True)
    plain_colours()
    scene = bpy.context.scene
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")

    cols = collection_groups(scene)
    if mode == "whole":
        objs = [o for o in scene.objects if o.type in KEEP]
        if not has_geometry(objs):
            raise RuntimeError("Nothing to show: this file has no models.")
        used, groups = "whole", [("preview", objs)]
    elif mode == "collections" or (mode == "auto" and len(cols) >= 2):
        used, groups = "collections", cols
    else:
        used, groups = "objects", object_groups(scene)

    written, used_names = [], set()
    for name, objs in groups:
        base = safe(name)
        n, i = base, 2
        while n.lower() in used_names or os.path.exists(os.path.join(out_dir, n + ".fbx")):
            n, i = f"{base}_{i}", i + 1
        used_names.add(n.lower())
        path = os.path.join(out_dir, n + ".fbx")

        # Models are often laid out side by side; move this one to the origin for export, then put it back.
        roots = [o for o in objs if o.parent is None or o.parent not in objs]
        xs, ys, zs = [], [], []
        for o in objs:
            if o.type == "MESH":
                for c in o.bound_box:
                    w = o.matrix_world @ __import__("mathutils").Vector(c)
                    xs.append(w.x); ys.append(w.y); zs.append(w.z)
        offset = None
        if xs:
            offset = __import__("mathutils").Vector(((min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2, min(zs)))
            for r in roots:
                r.location -= offset
        bpy.context.view_layer.update()

        bpy.ops.object.select_all(action="DESELECT")
        for o in objs:
            try:
                o.hide_set(False)
                o.select_set(True)
            except RuntimeError:
                pass  # object not in the view layer
        animated = any(o.type == "ARMATURE" for o in objs)
        bpy.ops.export_scene.fbx(
            filepath=path, use_selection=True, object_types={"MESH", "ARMATURE", "EMPTY", "OTHER"},
            use_mesh_modifiers=True, apply_scale_options="FBX_SCALE_UNITS", add_leaf_bones=False,
            bake_anim=animated, path_mode="COPY", embed_textures=False)

        if offset is not None:
            for r in roots:
                r.location += offset
        written.append({"name": n, "file": os.path.basename(path), "objects": len(objs), "armature": animated})

    with open(os.path.join(out_dir, "split-manifest.json"), "w", encoding="utf-8") as f:
        json.dump({"mode": used, "blender": bpy.app.version_string, "files": written}, f, indent=1)
    print("ASSETLIBRARIAN_DONE", len(written))


main()
