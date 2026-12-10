using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using AssetLibrarian.App.Services;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Preview;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One file inside a .unitypackage (Id = its GUID) or a zip/rar/7z (Id = its path in the archive).</summary>
public sealed class PackageItem
{
    public string Id { get; init; } = "";
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public AssetKind Kind { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path)?.Replace('\\', '/') ?? "";
    public string SizeText => CatalogueExporter.Bytes(Size);
}

/// <summary>One type of file in the package (Models, Textures...), folded or open.</summary>
public partial class PackageSection : ObservableObject
{
    public string Name { get; init; } = "";
    public List<PackageItem> All { get; init; } = new();
    public ObservableCollection<PackageItem> Items { get; } = new();
    public string Header => Items.Count == All.Count ? $"{Name}  ({All.Count:N0})" : $"{Name}  ({Items.Count:N0} of {All.Count:N0})";
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private PackageItem? _selected;
    public Action<PackageSection, PackageItem?>? Picked { get; set; }
    partial void OnSelectedChanged(PackageItem? value) => Picked?.Invoke(this, value);

    public void Filter(string text, string sort = "Name A to Z")
    {
        Items.Clear();
        var name = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
        var q = All.Where(i => text.Length == 0 || i.Path.Contains(text, StringComparison.OrdinalIgnoreCase));
        q = sort switch
        {
            "Name Z to A" => q.OrderByDescending(i => i.Name, name),
            "Size (largest first)" => q.OrderByDescending(i => i.Size),
            "Folder" => q.OrderBy(i => i.Folder, name).ThenBy(i => i.Name, name),
            _ => q.OrderBy(i => i.Name, name),
        };
        foreach (var i in q.Take(2000)) Items.Add(i);
        OnPropertyChanged(nameof(Header));
    }
}

/// <summary>
/// What's inside a .unitypackage, zip, rar or 7z: its files grouped by type, searchable, and a preview of the one you
/// click (models with their textures, images, sounds, text). Only reads the package; files are pulled out to the app's
/// scratch folder for previews.
/// </summary>
public partial class PackageContentsViewModel : ObservableObject
{
    private readonly Func<Task<string?>> _packageFile;
    private readonly string _temp;
    private string? _pkg;
    private bool _isArchive;
    private string Noun => _isArchive ? "archive" : "package";
    private List<PackageItem> _items = new();
    private CancellationTokenSource? _previewCts;
    private readonly AudioPlayer _audio = new();
    private string? _soundFile;

    /// <summary>The 3D preview, the same one the Library and Import review use.</summary>
    public ModelViewer Viewer { get; } = new();

    /// <param name="packageFile">Gives the .unitypackage or archive on disk (it may first need pulling out of a zip).</param>
    public PackageContentsViewModel(Func<Task<string?>> packageFile, string tempDir)
    {
        _packageFile = packageFile;
        _temp = tempDir;
        _audio.Stopped += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => IsPlaying = false);
    }

    public ObservableCollection<PackageSection> Sections { get; } = new();
    [ObservableProperty] private string _summary = "Reading what's inside...";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private Bitmap? _previewImage;
    [ObservableProperty] private string? _previewText;
    [ObservableProperty] private string? _previewInfo;
    [ObservableProperty] private bool _isModelPreview;
    [ObservableProperty] private bool _hasPreview;
    [ObservableProperty] private bool _isAudioPreview;
    [ObservableProperty] private bool _isPlaying;
    public string PlayText => IsPlaying ? "■ Stop" : "▶ Play";
    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayText));

    /// <summary>Stops a sound that's playing (called when this listing is closed or replaced).</summary>
    public void StopSound() { _audio.Stop(); IsPlaying = false; }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void PlaySound()
    {
        if (IsPlaying) { StopSound(); return; }
        if (_soundFile == null) return;
        if (!_audio.IsSupported) { PreviewInfo += "\nSound playback works on Windows."; return; }
        try { _audio.Play(_soundFile); IsPlaying = true; }
        catch (Exception e) { PreviewInfo += "\nCan't play this file: " + e.Message; }
    }

    partial void OnSearchChanged(string value) { foreach (var s in Sections) s.Filter(value.Trim(), SortBy); }

    public IReadOnlyList<string> SortChoices { get; } = new[] { "Name A to Z", "Name Z to A", "Size (largest first)", "Folder" };
    [ObservableProperty] private string _sortBy = "Name A to Z";
    partial void OnSortByChanged(string value) { foreach (var s in Sections) s.Filter(Search.Trim(), value); }

    private static readonly string[] Order = { "Models", "Prefabs", "Textures", "Materials", "Sounds", "Animations", "Scenes", "Shaders", "Scripts", "Other" };

    private static string SectionOf(AssetKind k) => k switch
    {
        AssetKind.Model => "Models",
        AssetKind.Prefab => "Prefabs",
        AssetKind.Texture => "Textures",
        AssetKind.Material => "Materials",
        AssetKind.Audio => "Sounds",
        AssetKind.Animation or AssetKind.AnimatorController => "Animations",
        AssetKind.Scene => "Scenes",
        AssetKind.Shader => "Shaders",
        AssetKind.Script => "Scripts",
        _ => "Other",
    };

    public async Task LoadAsync()
    {
        try
        {
            _pkg = await _packageFile();
            if (_pkg == null) { Summary = "Couldn't open it."; return; }
            _isArchive = Classifier.Classify(_pkg) == AssetKind.Archive;
            var pkg = _pkg;
            var list = await Task.Run(() => _isArchive ? ContainerAccess.ArchiveContents(pkg) : UnityPackageReader.Contents(pkg));
            _items = list.Select(x => new PackageItem { Id = x.Item1, Path = x.Item2, Size = x.Item3, Kind = Classifier.Classify(x.Item2) }).ToList();
            var groups = _items.GroupBy(i => SectionOf(i.Kind)).OrderBy(g => Array.IndexOf(Order, g.Key)).ToList();
            Summary = $"{_items.Count:N0} files, {CatalogueExporter.Bytes(_items.Sum(i => i.Size))}: " +
                      string.Join(", ", groups.Select(g => $"{g.Count():N0} {g.Key.ToLowerInvariant()}"));
            foreach (var g in groups)
            {
                var s = new PackageSection { Name = g.Key, All = g.ToList(), IsExpanded = g.Key == "Models", Picked = OnPicked };
                s.Filter("", SortBy);
                Sections.Add(s);
            }
            if (_items.Count == 0) Summary = $"This {Noun} has no files in it.";
        }
        catch (Exception e) { Summary = $"Couldn't read the {Noun}: " + e.Message; }
    }

    /// <summary>Pulls the given items out to the scratch folder: item id → file. Missing ones are left out.</summary>
    private Dictionary<string, string> Extract(IEnumerable<PackageItem> items, CancellationToken ct)
    {
        var list = items.ToList();
        if (_isArchive)
        {
            // An .obj needs its .mtl beside it to find its colours and textures.
            var extra = list.Where(i => System.IO.Path.GetExtension(i.Path).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                .SelectMany(o => _items.Where(x => x.Folder == o.Folder && System.IO.Path.GetExtension(x.Path).Equals(".mtl", StringComparison.OrdinalIgnoreCase)));
            return ContainerAccess.ExtractArchiveToTemp(_pkg!, list.Concat(extra).Select(i => i.Id).Distinct().ToList(), _temp, ct);
        }
        return UnityPackageReader.ExtractManyToTemp(_pkg!, list.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => System.IO.Path.GetExtension(g.First().Path)), _temp, ct);
    }

    private bool _picking;
    private void OnPicked(PackageSection from, PackageItem? item)
    {
        if (_picking || item == null) return;
        _picking = true;
        foreach (var s in Sections.Where(s => s != from)) s.Selected = null; // one selection across all sections
        _picking = false;
        _ = ShowPreview(item);
    }

    private void ResetPreview()
    {
        StopSound(); _soundFile = null; IsAudioPreview = false;
        PreviewImage = null; PreviewText = null; IsModelPreview = false; Viewer.Clear();
    }

    private async Task ShowPreview(PackageItem item)
    {
        _previewCts?.Cancel();
        var cts = _previewCts = new CancellationTokenSource();
        ResetPreview();
        HasPreview = true;
        PreviewInfo = $"{item.Path} · {item.Kind}, {item.SizeText}";
        if (_pkg == null) return;
        var ext = System.IO.Path.GetExtension(item.Path);
        try
        {
            if (item.Size > 300_000_000) { PreviewText = "Too big to preview here."; return; }
            if (Classifier.IsPreviewableImage(ext))
            {
                PreviewText = "Loading...";
                var files = await Task.Run(() => Extract(new[] { item }, cts.Token));
                var bmp = files.TryGetValue(item.Id, out var f) ? await Task.Run(() => BitmapHelper.Load(f)) : null;
                if (cts.IsCancellationRequested) return;
                PreviewText = null; PreviewImage = bmp;
            }
            else if (Classifier.IsPreviewableModel(ext))
            {
                PreviewText = "Loading the model and its texture...";
                var (m, options) = await Task.Run(() => LoadModel(item, cts.Token));
                if (cts.IsCancellationRequested) return;
                PreviewText = null;
                Viewer.Show(m, options); IsModelPreview = true;
                PreviewInfo += $" · {m.Triangles:N0} triangles, {m.Meshes.Count} meshes" + (m.Bones > 0 ? ", rigged" : "") + (m.Animations > 0 ? $", {m.Animations} animation(s)" : "");
            }
            else if (item.Kind == AssetKind.Audio)
            {
                var files = await Task.Run(() => Extract(new[] { item }, cts.Token));
                if (!files.TryGetValue(item.Id, out var f) || cts.IsCancellationRequested) return;
                var (peaks, facts) = await Task.Run(() => AudioPlayer.Describe(f, 600));
                if (cts.IsCancellationRequested) return;
                _soundFile = f; IsAudioPreview = true;
                if (peaks != null) PreviewImage = BitmapHelper.ToBitmap(Waveform.Render(peaks, 600, 160));
                PreviewInfo += "\n" + (facts ?? "The app can't read this kind of sound file, so there's no waveform. Play may still work.");
            }
            else if (Classifier.IsText(ext) || ext is ".mat" or ".prefab" or ".unity" or ".asset" or ".controller" or ".anim")
            {
                var files = await Task.Run(() => Extract(new[] { item }, cts.Token));
                if (!files.TryGetValue(item.Id, out var f) || cts.IsCancellationRequested) return;
                // Only the part that's shown: a big scene or prefab could be hundreds of MB.
                var (text, more) = await Task.Run(() =>
                {
                    using var r = new StreamReader(f);
                    var buf = new char[20000];
                    int n = r.ReadBlock(buf, 0, buf.Length);
                    return (new string(buf, 0, n), r.Peek() >= 0);
                });
                PreviewText = more ? text + "\n..." : text;
            }
            else if (item.Kind is AssetKind.UnityPackage or AssetKind.Archive)
                PreviewText = _isArchive && Classifier.Classify(item.Path) == AssetKind.UnityPackage
                    ? "A Unity package inside this archive. Import the archive to look inside it, or open it in Unity."
                    : "An archive inside this one. Import the outer archive first to look inside it.";
            else PreviewText = "No preview for this kind of file.";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!cts.IsCancellationRequested) PreviewText = "Preview failed: " + e.Message; }
    }

    /// <summary>
    /// The model plus the colour texture its material names (or the best guess from the package), in one pass, and the
    /// package's other colour textures to swap to (the model's own folder first, up to 40).
    /// </summary>
    private (PreviewModel Model, List<TextureOption> Options) LoadModel(PackageItem item, CancellationToken ct)
    {
        var model = Extract(new[] { item }, ct);
        if (!model.TryGetValue(item.Id, out var file)) throw new FileNotFoundException($"The model's data isn't in the {Noun}.");
        var m = ModelPreview.Load(file);
        var textures = _items.Where(i => i.Kind == AssetKind.Texture && Classifier.IsPreviewableImage(System.IO.Path.GetExtension(i.Path))).ToList();
        var colour = textures.Where(t => TextureGuess.LooksLikeColour(t.Name) && !AssetLibrarian.Core.Import.PackIcon.IsPicture(t.Name)).ToList();
        TextureOption Option(PackageItem t) =>
            new(t.Path, () => Extract(new[] { t }, CancellationToken.None).TryGetValue(t.Id, out var tf) ? BitmapHelper.LoadPixels(tf) : null);
        var guess = TextureGuess.Pick(item.Path, textures.Select(t => t.Path));
        var want = new Dictionary<string, PackageItem>(StringComparer.OrdinalIgnoreCase);
        var perMesh = new List<PackageItem?>();
        foreach (var mesh in m.Meshes)
        {
            var named = mesh.TextureName == null ? null
                : textures.FirstOrDefault(t => t.Name.Equals(System.IO.Path.GetFileName(mesh.TextureName), StringComparison.OrdinalIgnoreCase) && TextureGuess.LooksLikeColour(t.Name))
                  ?? textures.FirstOrDefault(t => System.IO.Path.GetFileNameWithoutExtension(t.Name).Equals(System.IO.Path.GetFileNameWithoutExtension(mesh.TextureName), StringComparison.OrdinalIgnoreCase));
            var pick = named ?? (guess == null || mesh.HasOwnColour ? null : textures.FirstOrDefault(t => t.Path == guess)); // its own colour beats a guess
            perMesh.Add(pick);
            if (pick != null) want[pick.Id] = pick;
        }
        if (want.Count > 0)
        {
            var files = Extract(want.Values, ct);
            var cache = new Dictionary<string, Pixels?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < m.Meshes.Count; i++)
            {
                if (perMesh[i] is not { } t || !files.TryGetValue(t.Id, out var f)) continue;
                if (!cache.TryGetValue(t.Id, out var px)) { try { px = BitmapHelper.LoadPixels(f); } catch (Exception) { px = null; } cache[t.Id] = px; }
                m.Meshes[i].Texture = px;
                if (px != null) m.Meshes[i].TextureFile = t.Name;
            }
        }
        // A model shown in its own material colours gets no texture picker: a colour palette on it only looks wrong.
        if (TextureVariants.PlainColourOnly(m)) return (m, new());
        // Only real variations of the texture it uses (Texture_01_A, _01_B...); with none found, the package's colour
        // textures to try, the model's own folder first (up to 40).
        var used = m.Meshes.Select(x => x.TextureFile).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var picks = used.Count > 0
            ? TextureVariants.Of(used, colour, t => t.Name)
            : colour.OrderBy(t => t.Folder == item.Folder ? 0 : 1).ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase).Take(40).ToList();
        return (m, picks.Select(Option).ToList());
    }
}
