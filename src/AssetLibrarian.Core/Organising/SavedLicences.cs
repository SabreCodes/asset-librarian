using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

/// <summary>One dated copy of a saved licence's text, kept in _Licenses and never changed.</summary>
public sealed class LicenceSnapshot
{
    /// <summary>Library path, e.g. "_Licenses/Kenney licence (saved 2026-12-12).txt".</summary>
    public string File { get; set; } = "";
    public DateTime SavedOn { get; set; }
    /// <summary>How the text was got: read from the web page, pasted, or copied from a file.</summary>
    public string How { get; set; } = "";
}

/// <summary>
/// A licence the user saved from a web page (Tools > Licences from a web page). The app never writes its own summary:
/// it keeps the link, the user's name for it, dated copies of the page text, and the restriction ticks the user set.
/// </summary>
public sealed class SavedLicence
{
    public string Id { get; set; } = "";
    /// <summary>The user's own name for it. Shown in the import licence list.</summary>
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public bool NotCommercial { get; set; }
    public bool NoChanges { get; set; }
    public bool PersonalUseOnly { get; set; }
    /// <summary>False hides it from the import licence list (packs that already use it keep it).</summary>
    public bool OfferOnImport { get; set; } = true;
    public DateTime? LastChecked { get; set; }
    public List<LicenceSnapshot> Snapshots { get; set; } = new();

    [JsonIgnore] public bool AnyRestriction => NotCommercial || NoChanges || PersonalUseOnly;

    /// <summary>The red warning for the ticks the user set, or null when none are ticked.</summary>
    [JsonIgnore]
    public string? Warning
    {
        get
        {
            var parts = new List<string>();
            if (NotCommercial) parts.Add("not for commercial use");
            if (NoChanges) parts.Add("no changes allowed");
            if (PersonalUseOnly) parts.Add("personal use only");
            return parts.Count == 0 ? null
                : $"You marked the {Name} terms as {string.Join(", ", parts)}. Check them before using these assets in a game you'll sell or change.";
        }
    }
}

public sealed class SavedLicenceIndex
{
    public List<SavedLicence> Licences { get; set; } = new();
}

/// <summary>What was read for a licence: text (web page, pasted, .html/.txt file) or untouched file bytes (PDF).</summary>
public sealed record LicenceSource(string How, string? Text, byte[]? Bytes = null, string Extension = ".txt");

/// <summary>The result of reading a licence page: the source, or a plain explanation of why it couldn't be read.</summary>
public sealed record LicenceFetch(LicenceSource? Source, string? Problem);

/// <summary>A sentence in the page text that looks like a restriction, offered to the user as a suggestion only.</summary>
public sealed record LicenceHint(string Restriction, string Sentence);

/// <summary>
/// Saved licences: kept in the library (index in .assetlibrarian/saved-licences.json, text copies in _Licenses) so they
/// move with it. Text copies are written through <see cref="LicenceStore.Store"/>, so nothing is ever overwritten.
/// </summary>
public static partial class SavedLicences
{
    public const string HeaderStart = "Asset Librarian saved licence: ";
    public const string Separator = "------------------------------------------------------------------------";
    public const string BinFolder = PackDetector.ToDeleteFolder + "/Removed licences";
    public const long MaxBytes = 10L * 1024 * 1024;

    private static readonly ConcurrentDictionary<string, SavedLicenceIndex> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static string IndexFile(LibraryPaths paths) => Path.Combine(paths.AppDir, "saved-licences.json");

    private static volatile SavedLicenceIndex? _current;

    /// <summary>Loads the library's list. It becomes the one <see cref="ByName(string?)"/> looks in (the library being worked on).</summary>
    public static SavedLicenceIndex Load(LibraryPaths paths) => Load(paths, current: true);

    private static SavedLicenceIndex Load(LibraryPaths paths, bool current)
    {
        SavedLicenceIndex index;
        try
        {
            var f = IndexFile(paths);
            index = File.Exists(f) ? JsonSerializer.Deserialize<SavedLicenceIndex>(File.ReadAllText(f), Json.Options) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { index = new(); }
        Cache[paths.Root] = index;
        if (current) _current = index;
        return index;
    }

    /// <summary>The index as last loaded or saved this session (loaded now if not yet), for checks run once per pack.</summary>
    public static SavedLicenceIndex Cached(LibraryPaths paths) => Cache.TryGetValue(paths.Root, out var i) ? i : Load(paths, current: false);

    /// <summary>Writes the index (only this app's own list: the licence texts themselves are never rewritten).</summary>
    public static void Save(LibraryPaths paths, SavedLicenceIndex index)
    {
        paths.EnsureAppDir();
        var f = IndexFile(paths);
        var tmp = f + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(index, Json.Pretty));
        File.Move(tmp, f, overwrite: true);
        Cache[paths.Root] = index;
        _current = index;
    }

    /// <summary>Snapshots whose file is still in the library, oldest first.</summary>
    public static List<LicenceSnapshot> Present(LibraryPaths paths, SavedLicence l) =>
        l.Snapshots.Where(s => File.Exists(paths.Full(s.File))).OrderBy(s => s.SavedOn).ToList();

    /// <summary>Saved licences that still have a text copy in the library (one moved to _ToDelete drops off; Undo brings it back).</summary>
    public static List<SavedLicence> Listed(LibraryPaths paths, SavedLicenceIndex index) =>
        index.Licences.Where(l => Present(paths, l).Count > 0).OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Names offered in the import licence list.</summary>
    public static List<string> ImportChoices(LibraryPaths paths, SavedLicenceIndex index) =>
        Listed(paths, index).Where(l => l.OfferOnImport).Select(l => l.Name).ToList();

    /// <summary>The saved licence with this name (case-insensitive) in the library last loaded or saved (the one being imported into).</summary>
    public static SavedLicence? ByName(string? name) => _current is { } c ? ByName(c, name) : null;

    public static SavedLicence? ByName(SavedLicenceIndex index, string? name) => string.IsNullOrWhiteSpace(name) ? null
        : index.Licences.FirstOrDefault(l => l.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The saved licence one of whose text copies is <paramref name="libraryPath"/>, or null.</summary>
    public static SavedLicence? ByFile(SavedLicenceIndex index, string? libraryPath) => string.IsNullOrEmpty(libraryPath) ? null
        : index.Licences.FirstOrDefault(l => l.Snapshots.Any(s => s.File.Equals(libraryPath, StringComparison.OrdinalIgnoreCase)));

    /// <summary>True for a text copy written here: its restrictions come from the user's ticks, not from scanning the page.</summary>
    public static bool IsSnapshotText(string? text) => text != null && text.TrimStart('﻿').StartsWith(HeaderStart, StringComparison.Ordinal);

    /// <summary>Why a name can't be used, or null when it's fine.</summary>
    public static string? NameProblem(SavedLicenceIndex index, string? name, SavedLicence? self = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Give the licence a name, for example \"Kenney licence\".";
        var n = name.Trim();
        if (n.Length > 80) return "Keep the name under 80 characters.";
        if (n.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || LicenceStore.Templates.Any(t => t.Label.Equals(n, StringComparison.OrdinalIgnoreCase)))
            return $"\"{n}\" is already one of the app's built-in licences. Pick another name.";
        if (index.Licences.Any(l => l != self && l.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
            return $"You already have a saved licence called \"{n}\".";
        return null;
    }

    /// <summary>Only http and https addresses with a host. Returns the cleaned URL or null.</summary>
    public static Uri? ParseUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (!t.Contains("://", StringComparison.Ordinal)) t = "https://" + t;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.Host.Length > 0 ? u : null;
    }

    // ---------- Reading the page ----------

    private static readonly Lazy<HttpClient> Shared = new(() =>
    {
        var c = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30) };
        // An honest name, not a browser's: some sites will refuse it, and then the paste box is the way in.
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AssetLibrarian", "1.0"));
        c.DefaultRequestHeaders.Accept.ParseAdd("text/html, text/plain;q=0.9, application/pdf;q=0.8, */*;q=0.1");
        return c;
    });

    /// <summary>
    /// Reads the page once (what a browser does when you open it). Pages that need JavaScript, block apps, or aren't
    /// text come back with a plain <see cref="LicenceFetch.Problem"/> so the user can paste the text or pick a file instead.
    /// </summary>
    public static async Task<LicenceFetch> FetchAsync(Uri url, CancellationToken ct, HttpClient? client = null)
    {
        client ??= Shared.Value;
        HttpResponseMessage resp;
        try { resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        { return new(null, "The site took too long to answer (30 seconds)." + PasteTip); }
        catch (HttpRequestException e)
        { return new(null, $"Couldn't reach the site ({e.Message})." + PasteTip); }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                var code = (int)resp.StatusCode;
                var why = code is 401 or 403 or 429 or 503
                    ? $"The site refused to let the app read the page (error {code} {resp.ReasonPhrase}). Some sites only allow web browsers."
                    : code == 404 ? "The site says that page doesn't exist (error 404). Check the address."
                    : $"The site answered with error {code} {resp.ReasonPhrase}.";
                return new(null, why + PasteTip);
            }
            if (resp.Content.Headers.ContentLength > MaxBytes) return new(null, "The page is bigger than 10 MB, which is too big for a licence." + PasteTip);
            byte[] bytes;
            try
            {
                await using var s = await resp.Content.ReadAsStreamAsync(ct);
                using var ms = new MemoryStream();
                var buf = new byte[81920];
                int n;
                while ((n = await s.ReadAsync(buf, ct)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > MaxBytes) return new(null, "The page is bigger than 10 MB, which is too big for a licence." + PasteTip);
                }
                bytes = ms.ToArray();
            }
            catch (HttpRequestException e) { return new(null, $"The download stopped part way ({e.Message})." + PasteTip); }

            var type = resp.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            var final = resp.RequestMessage?.RequestUri ?? url;
            if (type == "application/pdf" || (type.Length == 0 && LooksLikePdf(bytes)))
                return new(new LicenceSource($"downloaded as a PDF from {final}", null, bytes, ".pdf"), null);
            if (!(type.StartsWith("text/", StringComparison.Ordinal) || type.Contains("html") || type.Length == 0))
                return new(null, $"That address gives a {type} file, not a web page the app can read." + FileTip);

            var raw = Decode(bytes, resp.Content.Headers.ContentType?.CharSet);
            var text = type == "text/plain" ? CleanText(raw) : HtmlToText(raw);
            if (NeedsJavaScript(raw, text))
                return new(null, "The page shows its text with JavaScript, which the app can't run, so it came back (nearly) empty." + PasteTip);
            return new(new LicenceSource($"read from the web page {final}", text), null);
        }
    }

    public const string PasteTip = "\nInstead, open the page in your browser, press Ctrl+A then Ctrl+C, and paste it into the box below. Or save the page (Ctrl+S, or Print > Save as PDF) and use \"Pick a saved file\".";
    private const string FileTip = "\nIf it's a document you can open, save it and use \"Pick a saved file\".";

    private static bool LooksLikePdf(byte[] b) => b.Length > 4 && b[0] == '%' && b[1] == 'P' && b[2] == 'D' && b[3] == 'F';

    private static string Decode(byte[] bytes, string? charset)
    {
        Encoding enc = Encoding.UTF8;
        if (!string.IsNullOrWhiteSpace(charset))
            try { enc = Encoding.GetEncoding(charset.Trim('"', ' ')); } catch (ArgumentException) { }
        return enc.GetString(bytes);
    }

    /// <summary>Too little text to be a licence, or the page says it needs JavaScript.</summary>
    internal static bool NeedsJavaScript(string raw, string text)
    {
        var words = Regex.Matches(text, @"\w+").Count;
        if (words < 60) return true;
        return words < 400 && Regex.IsMatch(text + " " + raw, @"enable\s+javascript|javascript\s+(is\s+)?(required|disabled)|requires\s+javascript", RegexOptions.IgnoreCase);
    }

    /// <summary>Text from a file the user picked (a saved page, a text file or a PDF), or a problem.</summary>
    public static LicenceFetch FromFile(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return new(null, "That file isn't there any more.");
            if (fi.Length > MaxBytes) return new(null, "That file is bigger than 10 MB, which is too big for a licence.");
            var bytes = File.ReadAllBytes(path);
            var ext = fi.Extension.ToLowerInvariant();
            var how = $"copied from the file {fi.Name}";
            if (ext == ".pdf" || LooksLikePdf(bytes)) return new(new LicenceSource(how, null, bytes, ".pdf"), null);
            var raw = Encoding.UTF8.GetString(bytes);
            var text = ext is ".html" or ".htm" or ".xhtml" ? HtmlToText(raw) : CleanText(raw);
            if (Regex.Matches(text, @"\w+").Count < 10) return new(null, "That file has (almost) no text in it.");
            return new(new LicenceSource(how, text), null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(null, $"Couldn't read that file ({e.Message})."); }
    }

    /// <summary>Text the user pasted from the page.</summary>
    public static LicenceFetch FromPaste(string? text, Uri? url)
    {
        var t = CleanText(text ?? "");
        if (Regex.Matches(t, @"\w+").Count < 10) return new(null, "Paste the licence text into the box first.");
        return new(new LicenceSource(url != null ? $"pasted by you from {url}" : "pasted by you", t), null);
    }

    /// <summary>
    /// The page's readable text, in order, with nothing reworded: scripts, styles and tags are dropped, block ends become
    /// line breaks, and entities like &amp;amp; become characters. Menus and footers stay (nothing is guessed away).
    /// </summary>
    public static string HtmlToText(string html)
    {
        var s = DropBlocks().Replace(html, " ");
        s = Comments().Replace(s, " ");
        s = BlockEnds().Replace(s, "\n");
        s = ListItem().Replace(s, "\n• ");
        s = Tags().Replace(s, "");
        s = WebUtility.HtmlDecode(s);
        return CleanText(s);
    }

    /// <summary>Same line breaks everywhere, spaces tidied within lines, at most one blank line in a row.</summary>
    public static string CleanText(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace(' ', ' ').TrimStart('﻿').Split('\n')
            .Select(l => Spaces().Replace(l, " ").Trim());
        var sb = new StringBuilder();
        bool blank = true;
        foreach (var l in lines)
        {
            if (l.Length == 0) { if (!blank) sb.Append('\n'); blank = true; continue; }
            sb.Append(l).Append('\n');
            blank = false;
        }
        return sb.ToString().Trim('\n') + "\n";
    }

    [GeneratedRegex(@"<(script|style|noscript|svg|template|head|iframe)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DropBlocks();
    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comments();
    [GeneratedRegex(@"<br\s*/?>|</(p|div|h[1-6]|li|tr|section|article|header|footer|blockquote|pre|table|ul|ol|dt|dd|nav|main|aside)\s*>|<(p|div|h[1-6]|tr|section|article|header|footer|blockquote|pre|table|ul|ol|hr)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnds();
    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItem();
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();
    [GeneratedRegex(@"[ \t\f\v]+")]
    private static partial Regex Spaces();

    // ---------- Suggestions (never ticked for the user) ----------

    private static readonly (string Restriction, Regex Pattern)[] HintRules =
    {
        ("Not for commercial use", new(@"non[\s-]?commercial|not\s+(?:be\s+)?(?:used\s+)?for\s+commercial|no\s+commercial\s+use|commercial\s+use\s+is\s+(?:not\s+allowed|prohibited|forbidden)|CC[\s-]*BY[\s-]*(?:SA[\s-]*)?NC", RegexOptions.IgnoreCase)),
        ("No changes allowed", new(@"no[\s-]?deriv|not\s+(?:to\s+)?(?:modify|alter|adapt)|may\s+not\s+(?:modify|alter|adapt|change)|CC[\s-]*BY[\s-]*ND", RegexOptions.IgnoreCase)),
        ("Personal use only", new(@"personal\s+use\s+only|for\s+personal\s+use|private\s+use\s+only|non[\s-]?commercial\s+personal", RegexOptions.IgnoreCase)),
    };

    /// <summary>
    /// Sentences in the text that mention a restriction, quoted exactly. These are only pointers for the user to read:
    /// a page can mention "non-commercial" while allowing commercial use, so nothing is ticked from them.
    /// </summary>
    public static List<LicenceHint> Hints(string? text, int maxPerRule = 3)
    {
        var hints = new List<LicenceHint>();
        if (string.IsNullOrEmpty(text)) return hints;
        var sentences = SentenceSplit().Split(text.Replace('\n', ' ')).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        foreach (var (restriction, pattern) in HintRules)
            foreach (var s in sentences.Where(s => pattern.IsMatch(s)).Distinct().Take(maxPerRule))
                hints.Add(new LicenceHint(restriction, s.Length > 300 ? s[..300] + "…" : s));
        return hints;
    }

    [GeneratedRegex(@"(?<=[.!?;])\s+(?=[A-Z0-9""“(•])")]
    private static partial Regex SentenceSplit();

    // ---------- Saving ----------

    /// <summary>The text copy: a header saying where and when it came from, then the text exactly as read.</summary>
    public static string BuildSnapshot(string name, Uri url, DateTime when, string how, string text)
    {
        var sb = new StringBuilder();
        sb.Append(HeaderStart).AppendLine(name.Trim());
        sb.AppendLine($"Web page: {url}");
        sb.AppendLine($"Saved on: {when:yyyy-MM-dd HH:mm} ({how})");
        sb.AppendLine("Below is the text as it was on that date. Asset Librarian has not changed or summarised it; pictures and page layout are left out.");
        sb.AppendLine("The licence that applies is the one on the web page. Keep your receipt too.");
        sb.AppendLine(Separator);
        sb.Append(text);
        return sb.ToString();
    }

    /// <summary>The page text part of a text copy (everything after the separator line).</summary>
    public static string BodyOf(string snapshotText)
    {
        var t = snapshotText.Replace("\r\n", "\n");
        var i = t.IndexOf(Separator + "\n", StringComparison.Ordinal);
        return i < 0 ? t : t[(i + Separator.Length + 1)..];
    }

    private static string FileNameFor(string name, DateTime when, string ext) => $"{name.Trim()} (saved {when:yyyy-MM-dd}){ext}";

    private static LicenceSnapshot WriteSnapshot(LibraryPaths paths, string name, Uri url, LicenceSource src, DateTime when)
    {
        var bytes = src.Bytes ?? Encoding.UTF8.GetBytes(BuildSnapshot(name, url, when, src.How, src.Text ?? ""));
        var file = LicenceStore.Store(paths, bytes, FileNameFor(name, when, src.Bytes != null ? src.Extension : ".txt"));
        return new LicenceSnapshot { File = file, SavedOn = when, How = src.How };
    }

    /// <summary>Saves a new licence: its first text copy goes into _Licenses and it joins the list.</summary>
    public static SavedLicence Create(LibraryPaths paths, SavedLicenceIndex index, string name, Uri url, LicenceSource src,
                                      bool notCommercial, bool noChanges, bool personalOnly, DateTime when)
    {
        if (NameProblem(index, name) is { } p) throw new InvalidOperationException(p);
        var l = new SavedLicence
        {
            Id = Guid.NewGuid().ToString("N")[..10], Name = name.Trim(), Url = url.ToString(),
            NotCommercial = notCommercial, NoChanges = noChanges, PersonalUseOnly = personalOnly, LastChecked = when,
        };
        l.Snapshots.Add(WriteSnapshot(paths, l.Name, url, src, when));
        index.Licences.Add(l);
        Save(paths, index);
        return l;
    }

    /// <summary>
    /// "Check for changes": compares newly read text with the newest copy. The same text only records the check; different
    /// text is saved as a new dated copy beside the old ones (never over them). Returns true when it changed.
    /// </summary>
    public static bool AddIfChanged(LibraryPaths paths, SavedLicenceIndex index, SavedLicence l, LicenceSource src, DateTime when)
    {
        var latest = Present(paths, l).LastOrDefault();
        bool same = false;
        if (latest != null)
        {
            var old = File.ReadAllBytes(paths.Full(latest.File));
            same = src.Bytes != null
                ? old.AsSpan().SequenceEqual(src.Bytes)
                : !latest.File.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                  && CleanText(BodyOf(Encoding.UTF8.GetString(old))) == CleanText(src.Text ?? "");
        }
        l.LastChecked = when;
        if (!same) l.Snapshots.Add(WriteSnapshot(paths, l.Name, new Uri(l.Url), src, when));
        Save(paths, index);
        return !same;
    }

    /// <summary>Library paths of this licence's copies that packs point at (their proof, so they stay).</summary>
    public static List<string> UsedBy(Catalogue? cat, SavedLicence l)
    {
        if (cat == null) return new();
        var files = l.Snapshots.Select(s => s.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return cat.LicenceLinks.Where(x => files.Contains(x.File) && x.Members.Count > 0).Select(x => x.File)
            .Concat(cat.Packs.Where(p => p.LicenceFile != null && files.Contains(p.LicenceFile)).Select(p => p.LicenceFile!))
            .Concat(cat.Imported.Where(i => i.LicenceFile != null && files.Contains(i.LicenceFile)).Select(i => i.LicenceFile!))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Removes a saved licence no pack uses: its text copies move to _ToDelete/Removed licences (logged, so Undo on the
    /// History page brings them and the licence back). Returns a problem, or null when done.
    /// </summary>
    public static string? Remove(LibraryPaths paths, Catalogue? cat, SavedLicence l, out string? batch)
    {
        batch = null;
        var used = UsedBy(cat, l);
        if (used.Count > 0)
            return $"Packs use \"{l.Name}\", so its text stays in _Licenses as their proof. Untick \"Offer on import\" to stop it showing in the import list.";
        var ops = new FileOps(paths);
        batch = ops.NewBatch();
        foreach (var s in Present(paths, l))
        {
            var name = Path.GetFileName(s.File);
            var to = $"{BinFolder}/{name}";
            for (int i = 2; File.Exists(paths.Full(to)); i++) to = $"{BinFolder}/{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            if (ops.Move(s.File, to, batch, $"Remove saved licence {l.Name}") is { } err) return $"Couldn't move {s.File}: {err}";
        }
        return null;
    }

    /// <summary>The newest text copy's bytes and file name, for writing a pack's licence on import, or null.</summary>
    public static (byte[] Bytes, string Name)? LatestCopy(LibraryPaths paths, SavedLicence l)
    {
        var s = Present(paths, l).LastOrDefault();
        return s == null ? null : (File.ReadAllBytes(paths.Full(s.File)), Path.GetFileName(s.File));
    }
}
