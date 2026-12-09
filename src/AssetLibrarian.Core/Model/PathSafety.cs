namespace AssetLibrarian.Core.Model;

public static class PathSafety
{
    /// <summary>True if <paramref name="path"/> is <paramref name="root"/> or inside it, checked on a folder boundary
    /// (so "D:\Project" does not contain "D:\ProjectBackup").</summary>
    public static bool IsInside(string path, string root)
    {
        var p = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
        var r = System.IO.Path.GetFullPath(root).TrimEnd('\\', '/');
        return p.Equals(r, StringComparison.OrdinalIgnoreCase)
               || p.StartsWith(r + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               || p.StartsWith(r + '/', StringComparison.OrdinalIgnoreCase);
    }
}
