using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using FluentAvalonia.UI.Controls;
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
        RightClick.Attach<PackCard>(Cards, MenuFor);
    }

    private MainViewModel Vm => (MainViewModel)DataContext!;

    /// <summary>The right-click menu of a pack card.</summary>
    public IList<MenuEntry?> MenuFor(PackCard card) => new List<MenuEntry?>
    {
        new("📂 Open in Library", () => card.OpenCommand?.Execute(null)),
        new("🗂 Show in folder", () => Vm.RevealPack(card)),
        null,
        new("✏ Edit pack details…", () => _ = EditDetails(card)),
        null,
        new("🗑 Delete pack…", () => card.DeleteCommand?.Execute(null)),
    };

    /// <summary>Name, vendor, licence, area and notes of a pack, in a pop-up.</summary>
    private async Task EditDetails(PackCard card)
    {
        var p = card.Info;
        TextBox Box(string text, string hint) => new() { Text = text, Watermark = hint };
        var name = Box(p.Name, "Name");
        var vendor = Box(p.Vendor, "Vendor (Synty, Kenney, Sonniss...)");
        var licence = Box(p.Licence, "Licence");
        var notes = Box(p.Notes ?? "", "Notes");
        var domain = new ComboBox { ItemsSource = Vm.Domains, SelectedItem = p.Domain, HorizontalAlignment = HorizontalAlignment.Stretch };
        static TextBlock Label(string t) => new() { Text = t, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        var panel = new StackPanel { Spacing = 4, Width = 420 };
        panel.Children.AddRange(new Control[]
        {
            Label("Name"), name, Label("Vendor"), vendor, Label("Licence"), licence, Label("Area"), domain, Label("Notes"), notes,
            new TextBlock { Text = "Used when tidying, exporting and in the catalogue. No files are moved or renamed now.", FontSize = 11, Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) },
        });
        var dialog = new ContentDialog
        {
            Title = "Edit pack details", Content = panel,
            PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        Vm.SavePackDetails(card, name.Text ?? "", vendor.Text ?? "", licence.Text ?? "", domain.SelectedItem as string ?? p.Domain, notes.Text ?? "");
    }
}
