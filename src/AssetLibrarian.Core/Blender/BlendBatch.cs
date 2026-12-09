using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Blender;

public sealed class BlendBatchResult
{
    public int Split, Models, AlreadySplit;
    public List<string> Errors { get; } = new();
    public string Batch = "";
}

/// <summary>
/// "Split all .blends": every loose .blend is split into one FBX per model under _Inbox/&lt;Pack&gt;/&lt;blend name&gt;/
/// (so Tidy up files them like any new download), then the .blend is moved to _Blend Sources/, which the scanner
/// skips. Moves are journalled as one undoable batch; nothing is deleted. A .blend that fails to split stays put.
/// </summary>
public static class BlendBatch
{
    private static readonly string[] SkipTop = { PackDetector.BlendSourcesFolder, PackDetector.ToDeleteFolder, PackDetector.ArchivesFolder };

    public static List<AssetRecord> Candidates(Catalogue cat) =>
        cat.Assets.Where(a => !a.IsInContainer && a.Extension == ".blend"
                              && !SkipTop.Contains(a.Path.Split('/')[0], StringComparer.OrdinalIgnoreCase))
            .OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>_Inbox/&lt;pack&gt;/&lt;blend&gt; for a .blend inside a pack, _Inbox/&lt;blend&gt; for one on its own.</summary>
    public static string OutputRelFor(AssetRecord blend)
    {
        var name = OrganisePlanner.Safe(Path.GetFileNameWithoutExtension(blend.Name));
        if (blend.PackKey.Equals(blend.Path, StringComparison.OrdinalIgnoreCase)) return $"{PackDetector.InboxFolder}/{name}";
        return $"{PackDetector.InboxFolder}/{OrganisePlanner.Safe(PackDetector.NiceName(blend.PackKey))}/{name}";
    }

    public static async Task<BlendBatchResult> RunAsync(string blenderExe, IReadOnlyList<AssetRecord> blends, Catalogue cat, LibraryPaths paths,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var ops = new FileOps(paths);
        var r = new BlendBatchResult { Batch = ops.NewBatch() };
        int i = 0;
        foreach (var b in blends.ToList())
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Blender is splitting {b.Name} ({++i} of {blends.Count})...");
            // Already split with the single "Split into FBX" button: leave it alone rather than make a second copy.
            if (Directory.Exists(BlendSplitter.OutputDirFor(paths.Full(b.Path)))) { r.AlreadySplit++; continue; }

            var outRel = OutputRelFor(b);
            var unique = outRel;
            for (int n = 2; Directory.Exists(paths.Full(unique)); n++) unique = $"{outRel} ({n})";
            try
            {
                var res = await BlendSplitter.SplitAsync(blenderExe, paths.Full(b.Path), "auto", ct, paths.Full(unique));
                CarryPackDetails(cat, b.PackKey, unique);
                ops.Log(new JournalEntry { Batch = r.Batch, Label = "Split .blends", Time = DateTime.Now, Op = "split", From = b.Path, To = unique });
                var dest = $"{PackDetector.BlendSourcesFolder}/{b.Path}";
                var err = ops.Move(b.Path, dest, r.Batch, "Split .blends", cat);
                if (err != null) r.Errors.Add($"{b.Name} split fine, but couldn't be moved to {PackDetector.BlendSourcesFolder}: {err}");
                r.Split++; r.Models += res.Files.Count;
            }
            catch (Exception e) when (e is not OperationCanceledException) { r.Errors.Add(e.Message); }
        }
        return r;
    }

    /// <summary>The split files land in a new _Inbox pack; give it the vendor, licence and domain of the pack the
    /// .blend came from, so Tidy up files the FBX under the right vendor instead of "Unknown".</summary>
    internal static void CarryPackDetails(Catalogue cat, string fromPackKey, string outRel)
    {
        var from = cat.Packs.FirstOrDefault(p => p.Key.Equals(fromPackKey, StringComparison.OrdinalIgnoreCase));
        if (from == null || from.Vendor == "Unknown") return;
        var key = PackDetector.PackKeyFor(outRel + "/x.fbx");
        if (cat.Packs.Any(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase))) return;
        cat.Packs.Add(new PackInfo
        {
            Key = key, Name = PackDetector.NiceName(key), Vendor = from.Vendor, Licence = from.Licence, Domain = from.Domain,
            Notes = from.Notes, UserEdited = true, // keeps these details through the rescan
        });
    }
}
