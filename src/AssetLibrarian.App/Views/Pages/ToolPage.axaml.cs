using Avalonia;
using Avalonia.Controls;
using AssetLibrarian.App.ViewModels;

namespace AssetLibrarian.App.Views.Pages;

/// <summary>
/// A sidebar section. Shows its title, explanation and buttons; <see cref="ShowResult"/> swaps in a result page
/// (tidy-up preview, duplicates, delete review) until that page closes itself.
/// </summary>
public partial class ToolPage : UserControl
{
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<ToolPage, string>(nameof(Title), "");
    public static readonly StyledProperty<string> GlyphProperty = AvaloniaProperty.Register<ToolPage, string>(nameof(Glyph), "");
    public static readonly StyledProperty<string> DescriptionProperty = AvaloniaProperty.Register<ToolPage, string>(nameof(Description), "");
    public static readonly StyledProperty<object?> ActionsProperty = AvaloniaProperty.Register<ToolPage, object?>(nameof(Actions));

    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public string Description { get => GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public object? Actions { get => GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }

    private TaskCompletionSource? _open;
    private DialogBase? _vm;

    public ToolPage() => InitializeComponent();

    public bool HasResult => _open != null;

    public Task ShowResult(Control view, DialogBase vm)
    {
        CloseResult(); // only one result at a time per section
        _open = new TaskCompletionSource();
        _vm = vm;
        view.DataContext = vm;
        vm.CloseRequested += CloseResult;
        ResultHost.Content = view;
        ResultHost.IsVisible = true;
        Landing.IsVisible = false;
        return _open.Task;
    }

    public void CloseResult()
    {
        if (_vm != null) _vm.CloseRequested -= CloseResult;
        _vm = null;
        ResultHost.Content = null;
        ResultHost.IsVisible = false;
        Landing.IsVisible = true;
        var t = _open;
        _open = null;
        t?.TrySetResult();
    }
}
