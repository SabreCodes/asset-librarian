using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using AssetLibrarian.App.ViewModels;

namespace AssetLibrarian.App.Views.Pages;

/// <summary>The pack browser grid. A card's picture is made only once the card scrolls into view.</summary>
public partial class PacksPage : UserControl
{
    public PacksPage()
    {
        InitializeComponent();
        Cards.ContainerPrepared += (_, e) =>
        {
            var c = e.Container;
            void Check(object? s, EffectiveViewportChangedEventArgs v)
            {
                if (v.EffectiveViewport.Width <= 0 || v.EffectiveViewport.Height <= 0) return;
                if (!v.EffectiveViewport.Intersects(new Rect(c.Bounds.Size))) return;
                c.EffectiveViewportChanged -= Check;
                if (c.DataContext is PackCard { Cover: { } cover } && DataContext is MainViewModel vm) _ = vm.RequestThumbnail(cover);
            }
            c.EffectiveViewportChanged += Check;
        };
    }
}
