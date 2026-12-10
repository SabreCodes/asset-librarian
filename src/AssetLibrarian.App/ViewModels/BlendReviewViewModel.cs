using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.App.Services;
using AssetLibrarian.Core.Blender;
using AssetLibrarian.Core.Preview;

namespace AssetLibrarian.App.ViewModels;

/// <summary>An image found in the .blend, ticked if it belongs to the group.</summary>
public partial class BlendImageChoice : ObservableObject
{
    public string Name { get; init; } = "";
    public string? File { get; init; }
    public Bitmap? Thumb { get; init; }
    public string Info { get; init; } = "";
    /// <summary>What the image is for: colour, or a normal/specular/... map that goes with the colour.</summary>
    public MapKind Kind { get; init; }
    public bool IsColour => Kind == MapKind.Colour;
    [ObservableProperty] private bool _ticked;
    public Action? Changed { get; set; }
    partial void OnTickedChanged(bool value) => Changed?.Invoke();
}

/// <summary>One suggested model on the grouping screen.</summary>
public partial class BlendGroupItem : ObservableObject, IModelPreviewTarget
{
    public ModelCamera Camera { get; } = new();
    public bool CanInteract => Thumbnail != null;
    public void RotateModel(double dx, double dy) { Camera.Rotate(dx, dy); _owner.Render(this); }
    public void PanModel(double dx, double dy) { Camera.Pan(dx, dy); _owner.Render(this); }
    public void ZoomModel(double delta) { Camera.ZoomBy(delta); _owner.Render(this); }
    public void ResetView() { Camera.Reset(); _owner.Render(this); }

    public BlendGroup Group { get; }
    private readonly BlendReviewViewModel _owner;
    public BlendGroupItem(BlendGroup g, BlendReviewViewModel owner) { Group = g; _owner = owner; _name = g.Name; _include = g.Include; _asVariants = g.AsVariants; }

    [ObservableProperty] private string _name;
    [ObservableProperty] private bool _include;
    [ObservableProperty] private bool _asVariants;
    [ObservableProperty] private Bitmap? _thumbnail;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MergeHint))] private string? _mergeInto;
    /// <summary>The model this one looks like a numbered copy of ("Plank" for "Plank.2"), or null.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MergeHint))] private string? _suggestedMerge;
    public string MergeHint => SuggestedMerge != null && SuggestedMerge == MergeInto ? $"Looks like a copy of {SuggestedMerge}: click Merge to join them." : "";
    [ObservableProperty] private string? _previewTexture;
    public ObservableCollection<BlendImageChoice> Images { get; } = new();
    public ObservableCollection<string> TextureChoices { get; } = new();
    public ObservableCollection<string> OtherGroups { get; } = new();

    partial void OnNameChanged(string value) { Group.Name = value.Trim(); _owner.NamesChanged(); }
    partial void OnIncludeChanged(bool value) => Group.Include = value;
    partial void OnAsVariantsChanged(bool value) => Group.AsVariants = value;
    partial void OnPreviewTextureChanged(string? value) => _owner.Render(this);

    // ---------- Colours on one texture sheet ----------
    public bool IsAtlas => Group.Colours is { Count: > 1 };
    public string ColoursText => IsAtlas ? $"🎨 {Group.Colours!.Count} colours from one texture sheet" +
        (Group.DroppedCopies > 0 ? $" ({Group.DroppedCopies} copies of them, e.g. turned another way, left out)" : "") : "";
    public ObservableCollection<string> ColourChoices { get; } = new();
    [ObservableProperty] private string? _previewColour;
    partial void OnPreviewColourChanged(string? value) => _owner.Render(this);
    /// <summary>UV offset from the exported part's own square to the picked colour's square.</summary>
    public System.Numerics.Vector2 ColourOffset
    {
        get
        {
            if (!IsAtlas || PreviewColour == null) return default;
            var c = Group.Colours!.FirstOrDefault(x => x.Name == PreviewColour);
            var b = Group.Colours![0];
            return c == null ? default : new((float)(c.U - b.U), (float)(c.V - b.V));
        }
    }
    public void RefreshColours()
    {
        ColourChoices.Clear();
        foreach (var c in Group.Colours ?? new()) ColourChoices.Add(c.Name);
        PreviewColour = ColourChoices.FirstOrDefault();
        OnPropertyChanged(nameof(IsAtlas)); OnPropertyChanged(nameof(ColoursText));
    }
    [RelayCommand] private void SeparateColours() => _owner.SeparateColours(this);

    public string PartsText => Group.Parts.Count == 1 ? $"1 part: {Group.Parts[0]}" : $"{Group.Parts.Count} parts: {string.Join(", ", Group.Parts)}";
    public string DuplicateText => Group.DuplicateOf == null ? "" : $"Same shape as {Group.DuplicateOf}: left out so you keep one copy. Tick Include to keep it anyway.";
    public bool CanSplit => Group.Parts.Count > 1;

    public void ImagesChanged()
    {
        Group.Images = Images.Where(i => i.Ticked).Select(i => i.Name).ToList();
        Group.Maps = Images.Where(i => !i.IsColour).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Group.MapKinds = Images.Where(i => !i.IsColour).ToDictionary(i => i.Name, i => i.Kind, StringComparer.OrdinalIgnoreCase);
        if (Images.Count(i => i.Ticked && i.IsColour) < 2 && AsVariants) AsVariants = false;
        var keep = PreviewTexture;
        TextureChoices.Clear();
        TextureChoices.Add("(no texture)");
        // Only colour textures are worth previewing with; normal/specular maps go with them.
        foreach (var n in Images.Where(i => i.Ticked && i.IsColour).Select(i => i.Name)) TextureChoices.Add(n);
        PreviewTexture = keep != null && TextureChoices.Contains(keep) ? keep : TextureChoices.Count > 1 ? TextureChoices[1] : TextureChoices[0];
        OnPropertyChanged(nameof(AsVariantsVisible));
    }

    public bool AsVariantsVisible => Images.Count(i => i.Ticked && i.IsColour) > 1;

    public void Refresh() { OnPropertyChanged(nameof(PartsText)); OnPropertyChanged(nameof(DuplicateText)); OnPropertyChanged(nameof(CanSplit)); }

    [RelayCommand] private void Merge() { if (MergeInto != null) _owner.Merge(this, MergeInto); }
    [RelayCommand] private void Split() => _owner.Split(this);
}

/// <summary>
/// The .blend grouping screen: each suggested model with a picture, an editable name, copies marked, and the
/// textures to use (or to keep as swappable variants). Nothing is written until Continue.
/// </summary>
public partial class BlendReviewViewModel : DialogBase
{
    public BlendAnalysis Analysis { get; }
    public string BlendFile { get; }
    public ObservableCollection<BlendGroupItem> Groups { get; } = new();
    public string Header { get; }
    public string Intro { get; }
    /// <summary>"continue", "skip" or "stop" once closed.</summary>
    public string Outcome { get; private set; } = "stop";
    private readonly Dictionary<string, PreviewModel?> _parts = new();
    private readonly Dictionary<string, Pixels?> _pixels = new();

    public BlendReviewViewModel(string blendFile, BlendAnalysis a)
    {
        BlendFile = blendFile;
        Analysis = a;
        Header = $"{Path.GetFileName(blendFile)}  ·  {a.Parts.Count} part(s), {a.Images.Count(i => i.File != null)} image(s)  ·  Blender {a.Blender}";
        var unlinked = a.Images.Count(i => !i.Linked && i.File != null);
        Intro = "Each card is one model that will be saved as its own FBX. Rename them, merge parts that belong together, split ones that don't, " +
                "and pick their textures. Copies with the same shape are left out so you keep one." +
                (unlinked > 0 ? $" {unlinked} image(s) in this file aren't used by any material, which is why textures can look missing: tick them where they belong." : "");
        foreach (var g in BlendPack.Suggest(a)) Groups.Add(Make(g));
        _found = Groups.ToList();
        Sort();
        NamesChanged();
        foreach (var g in Groups) Render(g);
    }

    private BlendGroupItem Make(BlendGroup g)
    {
        var item = new BlendGroupItem(g, this);
        foreach (var img in Analysis.Images.Where(i => i.File != null))
        {
            Bitmap? thumb = null;
            try { thumb = BitmapHelper.Load(Path.Combine(Analysis.Folder, "images", img.File!), 64); } catch (Exception) { }
            var kind = KindOf(img);
            var c = new BlendImageChoice
            {
                Name = img.Name, File = img.File, Thumb = thumb, Ticked = g.Images.Contains(img.Name), Kind = kind,
                Info = $"{img.Width}×{img.Height}" + (kind != MapKind.Colour ? " · " + TextureGuess.Describe(kind) : "") + (img.Linked ? "" : " · not used by any material"),
            };
            c.Changed = () => { item.ImagesChanged(); };
            item.Images.Add(c);
        }
        item.ImagesChanged();
        item.RefreshColours();
        return item;
    }

    /// <summary>
    /// Refills every card's Merge list (A to Z, numbers in number order) and pre-fills the box for numbered copies:
    /// "Plank.2" gets "Plank" (or the lowest-numbered Plank). A choice the user made is kept.
    /// </summary>
    public void NamesChanged()
    {
        var names = Groups.Select(g => g.Group.Name).OrderBy(n => n, AssetLibrarian.Core.Preview.NaturalOrder.Instance).ToList();
        int suggested = 0;
        foreach (var g in Groups)
        {
            var keep = g.MergeInto;
            g.OtherGroups.Clear();
            foreach (var n in names.Where(n => n != g.Group.Name)) g.OtherGroups.Add(n);
            var target = PartNames.MergeTarget(g.Group.Name, names);
            if (target != null && g.Include) suggested++;
            g.SuggestedMerge = target;
            g.MergeInto = keep != null && g.OtherGroups.Contains(keep) ? keep : target;
        }
        SuggestedMerges = suggested;
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MergeAllText), nameof(HasSuggestedMerges))] private int _suggestedMerges;
    public bool HasSuggestedMerges => SuggestedMerges > 0;
    public string MergeAllText => $"Merge all numbered copies ({SuggestedMerges})";

    /// <summary>Merges every numbered copy into its suggested model in one go ("Plank.2" into "Plank"). Split undoes it.</summary>
    [RelayCommand]
    private void MergeAllSuggested()
    {
        var plan = PartNames.Suggestions(Groups.Select(g => g.Group.Name).ToList());
        foreach (var (from, into) in plan)
        {
            var g = Groups.FirstOrDefault(x => x.Group.Name == from);
            // Copies left out as the same shape stay left out.
            if (g != null && g.Include && Groups.Any(x => x.Group.Name == into && x != g)) Merge(g, into);
        }
        Sort();
    }

    // ---------- Sort ----------
    public IReadOnlyList<string> SortChoices { get; } = new[] { "Name A to Z", "Name Z to A", "Most parts first", "As found in the file" };
    [ObservableProperty] private string _sortBy = "Name A to Z";
    partial void OnSortByChanged(string value) => Sort();
    private List<BlendGroupItem>? _found;

    private void Sort()
    {
        _found ??= Groups.ToList();
        IEnumerable<BlendGroupItem> order = SortBy switch
        {
            "Name Z to A" => Groups.OrderByDescending(g => g.Group.Name, AssetLibrarian.Core.Preview.NaturalOrder.Instance),
            "Most parts first" => Groups.OrderByDescending(g => g.Group.Parts.Count).ThenBy(g => g.Group.Name, AssetLibrarian.Core.Preview.NaturalOrder.Instance),
            "As found in the file" => Groups.OrderBy(g => { var i = _found.IndexOf(g); return i < 0 ? int.MaxValue : i; }),
            _ => Groups.OrderBy(g => g.Group.Name, AssetLibrarian.Core.Preview.NaturalOrder.Instance),
        };
        var sorted = order.ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            var at = Groups.IndexOf(sorted[i]);
            if (at != i) Groups.Move(at, i);
        }
    }

    public void Merge(BlendGroupItem from, string intoName)
    {
        var into = Groups.FirstOrDefault(g => g.Group.Name == intoName && g != from);
        if (into == null) return;
        into.Group.Parts.AddRange(from.Group.Parts);
        // A kept model merged into one that was left out (a same-shape copy) keeps it: its parts would vanish otherwise.
        if (from.Include && !into.Include) into.Include = true;
        foreach (var i in from.Images.Where(i => i.Ticked)) into.Images.First(x => x.Name == i.Name).Ticked = true;
        foreach (var g in Groups.Where(g => g.Group.DuplicateOf == from.Group.Name)) { g.Group.DuplicateOf = null; g.Refresh(); }
        Groups.Remove(from);
        into.Refresh();
        NamesChanged();
        Render(into);
    }

    public void Split(BlendGroupItem g)
    {
        var rest = g.Group.Parts.Skip(1).ToList();
        g.Group.Parts.RemoveRange(1, rest.Count);
        int at = Groups.IndexOf(g);
        foreach (var p in rest)
        {
            var ng = Make(new BlendGroup { Name = $"{g.Group.Name} - {p}", Parts = { p }, Images = g.Group.Images.ToList(), AsVariants = g.Group.AsVariants });
            Groups.Insert(++at, ng);
            Render(ng);
        }
        g.Refresh();
        NamesChanged();
        Render(g);
    }

    /// <summary>Undo the colour-sheet grouping: each colour becomes its own model again (its own mesh).</summary>
    public void SeparateColours(BlendGroupItem g)
    {
        var parts = g.Group.ColourParts;
        var colours = g.Group.Colours;
        if (parts == null || colours == null) return;
        g.Group.Colours = null; g.Group.ColourParts = null; g.Group.UvShift = null;
        int at = Groups.IndexOf(g);
        for (int i = 1; i < parts.Count; i++)
        {
            var ng = Make(new BlendGroup { Name = $"{g.Group.Name} - {colours[i].Name}", Parts = { parts[i] }, Images = g.Group.Images.ToList() });
            Groups.Insert(++at, ng);
            Render(ng);
        }
        g.RefreshColours();
        g.Refresh();
        NamesChanged();
        Render(g);
    }

    private readonly Dictionary<string, MapKind> _kinds = new();
    /// <summary>From the name ("booksN.png" is a normal map), or for a plain name, from how it looks (normal maps are lavender-blue).</summary>
    private MapKind KindOf(BlendImage img)
    {
        var key = img.File ?? img.Name;
        if (_kinds.TryGetValue(key, out var k)) return k;
        k = TextureGuess.KindOf(img.File ?? img.Name);
        if (k == MapKind.Colour && TextureGuess.KindOf(img.Name) is var byName && byName != MapKind.Colour) k = byName;
        if (k == MapKind.Colour && img.File != null)
        {
            try
            {
                if (!_pixels.TryGetValue(img.File, out var px)) _pixels[img.File] = px = BitmapHelper.LoadPixels(Path.Combine(Analysis.Folder, "images", img.File));
                if (px != null && TextureGuess.LooksLikeNormalMap(px)) k = MapKind.Normal;
            }
            catch (Exception) { }
        }
        return _kinds[key] = k;
    }

    /// <summary>Draws the group's parts together, with the texture picked for the preview.</summary>
    public void Render(BlendGroupItem g)
    {
        try
        {
            var model = new PreviewModel();
            foreach (var pid in g.Group.Parts)
            {
                if (!_parts.TryGetValue(pid, out var pm))
                {
                    var part = Analysis.Parts.FirstOrDefault(p => p.Id == pid);
                    pm = part?.File == null ? null : ModelPreview.Load(Path.Combine(Analysis.Folder, part.File));
                    _parts[pid] = pm;
                }
                if (pm != null) model.Meshes.AddRange(pm.Meshes);
            }
            Pixels? tex = null;
            if (g.PreviewTexture is { } t && Analysis.Images.FirstOrDefault(i => i.Name == t) is { File: { } f })
            {
                if (!_pixels.TryGetValue(f, out tex)) _pixels[f] = tex = BitmapHelper.LoadPixels(Path.Combine(Analysis.Folder, "images", f));
            }
            var shift = g.ColourOffset;
            foreach (var m in model.Meshes) { m.Texture = tex; m.UvOffset = shift; }
            g.Thumbnail = model.Meshes.Count == 0 ? null : BitmapHelper.ToBitmap(ModelPreview.Render(model, 280, 180, g.Camera.Yaw, g.Camera.Pitch + 5, g.Camera.Zoom, 0xFF22262C, g.Camera.PanX, g.Camera.PanY));
        }
        catch (Exception) { g.Thumbnail = null; }
    }

    public string? Problem =>
        Groups.Where(g => g.Include).Select(g => g.Group.Name).GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1) ? "Two models have the same name. Rename one."
        : Groups.Any(g => g.Include && string.IsNullOrWhiteSpace(g.Group.Name)) ? "Every model needs a name."
        : !Groups.Any(g => g.Include) ? "Nothing is ticked to keep."
        : null;

    [RelayCommand]
    private void Continue()
    {
        foreach (var g in Groups.Where(g => g.Include)) g.Group.DuplicateOf = null; // ticked copies are kept on purpose
        if (Problem is { } p) { Message = p; return; }
        Outcome = "continue";
        Close();
    }

    [ObservableProperty] private string _message = "";
    [RelayCommand] private void SkipFile() { Outcome = "skip"; Close(); }
    [RelayCommand] private void Stop() { Outcome = "stop"; Close(); }
}
