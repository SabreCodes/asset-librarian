using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;

namespace AssetLibrarian.Core.Import;

/// <summary>The settings of one pack that can be copied to other packs in the same import.</summary>
public enum SharedSetting { Author, CameFrom, Licence, Type, Tags, SourceFiles, KeepOriginal, Format }

/// <summary>
/// "Use these settings for other packs": copies chosen settings from one pack's review to others before anything is
/// imported. Nothing on disk changes here.
///
/// The licence rule still holds: a copied licence is never confirmed for you. Each pack that gets one needs its own
/// tick (or "Confirm for all ticked packs", which skips packs whose terms look non-commercial or no-derivatives).
/// A pack's own licence file always wins over a copied one.
/// </summary>
public static class BatchSettings
{
    public static readonly (SharedSetting Setting, string Label, string Tip)[] Choices =
    {
        (SharedSetting.Author, "Who made it", "The author (Synty, Kenney, Nobiax...). Packs go in a folder under this name."),
        (SharedSetting.CameFrom, "Came from", "The site or store the packs came from (itch.io, Fab, OpenGameArt...)."),
        (SharedSetting.Licence, "Licence", "Each pack still needs its licence confirmed. Packs with their own licence file keep it."),
        (SharedSetting.Type, "Type", "Main area: 3D, Audio, Textures..."),
        (SharedSetting.Tags, "Tags you added", "Tags you typed are added to each pack. Tags the app suggested (e.g. Nature/Tree) describe one pack, so they aren't copied."),
        (SharedSetting.SourceFiles, "Source files choice", "Keep in _Source or leave out. Only for packs that have source files."),
        (SharedSetting.KeepOriginal, "Keep original archive", "Whether the original archive (or files) is kept."),
        (SharedSetting.Format, "Model format (Only .fbx...)", "Where models come in several formats, keep the same one."),
    };

    /// <summary>
    /// Copies the chosen settings from <paramref name="from"/> to <paramref name="to"/>. Returns notes on anything that
    /// wasn't copied, and why (empty when everything applied). <paramref name="readFromLicence"/> reads the source pack's
    /// licence file; by default it's read from the source archive or from the picked file.
    /// </summary>
    public static List<string> Apply(PackReview from, PackReview to, IReadOnlyCollection<SharedSetting> what, Func<PackReview, byte[]?>? readFromLicence = null)
    {
        var notes = new List<string>();
        if (ReferenceEquals(from, to)) return notes;
        if (what.Contains(SharedSetting.Author)) to.Vendor = from.Vendor;
        if (what.Contains(SharedSetting.CameFrom)) to.Origin = from.Origin;
        if (what.Contains(SharedSetting.Type)) to.Domain = from.Domain;
        if (what.Contains(SharedSetting.Tags))
        {
            var mine = to.Tags.ToList();
            var suggested = from.SuggestedTags ?? new();
            foreach (var t in from.Tags.Where(t => !IsCredit(t) && !suggested.Contains(t, StringComparer.OrdinalIgnoreCase)))
                if (!mine.Contains(t, StringComparer.OrdinalIgnoreCase)) mine.Add(t);
            to.Tags = mine;
        }
        // The Author/ and Vendor/ tags always follow "Who made it" and "Came from", like on the review screen.
        if (what.Contains(SharedSetting.Author) || what.Contains(SharedSetting.CameFrom) || what.Contains(SharedSetting.Tags))
            to.Tags = Tags.WithCredits(to.Tags, to.Vendor, to.Origin);

        if (what.Contains(SharedSetting.SourceFiles))
        {
            if (from.Source == SourceChoice.NotAsked) { }
            else if (to.HasSource) to.Source = from.Source;
        }
        if (what.Contains(SharedSetting.KeepOriginal)) to.KeepArchive = from.KeepArchive;
        if (what.Contains(SharedSetting.Format) && from.OnlyFormat is { } ext
            && FormatChoice.Formats(to.Entries).Any(f => f.Ext.Equals(ext, StringComparison.OrdinalIgnoreCase)))
        {
            FormatChoice.KeepOnly(to.Entries, ext);
            to.OnlyFormat = ext;
        }
        if (what.Contains(SharedSetting.Licence) && CopyLicence(from, to, readFromLicence ?? ReadLicence) is { } why) notes.Add(why);
        return notes;
    }

    private static bool IsCredit(string tag) =>
        tag.StartsWith("Author/", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("Vendor/", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the pack's own licence file (inside it, or picked for it) is in use.</summary>
    public static bool HasOwnLicence(PackReview r) =>
        (r.LicenceEntry != null && r.Entries.Any(e => e.Path == r.LicenceEntry && e.Include)) || r.LicenceFromFile != null;

    /// <summary>Copies the licence, unconfirmed. Returns why it wasn't copied, or null.</summary>
    private static string? CopyLicence(PackReview from, PackReview to, Func<PackReview, byte[]?> read)
    {
        if (HasOwnLicence(to))
        {
            var own = to.LicenceFromFile != null ? Path.GetFileName(to.LicenceFromFile) : Path.GetFileName(to.LicenceEntry!);
            return $"Kept its own licence file ({own}); the copied licence wasn't used.";
        }
        if (HasOwnLicence(from))
        {
            var bytes = read(from);
            if (bytes == null || bytes.Length == 0) return "Couldn't read the licence file to copy it.";
            to.CopiedLicence = bytes;
            to.CopiedLicenceName = from.LicenceFromFile != null ? Path.GetFileName(from.LicenceFromFile) : Path.GetFileName(from.LicenceEntry!);
        }
        else if (from.Licence is "Unknown" or "" || (LicenceStore.Template(from.Licence) == null && SavedLicences.ByName(from.Licence) == null))
            return "The source pack has no licence chosen yet, so there was nothing to copy.";
        else
        {
            to.CopiedLicence = null; to.CopiedLicenceName = null;
            to.LicenceNotes = from.LicenceNotes;
        }
        to.Licence = from.Licence;
        to.LicenceCopiedFrom = from.Name;
        to.LicenceConfirmed = false; // never confirmed for you
        return null;
    }

    private static byte[]? ReadLicence(PackReview r)
    {
        try
        {
            if (r.LicenceFromFile != null) return File.ReadAllBytes(r.LicenceFromFile);
            if (r.LicenceEntry != null) return PackImporter.ReadEntry(r.SourcePath, r.LicenceEntry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return null;
    }

    /// <summary>A copied licence still waiting for its tick.</summary>
    public static bool NeedsLicenceTick(PackReview r) => r.LicenceCopiedFrom != null && !HasOwnLicence(r) && !r.LicenceConfirmed;

    /// <summary>
    /// Why this pack's licence looks non-commercial, no-derivatives or personal-use only (shown in red), or null.
    /// Checks the pack's own readme, its own licence text and any copied licence text.
    /// </summary>
    public static string? Warning(PackReview r)
    {
        if (r.Readme?.Warning is { } w) return w;
        if (ReadmeScanner.RestrictionIn(r.LicenceText) is { } own) return own;
        // A licence saved from a web page: red only for the restrictions the user ticked, never from scanning its text.
        if (!HasOwnLicence(r) && SavedLicences.ByName(r.Licence) is { } saved) return saved.Warning;
        if (r.CopiedLicence != null && System.Text.Encoding.UTF8.GetString(r.CopiedLicence) is var copiedText && !SavedLicences.IsSnapshotText(copiedText)
            && ReadmeScanner.RestrictionIn(copiedText) is { } copied) return copied;
        return ReadmeScanner.RestrictionIn(r.Licence);
    }

    /// <summary>
    /// "Confirm for all ticked packs": ticks the copied licence of each pack, except packs whose terms look restricted
    /// (those need their own tick). Returns how many were confirmed and how many were left for their own tick.
    /// </summary>
    public static (int Confirmed, int LeftRestricted) ConfirmCopied(IEnumerable<PackReview> packs)
    {
        int ok = 0, left = 0;
        foreach (var r in packs.Where(NeedsLicenceTick))
        {
            if (Warning(r) != null) { left++; continue; }
            r.LicenceConfirmed = true;
            ok++;
        }
        return (ok, left);
    }
}
