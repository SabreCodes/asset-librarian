using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using AssetLibrarian.App.Services;
using AssetLibrarian.Core.Preview;

namespace AssetLibrarian.App.ViewModels;

/// <summary>A colour texture the preview can swap to. Load runs off the UI thread and may return null.</summary>
public sealed record TextureOption(string Name, Func<Pixels?> Load);

/// <summary>
/// The one 3D preview every screen uses (Library, Import review, inside packages and archives), so they all behave the
/// same: drag to turn, Textured/Plain switch, a Texture picker to try other colour textures, and a Part picker to show one
/// object of a file that holds several. Shown by <c>ModelPreviewView</c>. Preview only: nothing here changes any file.
/// </summary>
public partial class ModelViewer : ObservableObject, IModelPreviewTarget
{
    public const string AutoTexture = "As the model sets it";
    private int _width = 480, _height = 300;

    private PreviewModel? _model;
    private PreviewModel? _shown;
    private readonly ModelCamera _camera = new();
    private List<Pixels?> _auto = new();
    private List<string?> _autoFiles = new();
    private List<Pixels?> _current = new();
    private List<TextureOption> _options = new();
    private Vector2 _uvOffset;
    private int _texLoad;
    // The textures each model came with, so going back to a model (e.g. the Main shape) restores them.
    private readonly Dictionary<PreviewModel, List<Pixels?>> _known = new();

    [ObservableProperty] private Bitmap? _image;
    [ObservableProperty] private bool _isActive;
    /// <summary>Textured or plain grey. Stays as you set it when the next model opens.</summary>
    [ObservableProperty] private bool _showTextures = true;
    [ObservableProperty] private bool _hasTextures;
    public ObservableCollection<string> TextureChoices { get; } = new();
    [ObservableProperty] private string? _texture;
    [ObservableProperty] private bool _hasTextureChoices;
    public ObservableCollection<string> PartChoices { get; } = new();
    [ObservableProperty] private string? _part;
    [ObservableProperty] private bool _hasParts;
    [ObservableProperty] private string _partsText = "";

    /// <summary>The whole model (all parts), or null when nothing is shown.</summary>
    public PreviewModel? Model => _model;

    /// <summary>Shows a model whose meshes already have the textures it asks for (the "As the model sets it" choice).</summary>
    public void Show(PreviewModel model, IEnumerable<TextureOption>? options = null)
    {
        _texLoad++;
        _model = model;
        if (!_known.TryGetValue(model, out var auto)) _known[model] = auto = model.Meshes.Select(m => m.Texture).ToList();
        _auto = auto;
        _autoFiles = model.Meshes.Select(m => m.TextureFile).ToList();
        _current = _auto;
        _options = options?.GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList() ?? new();
        _uvOffset = default;
        _camera.Reset();

        TextureChoices.Clear();
        if (_options.Count > 0)
        {
            TextureChoices.Add(AutoTexture);
            foreach (var o in _options) TextureChoices.Add(o.Name);
        }
        HasTextureChoices = TextureChoices.Count > 0;
        _texture = HasTextureChoices ? AutoTexture : null; OnPropertyChanged(nameof(Texture));
        HasTextures = _auto.Any(t => t != null) || _options.Count > 0;

        PartChoices.Clear();
        var parts = PreviewParts.Names(model);
        if (parts.Count > 1) { PartChoices.Add(PreviewParts.Whole); foreach (var p in parts) PartChoices.Add(p); }
        HasParts = PartChoices.Count > 0;
        PartsText = HasParts ? $"{parts.Count} objects in this file" : "";
        _part = HasParts ? PreviewParts.Whole : null; OnPropertyChanged(nameof(Part));
        _shown = model;

        IsActive = true;
        Apply();
    }

    /// <summary>Swaps in another model (e.g. another shape of the same asset) using the textures shown now.</summary>
    public void ReplaceModel(PreviewModel model)
    {
        if (!_known.ContainsKey(model))
        {
            var tex = _current.FirstOrDefault(t => t != null);
            foreach (var m in model.Meshes) m.Texture = tex;
        }
        var options = _options;
        var choice = Texture;
        Show(model, options);
        if (choice != null && choice != AutoTexture && TextureChoices.Contains(choice)) Texture = choice;
    }

    /// <summary>Shows another square of a texture sheet (colour variants that share one atlas).</summary>
    public void SetUvOffset(Vector2 offset)
    {
        _uvOffset = offset;
        if (_model == null) return;
        foreach (var m in _model.Meshes) m.UvOffset = offset;
        Render();
    }

    public void Clear()
    {
        _texLoad++;
        _known.Clear();
        _model = null; _shown = null; _auto = new(); _autoFiles = new(); _current = new(); _options = new();
        Image = null; IsActive = false; HasTextures = false;
        TextureChoices.Clear(); HasTextureChoices = false; _texture = null; OnPropertyChanged(nameof(Texture));
        PartChoices.Clear(); HasParts = false; PartsText = ""; _part = null; OnPropertyChanged(nameof(Part));
    }

    partial void OnShowTexturesChanged(bool value) => Apply();

    partial void OnTextureChanged(string? value)
    {
        if (_model == null || value == null) return;
        int load = ++_texLoad;
        if (value == AutoTexture) { _current = _auto; Apply(); return; }
        var pick = _options.FirstOrDefault(o => o.Name == value);
        if (pick == null) return;
        var model = _model;
        _ = Task.Run(() => { try { return pick.Load(); } catch (Exception) { return null; } }).ContinueWith(t =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_model != model || load != _texLoad) return; // another model or another pick since
                _current = Swap(model, pick.Name, t.Result);
                Apply();
            }));
    }

    /// <summary>
    /// The textures with <paramref name="picked"/> swapped in: on the meshes that show a variation of it (other meshes
    /// keep their own texture), or, when none does, on every mesh that doesn't have a colour of its own.
    /// </summary>
    private List<Pixels?> Swap(PreviewModel model, string picked, Pixels? px)
    {
        var name = System.IO.Path.GetFileName(picked.Replace('\\', '/'));
        bool any = _autoFiles.Any(f => f != null && TextureVariants.AreVariations(f, name));
        return model.Meshes.Select((m, i) =>
        {
            var auto = i < _auto.Count ? _auto[i] : null;
            var file = i < _autoFiles.Count ? _autoFiles[i] : null;
            if (any) return file != null && TextureVariants.AreVariations(file, name) ? px : auto;
            return m.HasOwnColour && auto == null ? null : px;
        }).ToList();
    }

    partial void OnPartChanged(string? value)
    {
        if (_model == null) return;
        _shown = PreviewParts.Only(_model, value);
        _camera.Reset(); // frame the part that's shown
        Render();
    }

    private void Apply()
    {
        if (_model == null) return;
        for (int i = 0; i < _model.Meshes.Count; i++)
        {
            _model.Meshes[i].Texture = ShowTextures && i < _current.Count ? _current[i] : null;
            _model.Meshes[i].UvOffset = _uvOffset;
        }
        Render();
    }

    /// <summary>
    /// Picture size for the space the preview has on screen (in device pixels), so it fills the panel at its shape
    /// (landscape in a side panel) instead of a fixed square. Very large areas render smaller and are scaled up.
    /// </summary>
    public void SetViewSize(double width, double height, double scale = 1)
    {
        var (w, h) = PreviewSizing.RenderSize(width, height, scale);
        if (Math.Abs(w - _width) < 4 && Math.Abs(h - _height) < 4) return;
        _width = w; _height = h;
        Render();
    }

    public int RenderWidth => _width;
    public int RenderHeight => _height;

    public void Render()
    {
        if (_shown == null) return;
        Image = BitmapHelper.ToBitmap(ModelPreview.Render(_shown, _width, _height, _camera.Yaw, _camera.Pitch, _camera.Zoom, 0xFF22262C, _camera.PanX, _camera.PanY));
    }

    bool IModelPreviewTarget.CanInteract => IsActive && _shown != null;
    public void RotateModel(double dx, double dy) { _camera.Rotate(dx, dy); Render(); }
    public void PanModel(double dx, double dy) { _camera.Pan(dx, dy); Render(); }
    public void ZoomModel(double delta) { _camera.ZoomBy(delta); Render(); }
    public void ResetView() { _camera.Reset(); Render(); }
}
