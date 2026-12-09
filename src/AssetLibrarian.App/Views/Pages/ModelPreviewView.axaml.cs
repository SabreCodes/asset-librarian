using Avalonia;
using Avalonia.Controls;

namespace AssetLibrarian.App.Views.Pages;

/// <summary>The shared 3D preview: image you can turn, Show textures, Texture and Part pickers.</summary>
public partial class ModelPreviewView : UserControl
{
    /// <summary>How tall the model picture may get (smaller where it shares room with a list).</summary>
    public static readonly StyledProperty<double> ImageHeightProperty =
        AvaloniaProperty.Register<ModelPreviewView, double>(nameof(ImageHeight), 420);

    public double ImageHeight
    {
        get => GetValue(ImageHeightProperty);
        set => SetValue(ImageHeightProperty, value);
    }

    public ModelPreviewView() => InitializeComponent();
}
