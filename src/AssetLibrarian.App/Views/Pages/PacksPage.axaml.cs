using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using FluentAvalonia.UI.Controls;
using AssetLibrarian.App.ViewModels;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Projects;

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
        new("📤 Send whole pack to", null, Children: SendTargets(card)),
        null,
        new("✏ Edit pack details…", () => _ = EditDetails(card)),
        null,
        new("🗑 Delete pack…", () => card.DeleteCommand?.Execute(null)),
    };

    /// <summary>One entry per project (with its app), then "a new project".</summary>
    private List<MenuEntry?> SendTargets(PackCard card)
    {
        var list = new List<MenuEntry?>();
        foreach (var p in Vm.ProjectChoices)
        {
            var app = ProjectApps.Info(p.App);
            list.Add(new MenuEntry($"{app.Glyph} {p.Name} ({app.Name})", () => _ = AskSend(card, p)));
        }
        if (list.Count > 0) list.Add(null);
        list.Add(new MenuEntry("➕ A new project…", () =>
        {
            Vm.Ui?.Navigate("unity");
            Vm.Status = "Click ➕ Add project, pick the app and its folder, then come back here and right-click the pack again.";
        }));
        return list;
    }

    /// <summary>The check before a whole pack is sent: how many files and how big, what the app won't use, and the pack's
    /// licence warning in red. The user can still send it.</summary>
    private async Task AskSend(PackCard card, ProjectEntry target)
    {
        var app = ProjectApps.Info(target.App);
        var (files, bytes, notUsed, warning) = Vm.PackSendPreview(card, target);
        if (files == 0)
        {
            Vm.Status = $"Nothing in {card.Info.Name} is a kind of file {app.Name} uses, so there's nothing to send.";
            return;
        }
        var panel = new StackPanel { Spacing = 8, Width = 460 };
        static TextBlock Text(string t) => new() { Text = t, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        panel.Children.Add(Text($"{files:N0} file(s), {CatalogueExporter.Bytes(bytes)}, will be copied into {target.Name} ({app.Name})."));
        panel.Children.Add(Text($"They go to {app.WhereFilesGo}. Nothing already there is overwritten, and Remove from project on the Projects page takes them out again (to _ToDelete, with Put back)."));
        if (notUsed > 0) panel.Children.Add(Text($"{notUsed:N0} other file(s) in the pack are left out because {app.Name} doesn't use them."));
        if (warning != null)
        {
            var w = Text("⚠ " + warning);
            w.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            if (this.TryFindResource("SystemFillColorCriticalBrush", ActualThemeVariant, out var red) && red is Avalonia.Media.IBrush brush) w.Foreground = brush;
            panel.Children.Add(w);
            panel.Children.Add(Text("Check the pack's licence allows this use before you ship anything with it."));
        }
        var dialog = new ContentDialog
        {
            Title = $"Send {card.Info.Name} to {target.Name}?", Content = panel,
            PrimaryButtonText = "Send", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync(TopLevel.GetTopLevel(this)) != ContentDialogResult.Primary) return;
        await Vm.SendPack(card, target);
    }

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
