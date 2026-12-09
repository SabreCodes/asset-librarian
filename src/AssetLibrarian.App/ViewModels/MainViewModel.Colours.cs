using System.Collections.ObjectModel;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.App.Services;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Preview;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.App.ViewModels;

/// <summary>A colour of a texture-sheet model, ticked when it should go to the project.</summary>
public partial class ColourPick : ObservableObject
{
    public string Name { get; init; } = "";
    [ObservableProperty] private bool _ticked = true;
}

/// <summary>Colours on one texture sheet and other shapes (Closed/Open) of one library asset.</summary>
public partial class MainViewModel
{
    public ObservableCollection<string> ModelColourChoices { get; } = new();
    public ObservableCollection<string> ModelShapeChoices { get; } = new();
    public ObservableCollection<ColourPick> ColourPicks { get; } = new();
    [ObservableProperty] private string? _modelColour;
    [ObservableProperty] private string? _modelShape;
    [ObservableProperty] private bool _hasColourChoices;
    [ObservableProperty] private bool _hasShapeChoices;
    private AssetGroup? _shapeGroup;
    private string? _colourGroupId;
    private PreviewModel? _mainModel;

    private void ClearColoursAndShapes()
    {
        ModelColourChoices.Clear(); ModelShapeChoices.Clear();
        HasColourChoices = false; HasShapeChoices = false;
        _modelColour = null; _modelShape = null; OnPropertyChanged(nameof(ModelColour)); OnPropertyChanged(nameof(ModelShape));
        _shapeGroup = null; _mainModel = null;
    }

    /// <summary>After a model loads: the colour picker (and project colour ticks) and the shape picker.</summary>
    private void SetupColoursAndShapes(AssetGroup? g)
    {
        _shapeGroup = g; _mainModel = _model;
        if (g?.Colours is { Count: > 1 } colours)
        {
            foreach (var c in colours) ModelColourChoices.Add(c.Name);
            HasColourChoices = true;
            _modelColour = colours[0].Name; OnPropertyChanged(nameof(ModelColour));
            if (_colourGroupId != g.Id)
            {
                _colourGroupId = g.Id;
                ColourPicks.Clear();
                foreach (var c in colours) ColourPicks.Add(new ColourPick { Name = c.Name });
            }
            ApplyColour();
        }
        else { _colourGroupId = null; ColourPicks.Clear(); }
        if (g?.Shapes is { Count: > 0 } shapes)
        {
            ModelShapeChoices.Add(MainShape);
            foreach (var s in shapes) ModelShapeChoices.Add(s.Name);
            HasShapeChoices = true;
            _modelShape = MainShape; OnPropertyChanged(nameof(ModelShape));
        }
    }

    private const string MainShape = "Main";

    private Vector2 ColourOffset()
    {
        var c = _shapeGroup?.Colours?.FirstOrDefault(x => x.Name == ModelColour);
        return c == null ? default : new Vector2((float)c.U, (float)c.V);
    }

    private void ApplyColour()
    {
        if (_model == null) return;
        var off = ColourOffset();
        foreach (var m in _model.Meshes) m.UvOffset = off;
        RenderModel();
    }

    partial void OnModelColourChanged(string? value) => ApplyColour();

    partial void OnModelShapeChanged(string? value)
    {
        if (value == null || _shapeGroup is not { } g || Current?.View is not { } view || view.Catalogue == null) return;
        var textures = _model?.Meshes.Select(m => m.Texture).FirstOrDefault(t => t != null);
        if (value == MainShape) { if (_mainModel != null) { _model = _mainModel; ApplyColour(); } return; }
        var shape = g.Shapes?.FirstOrDefault(s => s.Name == value);
        var rec = shape == null ? null : view.Catalogue.Assets.FirstOrDefault(a => a.Id.Equals(shape.AssetId, StringComparison.OrdinalIgnoreCase));
        if (rec == null) { Status = $"Can't find the {value} shape in the library any more."; return; }
        var main = _mainModel;
        _ = Task.Run(() => { var f = ContainerAccess.LocalFile(rec, view.Paths); return f == null ? null : ModelPreview.Load(f); }).ContinueWith(t =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_mainModel != main || t.IsFaulted || t.Result == null) return;
                foreach (var m in t.Result.Meshes) m.Texture = ShowTextures ? textures : null; // shapes share the main model's textures
                _model = t.Result;
                _modelTextures = t.Result.Meshes.Select(_ => textures).ToList();
                ApplyColour();
            }));
    }

    /// <summary>Colours ticked for the project, or null for all (also when the model has no colours).</summary>
    internal List<string>? PickedColours(AssetRecord a) =>
        _colourGroupId != null && Current?.Record.Id == a.Id && ColourPicks.Any(p => !p.Ticked) ? ColourPicks.Where(p => p.Ticked).Select(p => p.Name).ToList() : null;

    [RelayCommand] private void TickAllColours() { var on = ColourPicks.Any(p => !p.Ticked); foreach (var p in ColourPicks) p.Ticked = on; }

    /// <summary>
    /// "Link other variations": opens the picker for the asset in the preview, with suggestions and a search of every model.
    /// Other models already selected in the list come in ticked, and you choose which one is the base.
    /// </summary>
    [RelayCommand]
    private async Task LinkVariations()
    {
        if (Ui == null || Current is not { View: { Catalogue: not null, Groups: not null } view } main || !GroupIndex.IsBase(main.Record)) return;
        var selected = Selection.Where(s => s.View == view && s != main).Select(s => s.Record).ToList();
        await Ui.ShowLinkVariants(new LinkVariantsViewModel(this, view, main.Record, selected));
    }

    internal void AfterVariantsLinked(AssetRecord main, AssetGroup g)
    {
        ApplyFilter();
        Status = $"{g.Name} now has {g.Shapes!.Count} other variation(s): {string.Join(", ", g.Shapes.Select(s => s.Name))}. Pick them under Shape in the preview.";
    }

    /// <summary>Takes the shape shown in the preview back out of the asset (it gets its own entry again).</summary>
    [RelayCommand]
    private void SeparateShape()
    {
        if (_shapeGroup is not { } g || ModelShape is not { } name || name == MainShape || Current?.View is not { Catalogue: not null } view) return;
        var s = g.Shapes?.FirstOrDefault(x => x.Name == name);
        if (s == null) return;
        GroupEdit.RemoveShape(view.Catalogue, g, s.AssetId);
        CatalogueStore.Save(view.Paths, view.Catalogue);
        view.Rebuild();
        ApplyFilter();
        Status = $"{name} is its own asset again.";
    }
}
