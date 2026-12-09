using System.Text.Json;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

public enum DeleteCandidateStatus { Ready, InsideContainer, Missing, AlreadyQuarantined }

public sealed class DeleteCandidate
{
    public string Path { get; set; } = "";
    public string Reason { get; set; } = "";
    public long Size { get; set; }
    public DeleteCandidateStatus Status { get; set; }
    /// <summary>Unticked by default. The user ticks what they agree to.</summary>
    public bool Approved { get; set; }
}

/// <summary>
/// Deleting is two separate, explicit steps:
///  1. Quarantine: ticked files are MOVED to _ToDelete/ (same drive, instant, fully undoable).
///  2. Empty: permanently deletes what's in _ToDelete/, only after you type DELETE.
/// Delete lists (from Claude or anyone) can only ever propose; they never act on their own.
/// </summary>
public static class Quarantine
{
    public const string ConfirmWord = "DELETE";

    /// <summary>
    /// Reads a delete list. Accepted formats:
    ///   CSV/TXT: one "path,reason" per line (reason optional, '#' lines ignored, header "path,reason" allowed)
    ///   JSON:    [{"path": "...", "reason": "..."}]
    /// Paths are relative to the library root, as shown in the catalogue.
    /// </summary>
    public static List<DeleteCandidate> ReadList(string file, Catalogue cat, LibraryPaths paths)
    {
        var raw = new List<(string Path, string Reason)>();
        var text = File.ReadAllText(file);
        if (text.TrimStart().StartsWith('['))
        {
            using var doc = JsonDocument.Parse(text);
            foreach (var el in doc.RootElement.EnumerateArray())
                raw.Add((el.GetProperty("path").GetString() ?? "", el.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : ""));
        }
        else
        {
            foreach (var line in text.Split('\n').Select(l => l.Trim('\r', ' ')))
            {
                if (line.Length == 0 || line.StartsWith('#') || line.Equals("path,reason", StringComparison.OrdinalIgnoreCase)) continue;
                var (p, reason) = SplitCsv(line);
                raw.Add((p, reason));
            }
        }

        var byPath = cat.Assets.Where(a => !a.IsInContainer).ToDictionary(a => a.Path, StringComparer.OrdinalIgnoreCase);
        var containerIds = cat.Assets.Where(a => a.IsInContainer).Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<DeleteCandidate>();
        foreach (var (p0, reason) in raw)
        {
            var p = p0.Replace('\\', '/').Trim().TrimStart('/');
            var c = new DeleteCandidate { Path = p, Reason = reason };
            if (p.Contains("::") || containerIds.Contains(p)) c.Status = DeleteCandidateStatus.InsideContainer;
            else if (p.StartsWith(PackDetector.ToDeleteFolder + "/", StringComparison.OrdinalIgnoreCase)) c.Status = DeleteCandidateStatus.AlreadyQuarantined;
            else if (!File.Exists(paths.Full(p))) c.Status = DeleteCandidateStatus.Missing;
            else
            {
                c.Status = DeleteCandidateStatus.Ready;
                c.Size = byPath.TryGetValue(p, out var a) ? a.Size : new FileInfo(paths.Full(p)).Length;
            }
            result.Add(c);
        }
        return result;
    }

    private static (string, string) SplitCsv(string line)
    {
        if (line.StartsWith('"'))
        {
            var end = line.IndexOf('"', 1);
            while (end > 0 && end + 1 < line.Length && line[end + 1] == '"') end = line.IndexOf('"', end + 2);
            if (end > 0)
            {
                var path = line[1..end].Replace("\"\"", "\"");
                var rest = line[(end + 1)..].TrimStart(',');
                return (path, rest.Trim('"'));
            }
        }
        var comma = line.IndexOf(',');
        return comma < 0 ? (line, "") : (line[..comma], line[(comma + 1)..].Trim('"'));
    }

    /// <summary>Moves approved files into _ToDelete/ keeping their folder structure. Undoable from the journal.</summary>
    public static (int Moved, List<MoveFailure> Failures, string Batch) MoveToQuarantine(IEnumerable<DeleteCandidate> candidates, Catalogue cat, LibraryPaths paths)
    {
        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        var failures = new List<MoveFailure>();
        int moved = 0;
        foreach (var c in candidates.Where(c => c.Approved && c.Status == DeleteCandidateStatus.Ready))
        {
            var to = $"{PackDetector.ToDeleteFolder}/{c.Path}";
            var err = ops.Move(c.Path, to, batch, "Move to _ToDelete", cat);
            if (err != null) failures.Add(new MoveFailure { From = c.Path, To = to, Reason = err });
            else moved++;
        }
        cat.RekeyPacks();
        return (moved, failures, batch);
    }

    public static (int Files, long Bytes) QuarantineContents(LibraryPaths paths)
    {
        if (!Directory.Exists(paths.ToDeleteDir)) return (0, 0);
        var files = Directory.EnumerateFiles(paths.ToDeleteDir, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
        return (files.Count, files.Sum(f => f.Length));
    }

    /// <summary>
    /// The only permanent delete in the app. Requires the exact confirmation word, and only touches files
    /// inside _ToDelete/. Each deletion is written to the journal.
    /// </summary>
    public static int EmptyPermanently(LibraryPaths paths, string typedConfirmation, Catalogue? cat = null)
    {
        if (typedConfirmation != ConfirmWord) throw new InvalidOperationException($"Type {ConfirmWord} to confirm.");
        if (!Directory.Exists(paths.ToDeleteDir)) return 0;
        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        var root = System.IO.Path.GetFullPath(paths.ToDeleteDir);
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList())
        {
            if (!PathSafety.IsInside(f, root)) continue;
            ops.Log(new JournalEntry { Batch = batch, Label = "Empty _ToDelete", Time = DateTime.Now, Op = "delete", From = paths.Rel(f) });
            File.SetAttributes(f, FileAttributes.Normal);
            File.Delete(f);
            n++;
        }
        foreach (var d in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        if (cat != null)
        {
            cat.Assets.RemoveAll(a => a.Path.StartsWith(PackDetector.ToDeleteFolder + "/", StringComparison.OrdinalIgnoreCase));
            cat.RekeyPacks();
        }
        return n;
    }
}
