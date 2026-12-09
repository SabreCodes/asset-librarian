using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

/// <summary>
/// Unzips an archive into _Inbox/&lt;Pack name&gt;/ (named from the zip, since the folders inside are often just
/// "SourceFiles"), then moves the original archive to _Archives/. The archive is kept, never deleted.
/// </summary>
public static class ArchiveExtractor
{
    public static (string TargetRel, int Files) Extract(string archiveRel, Catalogue cat, LibraryPaths paths,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var src = paths.Full(archiveRel);
        if (!File.Exists(src)) throw new FileNotFoundException("Archive not found", src);

        var name = OrganisePlanner.Safe(PackDetector.NiceName(archiveRel));
        var targetRel = $"{PackDetector.InboxFolder}/{name}";
        for (int i = 2; Directory.Exists(paths.Full(targetRel)); i++) targetRel = $"{PackDetector.InboxFolder}/{name} ({i})";

        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        ops.Log(new JournalEntry { Batch = batch, Label = "Extract", Time = DateTime.Now, Op = "extract", From = archiveRel, To = targetRel });
        var written = ArchiveReader.ExtractAll(src, paths.Full(targetRel), progress, ct);

        var archived = $"{PackDetector.ArchivesFolder}/{System.IO.Path.GetFileName(archiveRel)}";
        for (int i = 2; File.Exists(paths.Full(archived)); i++)
            archived = $"{PackDetector.ArchivesFolder}/{System.IO.Path.GetFileNameWithoutExtension(archiveRel)} ({i}){System.IO.Path.GetExtension(archiveRel)}";
        var err = ops.Move(archiveRel, archived, batch, "Extract", cat);
        if (err != null) progress?.Report($"Extracted, but couldn't move the archive to {PackDetector.ArchivesFolder}: {err}");
        return (targetRel, written.Count);
    }
}
