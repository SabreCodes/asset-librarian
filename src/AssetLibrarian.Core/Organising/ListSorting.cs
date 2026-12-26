using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Preview;

namespace AssetLibrarian.Core.Organising;

/// <summary>How a list of files is sorted. Every list of names starts at Name A to Z.</summary>
public enum FileSort { NameAToZ, NameZToA, Largest, Kind, Pack, Newest }

public static class ListSorting
{
    /// <summary>The Sort by choices for file lists, in <see cref="FileSort"/> order.</summary>
    public static readonly IReadOnlyList<string> FileChoices = new[]
    {
        "Name A to Z", "Name Z to A", "Size (largest first)", "Kind", "Pack", "Date changed (newest first)",
    };

    public static FileSort Parse(string? label)
    {
        var i = label == null ? -1 : FileChoices.ToList().IndexOf(label);
        return i < 0 ? FileSort.NameAToZ : (FileSort)i;
    }

    /// <summary>Sorts files. Ties always fall back to the name, A to Z, with numbers in number order.</summary>
    public static IEnumerable<AssetRecord> Sort(IEnumerable<AssetRecord> items, FileSort sort, Func<AssetRecord, string>? packName = null)
    {
        var name = NaturalOrder.Instance;
        return sort switch
        {
            FileSort.NameZToA => items.OrderByDescending(a => a.Name, name),
            FileSort.Largest => items.OrderByDescending(a => a.Size).ThenBy(a => a.Name, name),
            FileSort.Kind => items.OrderBy(a => a.Kind.ToString(), StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Name, name),
            FileSort.Pack => items.OrderBy(a => packName?.Invoke(a) ?? a.PackKey, name).ThenBy(a => a.Name, name),
            FileSort.Newest => items.OrderByDescending(a => a.Modified).ThenBy(a => a.Name, name),
            _ => items.OrderBy(a => a.Name, name),
        };
    }
}

/// <summary>One row of the Library or Source list: a file, or a package with what's inside it shown under it.</summary>
public sealed record PackageRow(AssetRecord Record, int Depth, int Inside, bool Open)
{
    /// <summary>For a package: the files inside it that passed the filters, sorted (shown when it's opened).</summary>
    public IReadOnlyList<AssetRecord>? Kids { get; init; }
}

/// <summary>
/// The Library and Source lists: each .unitypackage, .zip, .rar or .7z is one row that opens to show its files.
/// While searching (or picking a kind), a package with matching files inside is listed and opened, showing only them.
/// </summary>
public static class PackageTree
{
    /// <param name="matches">Every file that passed the filters, at the top level and inside packages.</param>
    /// <param name="packageAt">The package record at a library path (to list a package whose files match but it doesn't).</param>
    /// <param name="choice">True if the user opened the package at this path, false if they closed it, null if neither.</param>
    /// <param name="filtering">True while searching or picking a kind: packages with matches inside open by themselves.</param>
    /// <param name="keyOf">Which package a file belongs to: its path by default. With several libraries listed together,
    /// pass one that includes the library, so same-named packages in two libraries stay apart. packageAt and choice get this key.</param>
    public static List<PackageRow> Build(IEnumerable<AssetRecord> matches, FileSort sort, Func<AssetRecord, string>? packName,
        Func<string, AssetRecord?> packageAt, Func<string, bool?> choice, bool filtering, Func<AssetRecord, string>? keyOf = null)
    {
        keyOf ??= a => a.Path;
        var all = matches.ToList();
        var top = all.Where(a => !a.IsInContainer).ToList();
        var inside = all.Where(a => a.IsInContainer).GroupBy(keyOf, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var listed = top.Select(keyOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var autoOpen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in inside.Keys.ToList())
        {
            if (listed.Contains(path)) { if (filtering) autoOpen.Add(path); continue; }
            if (filtering && packageAt(path) is { } pkg) { top.Add(pkg); listed.Add(path); autoOpen.Add(path); continue; }
            // A package that didn't pass the filters: its files show only while searching.
            if (filtering) top.AddRange(inside[path]);
            inside.Remove(path);
        }
        var rows = new List<PackageRow>();
        foreach (var a in ListSorting.Sort(top, sort, packName))
        {
            if (a.IsInContainer) { rows.Add(new PackageRow(a, 0, 0, false)); continue; }
            var key = keyOf(a);
            var kids = inside.GetValueOrDefault(key);
            var open = kids is { Count: > 0 } && (choice(key) ?? autoOpen.Contains(key));
            // Closed packages sort their files only when opened: a big library has many packages with thousands inside.
            var sorted = kids == null ? null : new SortedOnDemand(kids, sort, packName);
            rows.Add(new PackageRow(a, 0, kids?.Count ?? 0, open) { Kids = sorted });
            if (open) rows.AddRange(sorted!.Select(k => new PackageRow(k, 1, 0, false)));
        }
        return rows;
    }
}

/// <summary>A pack in the Library or Source list: a heading that opens and closes over the pack's rows.</summary>
/// <param name="Files">The pack's top-level rows (loose files and packages), sorted.</param>
/// <param name="HeldBack">True if it starts closed only because the list was already long enough.</param>
public sealed record PackGroup(string Key, IReadOnlyList<PackageRow> Files, bool Open, bool HeldBack);

/// <summary>Puts the rows of a list under their packs. Every pack gets a heading, however long the list is.</summary>
public static class PackGroups
{
    /// <param name="rows">The sorted rows; files inside packages (Depth above 0) are left to their package.</param>
    /// <param name="keyOf">Which pack a file belongs to (include the library when several are listed together).</param>
    /// <param name="packName">The name a pack is sorted by.</param>
    /// <param name="choice">True if the user opened this pack, false if they collapsed it, null if neither (it starts open).</param>
    /// <param name="cap">How many rows may start open. Packs past that start closed unless the user opened them.</param>
    public static List<PackGroup> Build(IEnumerable<PackageRow> rows, FileSort sort, Func<AssetRecord, string> keyOf,
        Func<AssetRecord, string> packName, Func<string, bool?> choice, int cap)
    {
        var groups = new List<(string Key, string Name, List<PackageRow> Files)>();
        var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            if (r.Depth > 0) continue;
            var key = keyOf(r.Record);
            if (!at.TryGetValue(key, out var i)) { at[key] = i = groups.Count; groups.Add((key, packName(r.Record), new())); }
            groups[i].Files.Add(r);
        }
        // Size and date keep the order the packs turned up in: the pack with the largest (or newest) file comes first.
        var ordered = sort switch
        {
            FileSort.Largest or FileSort.Newest => groups,
            FileSort.NameZToA => groups.OrderByDescending(g => g.Name, NaturalOrder.Instance).ToList(),
            _ => groups.OrderBy(g => g.Name, NaturalOrder.Instance).ToList(),
        };
        static int Size(List<PackageRow> files) => files.Sum(r => 1 + (r.Open ? r.Inside : 0));
        var used = ordered.Where(g => choice(g.Key) == true).Sum(g => (long)Size(g.Files));
        var result = new List<PackGroup>(ordered.Count);
        foreach (var g in ordered)
        {
            if (choice(g.Key) is { } picked) { result.Add(new PackGroup(g.Key, g.Files, picked, false)); continue; }
            var size = Size(g.Files);
            var open = ordered.Count == 1 || used + size <= cap;
            if (open) used += size;
            result.Add(new PackGroup(g.Key, g.Files, open, !open));
        }
        return result;
    }
}

/// <summary>A list that sorts itself the first time its items are read (its count is known straight away).</summary>
public sealed class SortedOnDemand : IReadOnlyList<AssetRecord>
{
    private readonly List<AssetRecord> _items;
    private readonly FileSort _sort;
    private readonly Func<AssetRecord, string>? _packName;
    private List<AssetRecord>? _sorted;

    public SortedOnDemand(List<AssetRecord> items, FileSort sort, Func<AssetRecord, string>? packName)
    {
        _items = items; _sort = sort; _packName = packName;
    }

    private List<AssetRecord> Sorted
    {
        get
        {
            if (_sorted != null) return _sorted;
            var s = ListSorting.Sort(_items, _sort, _packName).ToList();
            Interlocked.CompareExchange(ref _sorted, s, null);
            return _sorted!;
        }
    }

    public int Count => _items.Count;
    public AssetRecord this[int index] => Sorted[index];
    public IEnumerator<AssetRecord> GetEnumerator() => Sorted.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
