using System.Text.RegularExpressions;

namespace AssetLibrarian.Core.Sync;

/// <summary>Finds the GitHub repo a project folder belongs to, from its git settings (.git/config), so the
/// project's catalogue can go to the project's own repo.</summary>
public static partial class GitRemote
{
    /// <summary>"owner/repo" of the "origin" remote on github.com, looking in the folder and up to three folders above
    /// (a Unity project often sits inside the repo folder). Null if none.</summary>
    public static string? FindGitHubRepo(string folder)
    {
        var dir = new DirectoryInfo(folder);
        for (int up = 0; dir != null && up <= 3; up++, dir = dir.Parent)
        {
            var config = Path.Combine(dir.FullName, ".git", "config");
            if (!File.Exists(config)) continue;
            try { return Parse(File.ReadAllText(config)); }
            catch (IOException) { return null; }
        }
        return null;
    }

    public static string? Parse(string gitConfig)
    {
        string? section = null, origin = null, first = null;
        foreach (var raw in gitConfig.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { section = line; continue; }
            var m = UrlLine().Match(line);
            if (!m.Success || section == null || !section.StartsWith("[remote", StringComparison.OrdinalIgnoreCase)) continue;
            var repo = FromUrl(m.Groups[1].Value);
            if (repo == null) continue;
            first ??= repo;
            if (section.Contains("\"origin\"")) origin = repo;
        }
        return origin ?? first;
    }

    /// <summary>"owner/repo" from https://github.com/owner/repo(.git) or git@github.com:owner/repo(.git).</summary>
    public static string? FromUrl(string url)
    {
        var m = GitHubUrl().Match(url.Trim());
        return m.Success ? $"{m.Groups[1].Value}/{m.Groups[2].Value}" : null;
    }

    [GeneratedRegex(@"^url\s*=\s*(\S+)$", RegexOptions.IgnoreCase)]
    private static partial Regex UrlLine();
    [GeneratedRegex(@"github\.com[:/]([A-Za-z0-9-]+)/([A-Za-z0-9._-]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubUrl();
}
