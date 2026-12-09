// Asset Librarian companion for the Unity Editor.
// Installed by the Asset Librarian app (Unity project > Install add-on). Editor-only: it is never in game builds.
//
// The app drops small JSON requests into <Project>/Library/AssetLibrarianInbox/ (Library is Unity's own cache
// folder, so nothing here is committed to git). This script picks them up while the Editor is open:
//   "refresh"       re-import what the app copied in and select it in the Project window
//   "importPackage" open Unity's normal Import Package dialog for a .unitypackage
//   "materials"     make one material per colour of a texture-sheet model (sheet + Offset, normal map); never overwrites
#if UNITY_EDITOR
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AssetLibrarian
{
    [InitializeOnLoad]
    public static class AssetLibrarianInbox
    {
        private static double _next;

        static AssetLibrarianInbox()
        {
            EditorApplication.update += Poll;
        }

        private static string InboxDir => Path.Combine(Directory.GetCurrentDirectory(), "Library", "AssetLibrarianInbox");

        [System.Serializable]
        private class Request
        {
            public string Type;
            public string PackagePath;
            public bool Interactive = true;
            public string[] SelectPaths;
            public string Texture;
            public string NormalMap;
            public MaterialRequest[] Materials;
        }

        [System.Serializable]
        private class MaterialRequest
        {
            public string Path;
            public float OffsetX;
            public float OffsetY;
        }

        [MenuItem("Tools/Asset Librarian/Check for imports now")]
        private static void CheckNow()
        {
            _next = 0;
            Poll();
        }

        private static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.5;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!Directory.Exists(InboxDir)) return;

            foreach (var file in Directory.GetFiles(InboxDir, "*.json").OrderBy(f => f))
            {
                Request req;
                try
                {
                    req = JsonUtility.FromJson<Request>(File.ReadAllText(file));
                    File.Delete(file); // our own request file, handled once
                }
                catch (IOException) { continue; } // still being written, try next time
                if (req == null) continue;
                Handle(req);
            }
        }

        private static void Handle(Request req)
        {
            switch (req.Type)
            {
                case "importPackage":
                    if (File.Exists(req.PackagePath))
                    {
                        Debug.Log($"[Asset Librarian] Importing {Path.GetFileName(req.PackagePath)}");
                        AssetDatabase.ImportPackage(req.PackagePath, req.Interactive);
                    }
                    else Debug.LogWarning($"[Asset Librarian] Package not found: {req.PackagePath}");
                    break;

                case "materials":
                    MakeMaterials(req);
                    break;

                case "refresh":
                    AssetDatabase.Refresh();
                    var objects = (req.SelectPaths ?? new string[0])
                        .Select(AssetDatabase.LoadMainAssetAtPath)
                        .Where(o => o != null)
                        .ToArray();
                    if (objects.Length > 0)
                    {
                        Selection.objects = objects;
                        EditorGUIUtility.PingObject(objects[0]);
                        Debug.Log($"[Asset Librarian] Imported {objects.Length} asset(s).");
                    }
                    break;
            }
        }

        private static void MakeMaterials(Request req)
        {
            AssetDatabase.Refresh(); // the app may have just copied the texture in
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(req.Texture);
            if (tex == null) { Debug.LogWarning($"[Asset Librarian] Texture not found for materials: {req.Texture}"); return; }
            Texture2D normal = null;
            if (!string.IsNullOrEmpty(req.NormalMap))
            {
                // Unity only treats a texture as a normal map when its import type says so.
                if (AssetImporter.GetAtPath(req.NormalMap) is TextureImporter ti && ti.textureType != TextureImporterType.NormalMap)
                {
                    ti.textureType = TextureImporterType.NormalMap;
                    ti.SaveAndReimport();
                }
                normal = AssetDatabase.LoadAssetAtPath<Texture2D>(req.NormalMap);
            }
            // The project's render pipeline: URP, HDRP or the built-in one.
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("HDRP/Lit") ?? Shader.Find("Standard");
            int made = 0;
            foreach (var m in req.Materials ?? new MaterialRequest[0])
            {
                if (File.Exists(m.Path)) continue; // never overwrite: you may have tweaked it
                Directory.CreateDirectory(Path.GetDirectoryName(m.Path));
                var mat = new Material(shader);
                var offset = new Vector2(m.OffsetX, m.OffsetY);
                mat.mainTexture = tex;
                mat.mainTextureScale = Vector2.one;
                mat.mainTextureOffset = offset;
                // URP/HDRP keep their own texture slots next to _MainTex; set those too.
                foreach (var slot in new[] { "_BaseMap", "_BaseColorMap" })
                    if (mat.HasProperty(slot)) { mat.SetTexture(slot, tex); mat.SetTextureOffset(slot, offset); mat.SetTextureScale(slot, Vector2.one); }
                if (normal != null)
                {
                    foreach (var slot in new[] { "_BumpMap", "_NormalMap" })
                        if (mat.HasProperty(slot)) { mat.SetTexture(slot, normal); mat.SetTextureOffset(slot, offset); }
                    mat.EnableKeyword("_NORMALMAP");
                    mat.EnableKeyword("_NORMALMAP_TANGENT_SPACE");
                }
                AssetDatabase.CreateAsset(mat, m.Path);
                made++;
            }
            AssetDatabase.SaveAssets();
            if (made > 0) Debug.Log($"[Asset Librarian] Made {made} colour material(s) for {System.IO.Path.GetFileName(req.Texture)}.");
        }
    }
}
#endif
