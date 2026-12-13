using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
        // Ctrl+click and Shift+click pick packs instead of opening one. Caught before the card's button sees the press, so
        // it doesn't open the pack too. A plain click on empty space clears the picks.
        CardScroller.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var point = e.GetCurrentPoint(CardScroller);
            if (!point.Properties.IsLeftButtonPressed) return;
            var (item, _) = RightClick.ItemAt(e.Source as Avalonia.Visual, Cards);
            var mods = e.KeyModifiers;
            if (item is PackCard card && (mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Shift)))
            {
                if (mods.HasFlag(KeyModifiers.Shift)) Vm.PickRange(card); else Vm.TogglePick(card);
                e.Handled = true;
            }
            else if (item == null && mods == KeyModifiers.None && Vm.HasPickedPacks) Vm.ClearPackPicks();
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && Vm.HasPickedPacks) { Vm.ClearPackPicks(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        var sendMenu = (MenuFlyout)SendPickedButton.Flyout!;
        sendMenu.Opening += (_, _) =>
        {
            var menu = sendMenu;
            menu.Items.Clear();
            foreach (var x in RightClick.Items(SendTargets(Vm.PickedPackCards))) menu.Items.Add(x);
        };
    }

    private MainViewModel Vm => (MainViewModel)DataContext!;

    /// <summary>The right-click menu of a pack card. On one of several picked cards it acts on all the picked packs
    /// (Edit details stays one pack at a time).</summary>
    public IList<MenuEntry?> MenuFor(PackCard card)
    {
        var picked = Vm.PickedPackCards;
        if (card.IsSelected && picked.Count > 1)
            return new List<MenuEntry?>
            {
                new($"📂 Open {picked.Count} packs together", () => Vm.OpenPacks(picked)),
                new($"🗂 Show in folder ({picked.Count} windows)", () => { foreach (var c in picked) Vm.RevealPack(c); }),
                null,
                new($"📤 Send {picked.Count} whole packs to", null, Children: SendTargets(picked)),
                null,
                new("✏ Edit details: right-click one pack on its own", null, Enabled: false),
                null,
                new($"🗑 Delete {picked.Count} packs…", () => Vm.AskDeletePacks(picked)),
            };
        return OneMenu(card);
    }

    private IList<MenuEntry?> OneMenu(PackCard card) => new List<MenuEntry?>
    {
        new("📂 Open in Library", () => card.OpenCommand?.Execute(null)),
        new("🗂 Show in folder", () => Vm.RevealPack(card)),
        null,
        new("📤 Send whole pack to", null, Children: SendTargets(new[] { card })),
        null,
        new("✏ Edit pack details…", () => _ = EditDetails(card)),
        null,
        new("🗑 Delete pack…", () => card.DeleteCommand?.Execute(null)),
    };

    /// <summary>One entry per project (with its app), then "a new project".</summary>
    private List<MenuEntry?> SendTargets(IReadOnlyList<PackCard> cards)
    {
        var list = new List<MenuEntry?>();
        foreach (var p in Vm.ProjectChoices)
        {
            var app = ProjectApps.Info(p.App);
            list.Add(new MenuEntry($"{app.Glyph} {p.Name} ({app.Name})", () => _ = AskSend(cards, p)));
        }
        if (list.Count > 0) list.Add(null);
        list.Add(new MenuEntry("➕ A new project…", () =>
        {
            Vm.Ui?.Navigate("unity");
            Vm.Status = "Click ➕ Add project, pick the app and its folder, then come back here and right-click the pack again.";
        }));
        return list;
    }

    /// <summary>The check before whole packs are sent: how many files and how big, what the app won't use, and every pack
    /// with a licence warning, in red. The user can still send them.</summary>
    private async Task AskSend(IReadOnlyList<PackCard> cards, ProjectEntry target)
    {
        var app = ProjectApps.Info(target.App);
        var previews = cards.Select(c => (Card: c, P: Vm.PackSendPreview(c, target))).ToList();
        int files = previews.Sum(x => x.P.Files), notUsed = previews.Sum(x => x.P.NotUsed);
        long bytes = previews.Sum(x => x.P.Bytes);
        var what = cards.Count == 1 ? cards[0].Info.Name : $"{cards.Count} packs";
        if (files == 0)
        {
            Vm.Status = $"Nothing in {what} is a kind of file {app.Name} uses, so there's nothing to send.";
            return;
        }
        var panel = new StackPanel { Spacing = 8, Width = 480 };
        static TextBlock Text(string t) => new() { Text = t, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        panel.Children.Add(Text($"{files:N0} file(s), {CatalogueExporter.Bytes(bytes)}, will be copied into {target.Name} ({app.Name})."));
        var empty = previews.Where(x => x.P.Files == 0).Select(x => x.Card.Info.Name).ToList();
        if (cards.Count > 1 && empty.Count > 0) panel.Children.Add(Text($"Nothing to send from {string.Join(", ", empty)} ({app.Name} doesn't use those files)."));
        panel.Children.Add(Text($"They go to {app.WhereFilesGo}. Nothing already there is overwritten, and Remove from project on the Projects page takes them out again (to _ToDelete, with Put back)."));
        if (notUsed > 0) panel.Children.Add(Text($"{notUsed:N0} other file(s) are left out because {app.Name} doesn't use them."));
        var warned = previews.Where(x => x.P.Warning != null && x.P.Files > 0).ToList();
        if (warned.Count > 0)
        {
            Avalonia.Media.IBrush? red = this.TryFindResource("SystemFillColorCriticalBrush", ActualThemeVariant, out var r) ? r as Avalonia.Media.IBrush : null;
            TextBlock Red(string t) { var w = Text(t); w.FontWeight = Avalonia.Media.FontWeight.SemiBold; if (red != null) w.Foreground = red; return w; }
            if (cards.Count == 1) panel.Children.Add(Red("⚠ " + warned[0].P.Warning));
            else
            {
                panel.Children.Add(Red(warned.Count == 1 ? "⚠ 1 of these packs has a licence warning:" : $"⚠ {warned.Count} of these packs have a licence warning:"));
                var list = new StackPanel { Spacing = 4, Margin = new Thickness(12, 0, 0, 0) };
                foreach (var (card, p) in warned) list.Children.Add(Red($"{card.Info.Name}: {p.Warning}"));
                panel.Children.Add(cards.Count > 6 ? new ScrollViewer { Content = list, MaxHeight = 220 } : list);
            }
            panel.Children.Add(Text("Check each licence allows this use before you ship anything with it."));
        }
        var dialog = new ContentDialog
        {
            Title = $"Send {what} to {target.Name}?", Content = panel,
            PrimaryButtonText = "Send", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync(TopLevel.GetTopLevel(this)) != ContentDialogResult.Primary) return;
        await Vm.SendPacks(cards, target);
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
