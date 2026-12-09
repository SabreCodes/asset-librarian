# Asset Librarian: treats a .blend like a pack of models.
# Run by the app as:
#   blender -b <file.blend> --factory-startup --python blend_pack.py -- analyse <out_dir>
#   blender -b <file.blend> --factory-startup --python blend_pack.py -- export <plan.json> <out_dir>
# "analyse" writes one OBJ per part (for thumbnails), every image (packed ones unpacked to files) and analysis.json.
# "export" writes one FBX per group from plan.json and copies the chosen images. The .blend is never saved.
import bpy, json, os, re, sys, hashlib, shutil
from mathutils import Vector

GEOM = {"MESH", "CURVE", "SURFACE", "META", "FONT"}
KEEP = GEOM | {"ARMATURE", "EMPTY"}


def plain_colours():
    """Materials whose colour is set on a node other than Principled BSDF (a Diffuse BSDF, say) export as grey, because
    the FBX and OBJ exporters only read Principled BSDF or the material's viewport colour. Copy the node's colour into
    the viewport colour, in memory only: the .blend is never saved."""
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


def world_bbox(objs):
    xs, ys, zs = [], [], []
    for o in objs:
        if o.type in GEOM:
            for c in o.bound_box:
                w = o.matrix_world @ Vector(c)
                xs.append(w.x); ys.append(w.y); zs.append(w.z)
    if not xs:
        return None
    return [min(xs), min(ys), min(zs)], [max(xs), max(ys), max(zs)]


def shape_hash(objs):
    """Same shape regardless of where it sits or how it's turned in the scene: vertex/face counts plus
    the sorted local bounding box size, rounded."""
    parts = []
    for o in sorted(objs, key=lambda x: x.type):
        if o.type != "MESH":
            continue
        me = o.data
        dims = sorted(round(d, 3) for d in (Vector(o.bound_box[6]) - Vector(o.bound_box[0])))
        sample = sorted(round(v.co.length, 3) for v in me.vertices[:400])
        parts.append(f"{len(me.vertices)}|{len(me.polygons)}|{dims}|{sample[:50]}")
    return hashlib.sha1("#".join(parts).encode()).hexdigest()[:16] if parts else None


# How far apart two copies' points may be, as a share of the model's size, and still count as the same shape.
# Copies that were resized, or nudged a little in edit mode (Scrolls.blend: about 1%), are still copies.
SHAPE_TOLERANCE = 0.02
_seen_shapes = []  # (exact hash, topology key, normalised points, relative mesh sizes, UVs, id)
_seen_geometry = []  # (topology key, normalised points, relative mesh sizes, UVs, id): same as above but UVs may differ


def _topology(meshes):
    h = hashlib.sha1()
    for me in meshes:
        h.update(f"{len(me.vertices)}|{len(me.polygons)}|".encode())
        for e in me.edges:
            h.update(f"{e.vertices[0]},{e.vertices[1]};".encode())
    return h.hexdigest()


def _normalised(me):
    """Points scaled to the mesh's own size (bounding box diagonal = 1), so a resized copy matches.
    Returns the points and the size they were divided by."""
    vs = [v.co for v in me.vertices]
    if not vs:
        return [], 0.0
    lo = Vector([min(v[i] for v in vs) for i in range(3)])
    hi = Vector([max(v[i] for v in vs) for i in range(3)])
    size = (hi - lo).length or 1.0
    return [(v - lo) / size for v in vs], size


def _uvs(mesh_objs):
    """Every UV coordinate, in order: two copies that show a different part of the texture aren't copies."""
    out = []
    for o in mesh_objs:
        layer = o.data.uv_layers.active
        if layer is not None:
            out.extend((d.uv.x, d.uv.y) for d in layer.data)
    return out


UV_TOLERANCE = 0.002


def shape_id(objs):
    """An id shared by parts with the same shape: an exact match, or the same mesh layout (vertices, edges,
    faces) with every point within SHAPE_TOLERANCE of the other once both are scaled to the same size."""
    mesh_objs = [o for o in sorted(objs, key=lambda x: x.type) if o.type == "MESH"]
    if not mesh_objs:
        return None
    exact = shape_hash(objs)
    topo = _topology([o.data for o in mesh_objs])
    pts, sizes = [], []
    for o in mesh_objs:
        p, size = _normalised(o.data)
        pts.extend(p)
        sc = o.matrix_world.to_scale()
        sizes.append(size * (abs(sc.x) + abs(sc.y) + abs(sc.z)) / 3)
    # Each mesh is scaled on its own, so keep how big the meshes are next to each other:
    # a model where only one piece was resized is a different model.
    rel = [x / (max(sizes) or 1.0) for x in sizes]
    uvs = _uvs(mesh_objs)
    for e, t, other, other_rel, other_uvs, sid in _seen_shapes:
        if len(rel) != len(other_rel) or any(abs(a - b) > SHAPE_TOLERANCE for a, b in zip(rel, other_rel)):
            continue
        # Same mesh, but the UVs point at another part of the texture (e.g. 16 book colours on one sheet): not a copy.
        if len(uvs) != len(other_uvs) or any(abs(a[0] - b[0]) > UV_TOLERANCE or abs(a[1] - b[1]) > UV_TOLERANCE for a, b in zip(uvs, other_uvs)):
            continue
        if e == exact or (t == topo and len(other) == len(pts) and all((a - b).length <= SHAPE_TOLERANCE for a, b in zip(pts, other))):
            return sid
    sid = exact if not any(x[5] == exact for x in _seen_shapes) else f"{exact}-{len(_seen_shapes)}"
    _seen_shapes.append((exact, topo, pts, rel, uvs, sid))
    return sid


def geometry_of(objs):
    """Same mesh whatever part of the texture it shows. Returns (geometry id, UV shift from the first part with that
    geometry or None when the UVs aren't just moved, UV box). Parts with one geometry and UVs moved by a fixed step
    are colours of one model on a texture sheet (atlas), e.g. 16 book colours on one 4x4 sheet."""
    mesh_objs = [o for o in sorted(objs, key=lambda x: x.type) if o.type == "MESH"]
    if not mesh_objs:
        return None, None, None
    topo = _topology([o.data for o in mesh_objs])
    pts, sizes = [], []
    for o in mesh_objs:
        p, size = _normalised(o.data)
        pts.extend(p)
        sc = o.matrix_world.to_scale()
        sizes.append(size * (abs(sc.x) + abs(sc.y) + abs(sc.z)) / 3)
    rel = [x / (max(sizes) or 1.0) for x in sizes]
    uvs = _uvs(mesh_objs)
    box = [min(u for u, v in uvs), min(v for u, v in uvs), max(u for u, v in uvs), max(v for u, v in uvs)] if uvs else None
    for t, other, other_rel, other_uvs, gid in _seen_geometry:
        if t != topo or len(other) != len(pts) or len(rel) != len(other_rel):
            continue
        if any(abs(a - b) > SHAPE_TOLERANCE for a, b in zip(rel, other_rel)):
            continue
        if not all((a - b).length <= SHAPE_TOLERANCE for a, b in zip(pts, other)):
            continue
        shift = None
        if uvs and len(uvs) == len(other_uvs):
            du, dv = uvs[0][0] - other_uvs[0][0], uvs[0][1] - other_uvs[0][1]
            if all(abs(a[0] - b[0] - du) <= UV_TOLERANCE and abs(a[1] - b[1] - dv) <= UV_TOLERANCE for a, b in zip(uvs, other_uvs)):
                shift = [round(du, 5), round(dv, 5)]
        return gid, shift, box
    gid = f"g{len(_seen_geometry)}"
    _seen_geometry.append((topo, pts, rel, uvs, gid))
    return gid, [0.0, 0.0], box


def images_of(objs):
    names = []
    for o in objs:
        for slot in getattr(o, "material_slots", []):
            m = slot.material
            if m and m.use_nodes and m.node_tree:
                for n in m.node_tree.nodes:
                    if n.type == "TEX_IMAGE" and n.image and n.image.name not in names:
                        names.append(n.image.name)
    return names


def parts(scene):
    out = []
    for o in scene.objects:
        if o.parent is None and o.type in KEEP:
            objs = [d for d in descendants(o) if d.type in KEEP]
            if any(d.type in GEOM for d in objs):
                out.append((o, objs))
    return out


def analyse(out_dir):
    scene = bpy.context.scene
    os.makedirs(os.path.join(out_dir, "parts"), exist_ok=True)
    os.makedirs(os.path.join(out_dir, "images"), exist_ok=True)
    images, used, taken = [], set(), set()
    for img in bpy.data.images:
        if img.type != "IMAGE":
            continue  # "Render Result", "Viewer Node"
        ext = "." + (img.file_format or "PNG").lower().replace("jpeg", "jpg").replace("targa", "tga")
        fname = safe(os.path.splitext(img.name)[0]) + ext
        dest = os.path.join(out_dir, "images", fname)
        i = 2
        # Windows ignores letter case: "oldpaper.png" and "OldPaper.png" would be the same file.
        while os.path.basename(dest).lower() in taken:
            dest = os.path.join(out_dir, "images", f"{safe(os.path.splitext(img.name)[0])}_{i}{ext}"); i += 1
        taken.add(os.path.basename(dest).lower())
        ok = False
        try:
            if img.packed_file is not None:
                with open(dest, "wb") as f:
                    f.write(img.packed_file.data)
                ok = True
            else:
                src = bpy.path.abspath(img.filepath)
                if src and os.path.isfile(src):
                    shutil.copyfile(src, dest)
                    ok = True
        except Exception as e:
            print("image failed", img.name, e)
        images.append({"name": img.name, "file": os.path.basename(dest) if ok else None, "packed": img.packed_file is not None,
                       "width": img.size[0], "height": img.size[1]})

    result = []
    for root, objs in parts(scene):
        name = safe(root.name)
        path = os.path.join(out_dir, "parts", name + ".obj")
        bpy.ops.object.select_all(action="DESELECT")
        for o in objs:
            try:
                o.hide_set(False); o.select_set(True)
            except RuntimeError:
                pass
        try:
            bpy.ops.wm.obj_export(filepath=path, export_selected_objects=True, export_materials=True, path_mode="STRIP", apply_modifiers=True)
        except Exception as e:
            print("obj export failed", root.name, e); path = None
        imgs = images_of(objs)
        used.update(imgs)
        bb = world_bbox(objs)
        geo, shift, uv_box = geometry_of(objs)
        result.append({
            "id": root.name, "name": root.name, "objects": [o.name for o in objs],
            "collection": root.users_collection[0].name if root.users_collection else None,
            "bbox_min": bb[0] if bb else None, "bbox_max": bb[1] if bb else None,
            "shape": shape_id(objs), "images": imgs,
            "geometry": geo, "uv_box": uv_box,
            "materials": sorted({s.material.name for o in objs for s in getattr(o, "material_slots", []) if s.material}),
            "vertices": sum(len(o.data.vertices) for o in objs if o.type == "MESH"),
            "file": os.path.relpath(path, out_dir).replace("\\", "/") if path and os.path.exists(path) else None,
        })
    for im in images:
        im["linked"] = im["name"] in used
    with open(os.path.join(out_dir, "analysis.json"), "w", encoding="utf-8") as f:
        json.dump({"blender": bpy.app.version_string, "file": os.path.basename(bpy.data.filepath), "parts": result, "images": images}, f, indent=1)
    print("ASSETLIBRARIAN_DONE", len(result))


def export(plan_file, out_dir):
    with open(plan_file, encoding="utf-8") as f:
        plan = json.load(f)
    by_name = {o.name: o for o in bpy.context.scene.objects}
    roots = {r.name: objs for r, objs in parts(bpy.context.scene)}
    os.makedirs(out_dir, exist_ok=True)
    written = []
    for g in plan["groups"]:
        objs = []
        for pid in g["parts"]:
            objs += roots.get(pid, [])
        if not objs:
            continue
        path = os.path.join(out_dir, safe(g["file"]))
        # Move the group to the origin for export, then put it back.
        bb = world_bbox(objs)
        tops = [o for o in objs if o.parent is None or o.parent not in objs]
        offset = Vector(((bb[0][0] + bb[1][0]) / 2, (bb[0][1] + bb[1][1]) / 2, bb[0][2])) if bb else None
        if offset is not None:
            for t in tops:
                t.location -= offset
        # Colours on a texture sheet: move the UVs to the sheet's first square, so one material offset per colour
        # (and every other shape of the model) lines up. Put back after the export, the .blend is never saved.
        shift = g.get("uv_shift")
        moved_uvs = []
        if shift and (shift[0] or shift[1]):
            done = set()
            for o in objs:
                if o.type == "MESH" and o.data.uv_layers.active is not None and o.data.name not in done:
                    done.add(o.data.name)
                    layer = o.data.uv_layers.active
                    for d in layer.data:
                        d.uv = (d.uv.x - shift[0], d.uv.y - shift[1])
                    moved_uvs.append(layer)
        bpy.context.view_layer.update()
        bpy.ops.object.select_all(action="DESELECT")
        for o in objs:
            try:
                o.hide_set(False); o.select_set(True)
            except RuntimeError:
                pass
        animated = any(o.type == "ARMATURE" for o in objs)
        bpy.ops.export_scene.fbx(filepath=path, use_selection=True, object_types={"MESH", "ARMATURE", "EMPTY", "OTHER"},
                                 use_mesh_modifiers=True, apply_scale_options="FBX_SCALE_UNITS", add_leaf_bones=False,
                                 bake_anim=animated, path_mode="STRIP", embed_textures=False)
        if offset is not None:
            for t in tops:
                t.location += offset
        for layer in moved_uvs:
            for d in layer.data:
                d.uv = (d.uv.x + shift[0], d.uv.y + shift[1])
        written.append(os.path.basename(path))
    print("ASSETLIBRARIAN_DONE", len(written))


def main():
    a = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if not bpy.data.filepath:
        raise RuntimeError("Blender could not open the .blend file (damaged, or saved by a newer Blender).")
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    plain_colours()
    if a and a[0] == "analyse":
        analyse(a[1])
    elif a and a[0] == "export":
        export(a[1], a[2])
    else:
        raise RuntimeError("usage: -- analyse <out_dir> | export <plan.json> <out_dir>")


main()
