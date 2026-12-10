using Avalonia.Controls;
using AssetLibrarian.App.ViewModels;

namespace AssetLibrarian.App.Views.Pages;

/// <summary>The shared 3D preview: image you can turn, Textures tick box, Texture and Part pickers.</summary>
public partial class ModelPreviewView : UserControl
{
    public ModelPreviewView()
    {
        InitializeComponent();
        // Render at the size the picture has on screen, so it fills the panel instead of a fixed square.
        Surface.SizeChanged += (_, _) => SendSize();
        DataContextChanged += (_, _) => SendSize();
    }

    private void SendSize()
    {
        if (DataContext is not ModelViewer v || Surface.Bounds.Width < 1 || Surface.Bounds.Height < 1) return;
        v.SetViewSize(Surface.Bounds.Width, Surface.Bounds.Height, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }
}
