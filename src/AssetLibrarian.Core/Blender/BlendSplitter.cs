using System.Diagnostics;
using System.Text.Json;

namespace AssetLibrarian.Core.Blender;

public sealed class SplitResult
{
    public string OutputDir = "";
    public string Mode = "";
    public string BlenderVersion = "";
    public List<string> Files = new();
}

/// <summary>
/// Splits a .blend holding several models into one FBX per model by running Blender in the background with
/// blend_split.py. Only Blender can read .blend files. The .blend itself is opened read-only and never saved;
/// the FBX files (plus any textures Blender copies) go into a new "&lt;name&gt; (split)" folder next to it.
/// </summary>
public static class BlendSplitter
{
    /// <summary>The configured path if it exists, otherwise the newest Blender in the usual install places.</summary>
    public static string? FindBlender(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        var candidates = new List<string>();
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                 }.Where(r => r.Length > 0))
        {
            var foundation = Path.Combine(root, "Blender Foundation");
            if (Directory.Exists(foundation))
                candidates.AddRange(Directory.EnumerateDirectories(foundation).Select(d => Path.Combine(d, "blender.exe")).Where(File.Exists));
            var steam = Path.Combine(root, "Steam", "steamapps", "common", "Blender", "blender.exe");
            if (File.Exists(steam)) candidates.Add(steam);
        }
        // "Blender 5.1" sorts above "Blender 4.2"; compare version numbers, not text.
        return candidates.OrderByDescending(c => VersionOf(Path.GetFileName(Path.GetDirectoryName(c)!))).FirstOrDefault();
    }

    internal static Version VersionOf(string folderName)
    {
        var m = System.Text.RegularExpressions.Regex.Match(folderName, @"\d+(\.\d+)+");
        return m.Success && Version.TryParse(m.Value, out var v) ? v : new Version(0, 0);
    }

    /// <summary>"Models/props.blend" gives "Models/props (split)".</summary>
    public static string OutputDirFor(string blendPath) =>
        Path.Combine(Path.GetDirectoryName(blendPath) ?? "", Path.GetFileNameWithoutExtension(blendPath) + " (split)");

    /// <summary>
    /// Everything in a .blend (or FBX/OBJ) as one FBX in <paramref name="outDir"/>, textures copied next to it, for a
    /// preview. Reuses an earlier preview of the same file. The source file is only read.
    /// </summary>
    public static async Task<string> PreviewAsync(string blenderExe, string file, string outDir, CancellationToken ct = default)
    {
        var fbx = Path.Combine(outDir, "preview.fbx");
        if (File.Exists(fbx)) return fbx;
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true); // the app's own scratch folder, from a failed try
        var r = await SplitAsync(blenderExe, file, "whole", ct, outDir);
        return r.Files.FirstOrDefault() ?? throw new InvalidOperationException("Blender made no preview.");
    }

    public static async Task<SplitResult> SplitAsync(string blenderExe, string blendFile, string mode = "auto", CancellationToken ct = default,
        string? outputDir = null)
    {
        var outDir = outputDir ?? OutputDirFor(blendFile);
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
            throw new IOException($"Already split: {Path.GetFileName(outDir)} exists. Nothing was changed.");

        var script = Path.Combine(Path.GetTempPath(), "assetlibrarian_blend_split.py");
        using (var res = typeof(BlendSplitter).Assembly.GetManifestResourceStream("blend_split.py")!)
        using (var fs = File.Create(script)) await res.CopyToAsync(fs, ct);

        var psi = new ProcessStartInfo(blenderExe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        // A .blend is opened as the scene; an FBX or OBJ is imported into an empty scene by the script.
        bool imported = !blendFile.EndsWith(".blend", StringComparison.OrdinalIgnoreCase);
        var argv = imported
            ? new[] { "--factory-startup", "-b", "--python-exit-code", "1", "--python", script, "--", outDir, mode, blendFile }
            : new[] { "--factory-startup", "-b", blendFile, "--python-exit-code", "1", "--python", script, "--", outDir, mode };
        foreach (var a in argv) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start Blender.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        var output = await stdout + await stderr;

        var manifest = Path.Combine(outDir, "split-manifest.json");
        if (p.ExitCode != 0 || !File.Exists(manifest))
        {
            var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var reason = lines.LastOrDefault(l => l.Contains("Error:")) ?? string.Join(" | ", lines.TakeLast(2));
            throw new InvalidOperationException($"Blender couldn't split {Path.GetFileName(blendFile)}: {reason}");
        }

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(manifest, ct));
        var r = new SplitResult
        {
            OutputDir = outDir,
            Mode = doc.RootElement.GetProperty("mode").GetString() ?? "",
            BlenderVersion = doc.RootElement.GetProperty("blender").GetString() ?? "",
        };
        foreach (var f in doc.RootElement.GetProperty("files").EnumerateArray())
            r.Files.Add(Path.Combine(outDir, f.GetProperty("file").GetString()!));
        return r;
    }
}
