using System.Numerics;
using Assimp;
using Matrix4x4 = System.Numerics.Matrix4x4;

namespace AssetLibrarian.Core.Preview;

public sealed class PreviewMesh
{
    public Vector3[] Positions = Array.Empty<Vector3>();
    public Vector2[]? Uvs;
    public int[] Indices = Array.Empty<int>();
    public uint Colour = 0xFFB0B0B0;
    /// <summary>
    /// The material gives a real colour of its own (cream wood, orange paint) and no texture. Such a mesh is shown in its
    /// colour: a texture guessed from the pack would be wrong. White or grey counts as no colour (the usual placeholder).
    /// </summary>
    public bool HasOwnColour;
    public string? TextureName;
    /// <summary>The mesh's own name and its node's name in the file (for lists that name textures per mesh).</summary>
    public string? MeshName, NodeName;
    public Pixels? Texture;
    /// <summary>File name of the texture put on this mesh for the preview (what <see cref="Texture"/> was loaded from).</summary>
    public string? TextureFile;
    /// <summary>Added to every UV: shows another square of a texture sheet (atlas colour variants).</summary>
    public Vector2 UvOffset;
}

public sealed class PreviewModel
{
    public List<PreviewMesh> Meshes { get; } = new();
    public int Triangles => Meshes.Sum(m => m.Indices.Length / 3);
    public int Vertices => Meshes.Sum(m => m.Positions.Length);
    public int Animations { get; set; }
    public int Bones { get; set; }
    public int Materials { get; set; }
    public List<string> TextureNames { get; } = new();
    /// <summary>Set for a model made by Blender for a preview: where it is, with the textures Blender copied.</summary>
    public string? Folder { get; set; }
}

/// <summary>Loads FBX/OBJ/glTF/etc. with Assimp and draws it with a small software renderer (flat shaded, textured).</summary>
public static class ModelPreview
{
    private static readonly object AssimpLock = new();

    public static PreviewModel Load(string path)
    {
        const PostProcessSteps steps = PostProcessSteps.Triangulate | PostProcessSteps.JoinIdenticalVertices | PostProcessSteps.SortByPrimitiveType;
        Scene? scene = null;
        Exception? failure = null;
        lock (AssimpLock) // Assimp isn't happy with parallel imports.
        {
            using var ctx = new AssimpContext();
            try { scene = ctx.ImportFile(path, steps); }
            catch (AssimpException ex) { failure = ex; }

            // Some FBX files (Synty's rigged characters, for one) have a second UV set with unmapped (-1) entries. Assimp
            // gives up on the whole mesh over it and returns only the skeleton, so try again without the extra UV sets.
            if ((scene == null || scene.MeshCount == 0) && path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
            {
                var bytes = File.ReadAllBytes(path);
                if (FbxPatch.HideExtraUvSets(bytes) > 0)
                {
                    try
                    {
                        using var ms = new MemoryStream(bytes);
                        var retry = ctx.ImportFileFromStream(ms, steps, "fbx");
                        if (retry != null && retry.MeshCount > 0) { scene = retry; failure = null; }
                    }
                    catch (AssimpException) { /* keep the first result */ }
                }
            }
        }
        if (scene == null) throw failure ?? new InvalidDataException("Assimp could not read the file.");
        var model = new PreviewModel { Animations = scene.AnimationCount, Materials = scene.MaterialCount };
        model.Bones = scene.Meshes.Sum(m => m.BoneCount);
        foreach (var mat in scene.Materials)
            if (mat.HasTextureDiffuse && !string.IsNullOrEmpty(mat.TextureDiffuse.FilePath))
                model.TextureNames.Add(System.IO.Path.GetFileName(mat.TextureDiffuse.FilePath.Replace('\\', '/')));

        Walk(scene, scene.RootNode, Matrix4x4.Identity, model, LinearColours.UsedBy(path));
        return model;
    }

    private static void Walk(Scene scene, Node node, Matrix4x4 parent, PreviewModel model, bool linear)
    {
        // Assimp matrices are row-major with column vectors; System.Numerics uses row vectors, so transpose.
        var t = node.Transform;
        var local = new Matrix4x4(t.A1, t.B1, t.C1, t.D1, t.A2, t.B2, t.C2, t.D2, t.A3, t.B3, t.C3, t.D3, t.A4, t.B4, t.C4, t.D4);
        var world = local * parent;
        foreach (var mi in node.MeshIndices)
        {
            var m = scene.Meshes[mi];
            if (m.PrimitiveType != PrimitiveType.Triangle && !m.PrimitiveType.HasFlag(PrimitiveType.Triangle)) continue;
            var pm = new PreviewMesh
            {
                Positions = m.Vertices.Select(v => Vector3.Transform(new Vector3(v.X, v.Y, v.Z), world)).ToArray(),
                Indices = m.Faces.Where(f => f.IndexCount == 3).SelectMany(f => f.Indices).ToArray(),
                MeshName = m.Name, NodeName = node.Name,
            };
            if (m.HasTextureCoords(0)) pm.Uvs = m.TextureCoordinateChannels[0].Select(u => new Vector2(u.X, u.Y)).ToArray();
            if (m.MaterialIndex >= 0 && m.MaterialIndex < scene.MaterialCount)
            {
                var mat = scene.Materials[m.MaterialIndex];
                if (mat.HasColorDiffuse)
                {
                    var c = mat.ColorDiffuse;
                    var (red, green, blue) = linear ? (LinearColours.ToScreen(c.R), LinearColours.ToScreen(c.G), LinearColours.ToScreen(c.B)) : (c.R, c.G, c.B);
                    pm.Colour = 0xFF000000u | (uint)(Byte(red) << 16 | Byte(green) << 8 | Byte(blue));
                    pm.HasOwnColour = IsRealColour(c.R, c.G, c.B); // the file's own numbers: a mid grey (0.3) is a choice, 0.8 the default
                }
                if (mat.HasTextureDiffuse) pm.TextureName = System.IO.Path.GetFileName(mat.TextureDiffuse.FilePath?.Replace('\\', '/') ?? "");
                if (!string.IsNullOrEmpty(pm.TextureName)) pm.HasOwnColour = false; // the texture is the colour
            }
            model.Meshes.Add(pm);
        }
        foreach (var child in node.Children) Walk(scene, child, world, model, linear);
    }

    /// <summary>A colour someone chose, not a default: it has a tint, or it's clearly darker than the usual grey.</summary>
    public static bool IsRealColour(float r, float g, float b)
    {
        float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        return max - min > 0.06f || max < 0.45f;
    }

    private static int Byte(float f) => Math.Clamp((int)(f * 255), 0, 255);

    /// <summary>
    /// Renders the model. yaw/pitch in degrees. Background transparent. Faces are flat-shaded (looks right for
    /// low poly) and lit from the front-top-left; both sides are drawn so models with flipped faces still show.
    /// </summary>
    public static Pixels Render(PreviewModel model, int width, int height, float yawDeg = 35, float pitchDeg = 20, float zoom = 1f, uint background = 0,
        float panX = 0, float panY = 0)
    {
        var img = new Pixels(width, height);
        if (background != 0) Array.Fill(img.Data, background);
        var depth = new float[width * height];
        Array.Fill(depth, float.MaxValue);

        var all = model.Meshes.SelectMany(m => m.Positions).ToList();
        if (all.Count == 0) return img;
        var min = all.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
        var max = all.Aggregate(new Vector3(float.MinValue), Vector3.Max);
        var centre = (min + max) / 2;
        float radius = Math.Max(1e-6f, (max - min).Length() / 2);

        var rot = Matrix4x4.CreateRotationY(yawDeg * MathF.PI / 180) * Matrix4x4.CreateRotationX(pitchDeg * MathF.PI / 180);
        const float fov = 30 * MathF.PI / 180;
        float dist = radius / MathF.Sin(fov / 2) / zoom;
        float focal = (Math.Min(width, height) / 2f) / MathF.Tan(fov / 2);
        var light = Vector3.Normalize(new Vector3(-0.4f, 0.7f, 0.6f));

        foreach (var mesh in model.Meshes)
        {
            var view = new Vector3[mesh.Positions.Length];
            for (int i = 0; i < view.Length; i++) view[i] = Vector3.Transform(mesh.Positions[i] - centre, rot);

            for (int t = 0; t + 2 < mesh.Indices.Length; t += 3)
            {
                int i0 = mesh.Indices[t], i1 = mesh.Indices[t + 1], i2 = mesh.Indices[t + 2];
                if (i0 >= view.Length || i1 >= view.Length || i2 >= view.Length) continue;
                var a = view[i0]; var b = view[i1]; var c = view[i2];
                var n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared() < 1e-20f) continue;
                n = Vector3.Normalize(n);
                // Light adds up in linear light, so the amount is turned into a screen value: sides facing away stay readable.
                float shade = LinearColours.ToScreen(0.25f + 0.75f * Math.Abs(Vector3.Dot(n, light)));

                // Project (camera looks down -Z from +dist).
                bool behind = false;
                Vector3 P(Vector3 v)
                {
                    float z = dist - v.Z;
                    if (z < 1e-4f) behind = true;
                    return new Vector3(width / 2f + panX + v.X * focal / z, height / 2f + panY - v.Y * focal / z, z);
                }
                var p0 = P(a); var p1 = P(b); var p2 = P(c);
                if (behind) continue;

                Vector2 uv0 = default, uv1 = default, uv2 = default;
                bool textured = mesh.Texture != null && mesh.Uvs != null;
                if (textured) { uv0 = mesh.Uvs![i0]; uv1 = mesh.Uvs[i1]; uv2 = mesh.Uvs[i2]; }

                int minX = Math.Max(0, (int)MathF.Floor(Math.Min(p0.X, Math.Min(p1.X, p2.X))));
                int maxX = Math.Min(width - 1, (int)MathF.Ceiling(Math.Max(p0.X, Math.Max(p1.X, p2.X))));
                int minY = Math.Max(0, (int)MathF.Floor(Math.Min(p0.Y, Math.Min(p1.Y, p2.Y))));
                int maxY = Math.Min(height - 1, (int)MathF.Ceiling(Math.Max(p0.Y, Math.Max(p1.Y, p2.Y))));
                float area = Edge(p0, p1, p2.X, p2.Y);
                if (MathF.Abs(area) < 1e-8f) continue;

                for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float w0 = Edge(p1, p2, px, py) / area, w1 = Edge(p2, p0, px, py) / area, w2 = Edge(p0, p1, px, py) / area;
                    if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                    // Perspective-correct interpolation.
                    float iz = w0 / p0.Z + w1 / p1.Z + w2 / p2.Z;
                    float z = 1 / iz;
                    int idx = y * width + x;
                    if (z >= depth[idx]) continue;
                    depth[idx] = z;
                    uint baseColour = mesh.Texture != null ? mesh.Texture.Average : mesh.Colour; // no UVs: the texture's overall colour
                    if (textured)
                    {
                        float u = (w0 * uv0.X / p0.Z + w1 * uv1.X / p1.Z + w2 * uv2.X / p2.Z) * z;
                        float v = (w0 * uv0.Y / p0.Z + w1 * uv1.Y / p1.Z + w2 * uv2.Y / p2.Z) * z;
                        baseColour = mesh.Texture!.Sample(u + mesh.UvOffset.X, v + mesh.UvOffset.Y);
                    }
                    img.Data[idx] = Shade(baseColour, shade);
                }
            }
        }
        return img;
    }

    private static float Edge(Vector3 a, Vector3 b, float x, float y) => (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);

    private static uint Shade(uint c, float s)
    {
        uint r = (uint)Math.Min(255, ((c >> 16) & 0xFF) * s);
        uint g = (uint)Math.Min(255, ((c >> 8) & 0xFF) * s);
        uint b = (uint)Math.Min(255, (c & 0xFF) * s);
        return 0xFF000000u | r << 16 | g << 8 | b;
    }
}
