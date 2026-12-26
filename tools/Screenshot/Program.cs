// Dev tool: renders the app headlessly and saves screenshots, so the UI can be checked without Windows.
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AssetLibrarian.App.ViewModels;
using AssetLibrarian.App.Views;

AppBuilder.Configure<AssetLibrarian.App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

if (args[0] == "bench") return Bench.Run(args[1..]);

// "import <library> <archive> <outDir> [entry name]": the import review of one archive, then the entry clicked
// (a nested archive opens its contents), then the first model inside it.
if (args[0] == "import")
{
    var ivm = new MainViewModel();
    var iw = new MainWindow { DataContext = ivm, Width = 1500, Height = 900 };
    iw.Show();
    ivm.OpenLibrary(args[1]);
    Pump(300);
    var review = new ImportReviewViewModel(ivm, new List<string> { args[2] });
    _ = iw.ShowImportReview(review);
    Pump(1500);
    Save(iw, Path.Combine(args[3], "import.png"));
    var pick = review.Entries.FirstOrDefault(e => args.Length > 4 && e.Entry.Name == args[4]) ?? review.Entries.FirstOrDefault();
    if (pick != null)
    {
        review.Selected = pick;
        Pump(2500);
        Save(iw, Path.Combine(args[3], "import-entry.png"));
        var inner = review.PackageContents?.Sections.FirstOrDefault(s => s.Name == "Models");
        if (inner != null && inner.Items.Count > 0)
        {
            inner.Selected = inner.Items[0];
            Pump(3000);
            Save(iw, Path.Combine(args[3], "import-inner-model.png"));
        }
    }
    return 0;
}

// "previews <library> <outDir> <archive> [more archives]": the import review of several packs: the pack icon shown on
// opening, the first model with its Part and Texture pickers, one part alone, Plain, then the next pack (preview closed).
if (args[0] == "previews")
{
    var pvm = new MainViewModel();
    var pw = new MainWindow { DataContext = pvm, Width = 1500, Height = 900 };
    pw.Show();
    pvm.OpenLibrary(args[1]);
    Pump(300);
    var dir = args[2];
    var review = new ImportReviewViewModel(pvm, args.Skip(3).ToList());
    _ = pw.ShowImportReview(review);
    Pump(2500);
    Save(pw, Path.Combine(dir, "1-pack-opens-with-icon.png"));
    var model = review.Entries.FirstOrDefault(e => e.Entry.Kind == AssetLibrarian.Core.Model.AssetKind.Model);
    if (model != null)
    {
        review.Selected = model;
        Pump(2500);
        Save(pw, Path.Combine(dir, "2-model-whole.png"));
        if (review.Viewer.PartChoices.Count > 2) { review.Viewer.Part = review.Viewer.PartChoices[2]; Pump(800); Save(pw, Path.Combine(dir, "3-one-part.png")); }
        if (review.Viewer.TextureChoices.Count > 2) { review.Viewer.Texture = review.Viewer.TextureChoices[2]; Pump(1500); Save(pw, Path.Combine(dir, "4-other-texture.png")); }
        review.Viewer.ShowTextures = false; Pump(800); Save(pw, Path.Combine(dir, "5-plain.png"));
        Console.WriteLine("parts: " + string.Join(", ", review.Viewer.PartChoices) + " | textures: " + string.Join(", ", review.Viewer.TextureChoices));
    }
    review.SkipPackCommand.Execute(null);
    Pump(2500);
    Console.WriteLine($"after next pack: selected={review.Selected?.Entry.Name ?? "none"} model={review.IsModelPreview} viewer={review.Viewer.IsActive} image={review.PreviewImage != null}");
    Save(pw, Path.Combine(dir, "6-next-pack.png"));
    return 0;
}

// "smarttags <library> <outDir>": Tools > Smart tagging, its preview, then the Library's smart tag pop-up after applying,
// and the AI service section in Settings.
// "token <outDir>": Settings with a token that runs out in 3 days (red line), then the "expired" pop-up.
if (args[0] == "token")
{
    var kvm = new MainViewModel();
    var kw = new MainWindow { DataContext = kvm, Width = 1500, Height = 1000 };
    kw.Show();
    kvm.Settings.SetToken("not-a-real-token");
    kvm.Settings.RecordTokenStatus(AssetLibrarian.Core.Sync.TokenHealth.Expires, DateTimeOffset.Now.AddDays(3).AddHours(2));
    _ = kw.ShowSettings(new SettingsViewModel(kvm));
    Pump(1000);
    void ScrollTo(string start)
    {
        var head = kw.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().FirstOrDefault(t => t.Text?.StartsWith(start) == true);
        var sv = head?.GetVisualAncestors().OfType<Avalonia.Controls.ScrollViewer>().FirstOrDefault();
        if (head != null && sv?.Content is Avalonia.Visual c && head.TranslatePoint(new Avalonia.Point(0, 0), c) is { } p0)
            sv.Offset = new Avalonia.Vector(0, p0.Y - 20);
    }
    ScrollTo("AI catalogue");
    Pump(800);
    Save(kw, Path.Combine(args[1], "1-settings-expires-soon.png"));
    kvm.Settings.RecordTokenStatus(AssetLibrarian.Core.Sync.TokenHealth.Expires, DateTimeOffset.Now.AddDays(45));
    _ = kw.ShowSettings(new SettingsViewModel(kvm));
    Pump(1000);
    ScrollTo("AI catalogue");
    Pump(800);
    Save(kw, Path.Combine(args[1], "2-settings-fine.png"));
    kvm.Settings.RecordTokenStatus(AssetLibrarian.Core.Sync.TokenHealth.Rejected, null);
    _ = kw.ShowSettings(new SettingsViewModel(kvm));
    Pump(1000);
    ScrollTo("AI catalogue");
    _ = kvm.WarnAboutTokenAsync();
    Pump(4000);
    Save(kw, Path.Combine(args[1], "3-expired-popup.png"));
    return 0;
}

// "weblicence <library> <outDir> <archive>": Tools > Licences from a web page: a refused page, pasted text with its
// suggestions, the saved list, then an import review with that licence chosen (red because "Not for commercial use" is ticked).
if (args[0] == "weblicence")
{
    var wvm = new MainViewModel();
    var ww = new MainWindow { DataContext = wvm, Width = 1500, Height = 1100 };
    ww.Show();
    wvm.OpenLibrary(args[1]);
    Pump(800);
    ww.Navigate("tools");
    Pump(800);
    void ScrollToCard()
    {
        var head = ww.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().FirstOrDefault(t => t.Text?.StartsWith("🔗 Licences from") == true);
        var sv = head?.GetVisualAncestors().OfType<Avalonia.Controls.ScrollViewer>().FirstOrDefault();
        if (head != null && sv?.Content is Avalonia.Visual c && head.TranslatePoint(new Avalonia.Point(0, 0), c) is { } p0)
            sv.Offset = new Avalonia.Vector(0, p0.Y - 20);
    }
    wvm.NewLicenceUrl = "https://example.com/asset-licence";
    // What a site that blocks apps looks like (no network here, so the message is shown as the app would show it).
    typeof(MainViewModel).GetMethod("ShowLicenceRead", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .Invoke(wvm, new object[] { new AssetLibrarian.Core.Organising.LicenceFetch(null, "The site refused to let the app read the page (error 403 Forbidden). Some sites only allow web browsers." + AssetLibrarian.Core.Organising.SavedLicences.PasteTip) });
    Pump(800); ScrollToCard(); Pump(800);
    Save(ww, Path.Combine(args[2], "1-refused.png"));
    wvm.NewLicencePaste = "Example Asset Licence\n\nYou may use these assets in personal and commercial games.\nYou may not resell or redistribute the assets on their own.\nThe assets are not for use in non-commercial datasets or AI training.\nCredit is appreciated but not required.\n\nHome | Store | Contact";
    wvm.UsePastedLicenceCommand.Execute(null);
    wvm.NewLicenceName = "Example licence";
    wvm.NewLicenceNotCommercial = true;
    Pump(800); ScrollToCard(); Pump(800);
    Save(ww, Path.Combine(args[2], "2-pasted.png"));
    wvm.SaveNewLicenceCommand.Execute(null);
    Pump(800); ScrollToCard(); Pump(800);
    Save(ww, Path.Combine(args[2], "3-saved-list.png"));
    var review = new ImportReviewViewModel(wvm, new List<string> { args[3] });
    _ = ww.ShowImportReview(review);
    Pump(1500);
    review.BuildLabel = "Example licence";
    Pump(1000);
    Save(ww, Path.Combine(args[2], "4-import-choice.png"));
    return 0;
}

// "licences <library> <outDir>": Tools > Duplicate licences: the check, then after keeping one copy of each.
if (args[0] == "licences")
{
    var lvm = new MainViewModel();
    var lw = new MainWindow { DataContext = lvm, Width = 1500, Height = 1000 };
    lw.Show();
    lvm.OpenLibrary(args[1]);
    Pump(800);
    lw.Navigate("tools");
    Pump(800);
    _ = lvm.PreviewLicenceFixCommand.ExecuteAsync(null);
    Pump(2000);
    // The card is near the end of the Tools page: scroll there.
    foreach (var sv in lw.GetVisualDescendants().OfType<Avalonia.Controls.ScrollViewer>().Where(v => v.IsEffectivelyVisible).ToList()) sv.ScrollToEnd();
    Pump(800);
    Save(lw, Path.Combine(args[2], "1-check.png"));
    _ = lvm.ApplyLicenceFixCommand.ExecuteAsync(null);
    Pump(2000);
    Save(lw, Path.Combine(args[2], "2-done.png"));
    return 0;
}

if (args[0] == "smarttags")
{
    var tvm = new MainViewModel();
    var tw = new MainWindow { DataContext = tvm, Width = 1500, Height = 1000 };
    tw.Show();
    tvm.OpenLibrary(args[1]);
    Pump(800);
    tw.Navigate("tools");
    Pump(800);
    Save(tw, Path.Combine(args[2], "1-tools-card.png"));
    _ = tvm.PreviewSmartTagsCommand.ExecuteAsync(null);
    Pump(2500);
    Save(tw, Path.Combine(args[2], "2-preview.png"));
    var host = tw.GetVisualDescendants().OfType<AssetLibrarian.App.Views.Pages.SmartTagsView>().FirstOrDefault();
    if (host?.DataContext is SmartTagsViewModel stv)
    {
        // By file: open the first file, untick one tag, add one of your own.
        var first = stv.FileRows.OfType<SmartFileRow>().First();
        stv.ToggleFile(first);
        first.Picks[0].Include = false;
        var add = stv.FileRows.OfType<SmartAddRow>().First();
        add.Text = "Mine/Hand added";
        add.AddCommand.Execute(null);
        Pump(600);
        Save(tw, Path.Combine(args[2], "2b-by-file-open.png"));
        var (sm, own) = stv.Chosen();
        Console.WriteLine($"by file: {stv.FileRows.Count} rows, {first.Name}: {first.TagsText}; chosen {sm.Count} smart + {own.Count} own");
        stv.View = "By tag";
        Pump(600);
        var part = stv.Rows.OfType<SmartTagRow>().FirstOrDefault(r => r.Include == null);
        foreach (var cb in tw.GetVisualDescendants().OfType<Avalonia.Controls.ComboBox>().Where(c => c.IsEffectivelyVisible)) Console.WriteLine($"  combo sel={cb.SelectedItem} idx={cb.SelectedIndex} n={cb.ItemCount}");
        Console.WriteLine("added tag in By tag: " + string.Join(", ", stv.Rows.OfType<SmartTagRow>().Where(r => r.Tag.StartsWith("Mine")).Select(r => $"{r.Tag} {r.Files} {r.Why}")));
        Console.WriteLine($"by tag: {stv.Rows.Count} tags, A to Z first: {stv.Rows.OfType<SmartTagRow>().FirstOrDefault()?.Tag}; part-ticked: {part?.Tag}");
        Save(tw, Path.Combine(args[2], "2c-by-tag.png"));
        // Open a tag: its files, each with its own tick. Untick one file there; By file shows the same.
        var opened = stv.Rows.OfType<SmartTagRow>().First(r => r.Picks.Count > 1);
        stv.ToggleTag(opened);
        var firstFile = stv.Rows.OfType<SmartPick>().First();
        firstFile.Include = false;
        Pump(600);
        Console.WriteLine($"opened tag {opened.Tag}: {stv.Rows.OfType<SmartPick>().Count()} file rows ({string.Join(", ", stv.Rows.OfType<SmartPick>().Take(4).Select(p => p.File.Name))}); " +
                          $"tag tick now {(opened.Include == null ? "part" : opened.Include.ToString())}; {firstFile.File.Name} in By file: {firstFile.File.TagsText}");
        Save(tw, Path.Combine(args[2], "2d-by-tag-open.png"));
        stv.ToggleTag(opened);
        Console.WriteLine($"closed again: {stv.Rows.OfType<SmartPick>().Count()} file rows");
        stv.ToggleTag(opened);
        firstFile.Include = true;
        stv.View = "By file";
        Pump(300);
    }
    (host?.DataContext as SmartTagsViewModel)?.ApplyCommand.Execute(null);
    Pump(800);
    tw.Navigate("library");
    Pump(800);
    var tagged = tvm.Assets.FirstOrDefault(a => a.Record.SmartTags is { Count: > 1 });
    tvm.Current = tagged;
    Pump(1500);
    var btn = tw.GetVisualDescendants().OfType<Avalonia.Controls.Button>().FirstOrDefault(b => b.Content is string c && c.StartsWith("✨"));
    btn?.Flyout?.ShowAt(btn);
    Pump(800);
    Save(tw, Path.Combine(args[2], "3-library-popup.png"));
    Console.WriteLine($"selected {tagged?.Name}: smart = {string.Join(", ", tagged?.Record.SmartTags ?? new())}; button found {btn != null}");
    btn?.Flyout?.Hide();
    _ = tw.ShowSettings(new SettingsViewModel(tvm) { AiProviderChoice = "OpenAI-compatible" });
    Pump(1000);
    var aiHead = tw.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().FirstOrDefault(t => t.Text?.StartsWith("Smart tagging AI") == true);
    var scroller = aiHead?.GetVisualAncestors().OfType<Avalonia.Controls.ScrollViewer>().FirstOrDefault();
    if (aiHead != null && scroller?.Content is Avalonia.Visual content && aiHead.TranslatePoint(new Avalonia.Point(0, 0), content) is { } at)
        scroller.Offset = new Avalonia.Vector(0, at.Y - 20);
    Pump(800);
    Save(tw, Path.Combine(args[2], "4-settings.png"));
    return 0;
}

// "batch <library> <outDir> <archive> [more archives]": "Use these settings for other packs": the first pack's author
// and licence copied to the rest, the licences confirmed, then a pack opened with its copied licence.
if (args[0] == "batch")
{
    var bvm = new MainViewModel();
    var bw = new MainWindow { DataContext = bvm, Width = 1500, Height = 900 };
    bw.Show();
    bvm.OpenLibrary(args[1]);
    bvm.ScanCommand.Execute(null); // import needs a scanned library, as in the app
    Pump(2000);
    var dir = args[2];
    var review = new ImportReviewViewModel(bvm, args.Skip(3).ToList());
    _ = bw.ShowImportReview(review);
    Pump(1500);
    review.Vendor = "Example Studio"; review.Origin = "itch.io"; review.TagsText += ", Style/Low poly";
    Pump(300);
    Save(bw, Path.Combine(dir, "batch-1-review.png"));
    review.OpenBatchCommand.Execute(null);
    Pump(2500);
    Save(bw, Path.Combine(dir, "batch-2-list.png"));
    review.PickAllCommand.Execute(null);
    review.ApplyToPickedCommand.Execute(null);
    Pump(800);
    Save(bw, Path.Combine(dir, "batch-3-copied.png"));
    review.ConfirmPickedLicencesCommand.Execute(null);
    Pump(800);
    Save(bw, Path.Combine(dir, "batch-4-confirmed.png"));
    review.OpenSlotCommand.Execute(review.Slots[1]);
    Pump(1500);
    Save(bw, Path.Combine(dir, "batch-5-open-copied.png"));
    Console.WriteLine(string.Join("\n", review.Slots.Select(s => $"{s.Title}: {s.StatusText} | {s.LicenceText} | {s.Warning}")));
    review.OpenBatchCommand.Execute(null);
    Pump(800);
    review.ImportAllCommand.Execute(null);
    Pump(4000);
    Save(bw, Path.Combine(dir, "batch-6-after-import-all.png"));
    Console.WriteLine(review.BatchMessage);
    Console.WriteLine(string.Join("\n", review.Slots.Select(s => $"{s.Title}: {s.StatusText}")));
    // A red licence ticked by hand: the pack becomes ready and "Import all" turns back on.
    var red = review.Slots.FirstOrDefault(s => s.ShowLicenceTick && !s.LicenceConfirmed);
    if (red != null) { red.LicenceConfirmed = true; Pump(300); Console.WriteLine($"after ticking {red.Title}: can import all = {review.CanImportAll} ({review.ImportAllText})"); }
    return 0;
}

// "menus <library> <outDir>": right-click a pack card, then a Library row, and list (and capture) each menu.
if (args[0] == "menus")
{
    var kvm = new MainViewModel();
    var kw = new MainWindow { DataContext = kvm, Width = 1500, Height = 900 };
    kw.Show();
    kvm.OpenLibrary(args[1]);
    Pump(500);
    void RightClickOn(Avalonia.Controls.Control c, string shot)
    {
        var at = c.TranslatePoint(new Point(30, 12), kw) ?? new Point();
        kw.MouseDown(at, Avalonia.Input.MouseButton.Right);
        kw.MouseUp(at, Avalonia.Input.MouseButton.Right);
        Pump(800);
        var menu = AssetLibrarian.App.Views.RightClick.LastMenu;
        Console.WriteLine($"{shot}: open={menu?.IsOpen}");
        foreach (var x in menu?.Items.ToList() ?? new List<object?>())
            Console.WriteLine("   " + (x is Avalonia.Controls.MenuItem mi ? $"{mi.Header}{(mi.IsEnabled ? "" : " (off)")}{(mi.ItemCount > 0 ? " ▸ " + string.Join(", ", mi.Items.OfType<Avalonia.Controls.MenuItem>().Select(k => k.Header)) : "")}" : "----"));
        Save(kw, Path.Combine(args[2], shot + ".png"));
        menu?.Hide();
        Pump(200);
    }
    kw.Navigate("packs");
    Pump(1500);
    var card = kw.GetVisualDescendants().OfType<Avalonia.Controls.Button>().First(b => b.Classes.Contains("packcard"));
    RightClickOn(card, "menu-pack");
    kw.Navigate("library");
    Pump(800);
    var row = kw.GetVisualDescendants().OfType<Avalonia.Controls.ListBox>().First(l => l.Name == "AssetList")
        .GetVisualDescendants().OfType<Avalonia.Controls.ListBoxItem>().First();
    Console.WriteLine("row: " + (row.DataContext as AssetItem)?.Record.Name + " bounds " + row.Bounds);
    RightClickOn(row, "menu-library");
    Console.WriteLine("selected after right-click: " + string.Join(", ", kvm.Selection.Select(a => a.Record.Name)));
    return 0;
}

// "blend <analysis.json> <outDir>": the .blend check screen from a saved Blender analysis (no Blender needed).
if (args[0] == "blend")
{
    var bvm = new MainViewModel();
    var bw = new MainWindow { DataContext = bvm, Width = 1500, Height = 900 };
    bw.Show();
    var an = AssetLibrarian.Core.Blender.BlendPack.Load(File.ReadAllText(args[1]));
    an.Folder = Path.GetDirectoryName(Path.GetFullPath(args[1]))!;
    var review = new BlendReviewViewModel("Example.blend", an);
    _ = bw.ShowBlendReview(review);
    Pump(1500);
    Console.WriteLine("cards: " + string.Join(", ", review.Groups.Select(g => g.Group.Name + (g.MergeInto != null ? " -> " + g.MergeInto : ""))));
    Console.WriteLine(review.MergeAllText + " visible=" + review.HasSuggestedMerges);
    Save(bw, Path.Combine(args[2], "blend-1-suggested.png"));
    review.MergeAllSuggestedCommand.Execute(null);
    Pump(800);
    Console.WriteLine("after merge all: " + string.Join(", ", review.Groups.Select(g => $"{g.Group.Name} ({g.Group.Parts.Count})")));
    Save(bw, Path.Combine(args[2], "blend-2-merged.png"));
    return 0;
}

// "nesting <library> <outDir>": packages closed, one opened, a search inside a package, Z to A, and the Packs sort.
if (args[0] == "nesting")
{
    var nvm = new MainViewModel();
    var nw = new MainWindow { DataContext = nvm, Width = 1500, Height = 900 };
    nw.Show();
    nvm.OpenLibrary(args[1]);
    Pump(600);
    void Dump(string label) => Console.WriteLine(label + ": " + string.Join(" | ", nvm.Assets.Select(a => new string(' ', a.Depth * 2) + (a.CanOpen ? a.Chevron + " " : "") + a.Name)) + "   [" + nvm.ResultCount + "]");
    Dump("closed");
    Save(nw, Path.Combine(args[2], "nest-1-closed.png"));
    var pkg = nvm.Assets.First(a => a.CanOpen);
    nvm.ToggleOpen(pkg);
    Pump(400);
    Dump("opened");
    Save(nw, Path.Combine(args[2], "nest-2-opened.png"));
    nvm.ToggleOpen(pkg);
    nvm.SearchText = "alpha";
    Pump(400);
    Dump("search alpha");
    Save(nw, Path.Combine(args[2], "nest-3-search.png"));
    nvm.SearchText = "";
    nvm.SortBy = "Name Z to A";
    Pump(400);
    Dump("Z to A");
    nvm.SortBy = "Name A to Z";
    nvm.ShowTiles = true;
    Pump(400);
    Dump("tiles");
    nvm.ShowTiles = false;
    nw.Navigate("packs");
    nvm.PackSort = "Size (largest first)";
    Pump(800);
    Console.WriteLine("packs by size: " + string.Join(", ", nvm.PackCards.Select(c => c.Name)));
    Save(nw, Path.Combine(args[2], "nest-4-packs-sort.png"));
    return 0;
}

// "packrows <library> <outDir>": files under pack headings, one pack collapsed, all collapsed, a search and a rebuild.
if (args[0] == "packrows")
{
    var nvm = new MainViewModel();
    var nw = new MainWindow { DataContext = nvm, Width = 1500, Height = 900 };
    nw.Show();
    nvm.OpenLibrary(args[1]);
    nvm.ExpandAllPacks();
    Pump(600);
    void Dump(string label) => Console.WriteLine(label + ":\n  " + string.Join("\n  ", nvm.Rows.Select(r => r is PackRow p ? $"{p.Chevron} [{p.Name}] {p.CountText}"
        : "    " + new string(' ', ((AssetItem)r).Depth * 2) + ((AssetItem)r).Name)) + $"\n  [{nvm.ResultCount}] files={nvm.Assets.Count} in step={nvm.Assets.SequenceEqual(nvm.Rows.OfType<AssetItem>())}");
    PackRow Pack(int i) => nvm.Rows.OfType<PackRow>().ElementAt(i);
    Dump("all open");
    Save(nw, Path.Combine(args[2], "1-packs-open.png"));
    // A real click on the heading, not just the command.
    var heading = nw.GetVisualDescendants().OfType<Avalonia.Controls.Button>().First(b => b.DataContext == Pack(0) && b.Classes.Contains("packrow"));
    var spot = heading.TranslatePoint(new Point(heading.Bounds.Width / 2, heading.Bounds.Height / 2), nw)!.Value;
    nw.MouseDown(spot, Avalonia.Input.MouseButton.Left);
    nw.MouseUp(spot, Avalonia.Input.MouseButton.Left);
    Pump(400);
    Dump("first pack clicked");
    Save(nw, Path.Combine(args[2], "2-one-collapsed.png"));
    if (nvm.Rows.OfType<AssetItem>().FirstOrDefault(a => a.IsPackage && a.CanOpen) is { } inner) { nvm.ToggleOpen(inner); Dump("a package in a pack toggled"); }
    nvm.CollapseAllPacks();
    Pump(400);
    Dump("all collapsed");
    Save(nw, Path.Combine(args[2], "3-all-collapsed.png"));
    Console.WriteLine("remembered: " + AssetLibrarian.Core.Model.AppSettings.Load().CollapsedPacks.Count);
    var file = Pack(0).Group.Files[0].Record;
    nvm.SearchText = Path.GetFileNameWithoutExtension(file.Name);
    Pump(1000);
    Dump("search " + nvm.SearchText);
    nvm.SearchText = "";
    Dump("search cleared (all collapsed again)");
    nw.SelectAssets(new HashSet<string> { file.Id }, false);
    Pump(400);
    Dump("a file in a collapsed pack selected: " + nvm.Current?.Name);
    nvm.ShowOnlyPack(Pack(0));
    Dump("only this pack");
    nvm.SelectedPack = nvm.Packs[0];
    nvm.ExpandAllPacks();
    return 0;
}

// "nesting2 <library> <outDir>": every package opens (sounds and images too), models open to their
// textures (also inside a package), one package sorted its own way from the right-click menu.
if (args[0] == "nesting2")
{
    var nvm = new MainViewModel();
    var nw = new MainWindow { DataContext = nvm, Width = 1500, Height = 900 };
    nw.Show();
    nvm.OpenLibrary(args[1]);
    Pump(600);
    void Dump(string label) => Console.WriteLine(label + ":\n  " + string.Join("\n  ", nvm.Assets.Select(a => new string(' ', a.Depth * 2) + (a.CanOpen ? a.Chevron + " " : "  ") + a.Name + (a.InsideText.Length > 0 ? "  (" + a.InsideText + ")" : ""))) + "\n  [" + nvm.ResultCount + "]");
    Dump("closed");
    foreach (var name in new[] { "Rain_Extras.zip", "Props_Extra.zip" }) nvm.ToggleOpen(nvm.Assets.First(a => a.Name == name));
    Pump(300);
    var barrel = nvm.Assets.First(a => a.Name == "barrel.obj" && a.Depth == 1);
    nvm.ToggleOpen(barrel);
    Pump(300);
    Dump("packages and barrel.obj opened");
    Save(nw, Path.Combine(args[2], "nest-5-all-packages.png"));
    // The right-click menu of a package, then its Sort what's inside > Size.
    var lpage = nw.GetVisualDescendants().OfType<AssetLibrarian.App.Views.Pages.LibraryPage>().First();
    var list = Avalonia.Controls.NameScopeExtensions.Find<Avalonia.Controls.ListBox>(lpage, "AssetList")!;
    var rain = nvm.Assets.First(a => a.Name == "Rain_Extras.zip");
    var menu = lpage.MenuFor(list, rain);
    Console.WriteLine("menu: " + string.Join(" | ", menu.Select(m => m == null ? "---" : m.Header + (m.Children != null ? " ▸ [" + string.Join(", ", m.Children.Select(c => c?.Header.Trim() ?? "---")) + "]" : ""))));
    nvm.SetSortInside(rain, AssetLibrarian.Core.Organising.FileSort.Largest);
    Pump(300);
    Dump("Rain_Extras sorted by size, list still A to Z");
    var menu2 = lpage.MenuFor(list, nvm.Assets.First(a => a.Name == "Rain_Extras.zip"));
    Console.WriteLine("sort menu now: " + string.Join(", ", menu2.First(m => m?.Header.Contains("Sort") == true)!.Children!.Select(c => c?.Header.Trim() ?? "---")));
    // A rebuild of the list (search cleared) keeps what was open.
    nvm.SearchText = "x"; nvm.SearchText = "";
    Pump(300);
    Dump("after the list was rebuilt");
    Save(nw, Path.Combine(args[2], "nest-6-sorted-inside.png"));
    var m3 = lpage.MenuFor(list, nvm.Assets.First(a => a.Name == "barrel.obj"));
    Console.WriteLine("model menu: " + string.Join(" | ", m3.Where(m => m != null).Select(m => m!.Header)));
    return 0;
}

// "askscan <library> <outDir> [other libraries]": an unscanned library and the import button: the "scan first" pop-up.
// With other libraries in the list it offers "Scan this library" and "Scan all libraries".
if (args[0] == "askscan")
{
    var svm = new MainViewModel();
    var sw = new MainWindow { DataContext = svm, Width = 1500, Height = 900 };
    sw.Show();
    foreach (var other in args.Skip(3)) svm.Settings.AddLibrary(other);
    svm.OpenLibrary(args[1]);
    sw.Navigate("import");
    Pump(500);
    _ = svm.ReadyForImport();
    Pump(4000);
    Save(sw, Path.Combine(args[2], "scan-first-popup.png"));
    // The pop-up's buttons (headless capture can miss them while the dialog animates in, so list them too).
    foreach (var l in Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(sw)?.Children ?? new Avalonia.Controls.Controls())
        foreach (var btn in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(l).OfType<Avalonia.Controls.Button>().Where(x => x.IsEffectivelyVisible))
            Console.WriteLine($"dialog button: {(btn.Content as Avalonia.Controls.TextBlock)?.Text ?? btn.Content}");
    return 0;
}

// "sourcepacks <library> <outDir> <pack name>": scans, opens the pack from the Packs page (the page it lands on, with
// its first file previewed), then the Source page for that pack.
if (args[0] == "sourcepacks")
{
    var prev = AssetLibrarian.Core.Model.CatalogueStore.Load(new AssetLibrarian.Core.Model.LibraryPaths(args[1]));
    var scanned = new AssetLibrarian.Core.Scanning.Scanner(args[1]).Scan(prev);
    AssetLibrarian.Core.Model.CatalogueStore.Save(new AssetLibrarian.Core.Model.LibraryPaths(args[1]), scanned);
    var qvm = new MainViewModel();
    if (File.Exists("/usr/bin/blender")) qvm.Settings.BlenderPath = "/usr/bin/blender"; // the Linux box this runs on
    var qw = new MainWindow { DataContext = qvm, Width = 1500, Height = 900 };
    qw.Show();
    qvm.OpenLibrary(args[1]);
    Pump(500);
    qw.Navigate("packs");
    Pump(2500);
    Save(qw, Path.Combine(args[2], "1-packs.png"));
    Console.WriteLine("packs: " + string.Join(" | ", qvm.PackCards.Select(c => $"{c.Name} ({c.LicenceText}, {c.Vendor})")));
    var card = qvm.PackCards.FirstOrDefault(c => c.Name == args[3]);
    if (card != null)
    {
        card.OpenCommand!.Execute(null);
        Pump(6000);
        Console.WriteLine($"opened {card.Name}: source page={qvm.SourceMode} items={qvm.Assets.Count} current={qvm.Current?.Record.Name ?? "none"}");
        Save(qw, Path.Combine(args[2], "2-opened-pack.png"));
        qw.Navigate("source");
        Pump(500);
        var blend = qvm.Assets.FirstOrDefault(a => a.Record.Extension == ".blend");
        Console.WriteLine("source page packs: " + string.Join(" | ", qvm.Packs.Select(p => p.Label)) + $" · items={qvm.Assets.Count}");
        if (blend != null) { qw.SelectAssets(new HashSet<string> { blend.Record.Id }, false); Pump(20000); }
        Console.WriteLine("details: " + qvm.Details.Replace("\n", " / "));
        Save(qw, Path.Combine(args[2], "3-source-blend.png"));
        qw.Navigate("library");
        Pump(500);
        Console.WriteLine("library page packs: " + string.Join(" | ", qvm.Packs.Select(p => p.Label)));
    }
    return 0;
}

// "blendimport <library> <blend> <outDir>": the import review for a .blend as the grouping screen leaves it
// (made up here, Blender isn't needed): the "Original .blend (source file)" choice.
if (args[0] == "blendimport")
{
    var bvm2 = new MainViewModel();
    var bw2 = new MainWindow { DataContext = bvm2, Width = 1500, Height = 900 };
    bw2.Show();
    bvm2.OpenLibrary(args[1]);
    Pump(300);
    var work = Path.Combine(Path.GetTempPath(), "shot-blend-" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(Path.Combine(work, "export"));
    File.WriteAllText(Path.Combine(work, "export", "Scroll.fbx"), "fbx");
    var a = new AssetLibrarian.Core.Blender.BlendAnalysis { File = Path.GetFileName(args[2]), Folder = work };
    var pr = AssetLibrarian.Core.Blender.BlendPack.BuildReview(args[2], a, new List<AssetLibrarian.Core.Blender.BlendGroup> { new() { Name = "Scroll", Parts = { "Plane" } } },
        new() { ["Scroll"] = "Scroll.fbx" }, Path.Combine(work, "export"), Path.Combine(work, "Scrolls.zip"));
    var review = new ImportReviewViewModel(bvm2, new List<(string, Func<AssetLibrarian.Core.Import.PackReview>)> { (Path.GetFileName(args[2]), () => pr) });
    _ = bw2.ShowImportReview(review);
    Pump(2000);
    Save(bw2, Path.Combine(args[3], "blend-import.png"));
    return 0;
}

// "setup <outDir> <main library> <new library>": the setup page with a library just added and "Import" picked:
// the "Import into" choice suggests the new library.
// "available <outDir> <workDir>": Projects page with a project linked to a library, a vendor and a pack (nothing copied).
if (args[0] == "available")
{
    var work = args[2];
    var root = Path.Combine(work, "Library");
    foreach (var (pack, file) in new[] { ("3D/Kenney/Cars", "Car.obj"), ("3D/Kenney/Trees", "Oak.obj"), ("3D/Someone/Castle", "Tower.obj") })
    {
        Directory.CreateDirectory(Path.Combine(root, pack, "Models"));
        File.WriteAllText(Path.Combine(root, pack, "Models", file), "v 0 0 0\n");
    }
    File.WriteAllText(Path.Combine(root, "3D/Someone/Castle", "licence.txt"), "Free for personal use only. No commercial use.");
    var game = Path.Combine(work, "My Game");
    Directory.CreateDirectory(Path.Combine(game, "Assets")); Directory.CreateDirectory(Path.Combine(game, "ProjectSettings"));
    var avm = new MainViewModel();
    var aw = new MainWindow { DataContext = avm, Width = 1500, Height = 1000 };
    aw.Show();
    avm.OpenLibrary(root);
    if (avm.Assets.Count == 0) { avm.ScanCommand.Execute(null); Pump(4000); }
    avm.Settings.Projects.RemoveAll(x => x.Name == "My Game");
    avm.Settings.Projects.Add(new AssetLibrarian.Core.Model.ProjectEntry { Name = "My Game", UnityPath = game });
    typeof(MainViewModel).GetMethod("RefreshProjectChoices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(avm, null);
    avm.SelectedProject = avm.ProjectChoices.First(x => x.Name == "My Game");
    aw.Navigate("unity");
    Pump(2500);
    foreach (var pick in new[] { "The whole library", "Everything by Kenney", "Pack: Castle" })
    {
        avm.SelectedAvailableWhat = avm.AvailableWhatChoices.FirstOrDefault(c => c.Label.StartsWith(pick)) ?? avm.SelectedAvailableWhat;
        if (pick != "The whole library") avm.AddAvailableCommand.Execute(null);
        Pump(1500);
    }
    var ex = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(aw).OfType<FluentAvalonia.UI.Controls.SettingsExpander>().FirstOrDefault(x => x.Name == "AvailableExpander");
    if (ex != null) ex.IsExpanded = true;
    Pump(1500);
    Save(aw, Path.Combine(args[1], "projects-available.png"));
    Console.WriteLine(avm.AvailableText);
    Console.WriteLine("Project folder files: " + string.Join(", ", Directory.EnumerateFileSystemEntries(game, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(game, f))));
    avm.Settings.Projects.RemoveAll(x => x.Name == "My Game"); avm.Settings.Save();
    return 0;
}

// "sendapps <outDir> <workDir>": Packs right-click "Send whole pack to", the check before sending (with a red licence
// warning), and the Projects page for a video editor folder and a Unity project after a whole pack was sent.
if (args[0] == "sendapps")
{
    var work = args[2];
    var root = Path.Combine(work, "Library");
    var cars = Path.Combine(root, "3D/Kenney/Cars");
    foreach (var d in new[] { "Models", "Textures", "Audio" }) Directory.CreateDirectory(Path.Combine(cars, d));
    File.WriteAllText(Path.Combine(cars, "Models", "Car.obj"), "v 0 0 0\n");
    File.WriteAllBytes(Path.Combine(cars, "Textures", "Paint.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47 });
    File.WriteAllText(Path.Combine(cars, "Audio", "Horn.wav"), "RIFF----WAVE");
    File.WriteAllText(Path.Combine(cars, "Audio", "Engine.wav"), "RIFF----WAVE");
    File.WriteAllText(Path.Combine(cars, "licence.txt"), "Free for personal use only. No commercial use.");
    var game = Path.Combine(work, "My Game");
    Directory.CreateDirectory(Path.Combine(game, "Assets")); Directory.CreateDirectory(Path.Combine(game, "ProjectSettings"));
    var film = Path.Combine(work, "Holiday Film media");
    Directory.CreateDirectory(film);
    var svm = new MainViewModel();
    var sw = new MainWindow { DataContext = svm, Width = 1500, Height = 950 };
    sw.Show();
    svm.OpenLibrary(root);
    if (svm.Assets.Count == 0) { svm.ScanCommand.Execute(null); Pump(4000); }
    svm.Settings.Projects.RemoveAll(x => x.Name is "My Game" or "Holiday Film");
    svm.Settings.Projects.Add(new AssetLibrarian.Core.Model.ProjectEntry { Name = "My Game", UnityPath = game });
    svm.Settings.Projects.Add(new AssetLibrarian.Core.Model.ProjectEntry { Name = "Holiday Film", UnityPath = film, App = AssetLibrarian.Core.Projects.ProjectApp.Premiere });
    typeof(MainViewModel).GetMethod("RefreshProjectChoices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(svm, null);
    sw.Navigate("packs");
    Pump(1500);
    var card = sw.GetVisualDescendants().OfType<Avalonia.Controls.Button>().First(b => b.Classes.Contains("packcard"));
    var at = card.TranslatePoint(new Point(30, 12), sw) ?? new Point();
    sw.MouseDown(at, Avalonia.Input.MouseButton.Right);
    sw.MouseUp(at, Avalonia.Input.MouseButton.Right);
    Pump(800);
    var menu = AssetLibrarian.App.Views.RightClick.LastMenu!;
    foreach (var x in menu.Items.ToList())
        Console.WriteLine("   " + (x is Avalonia.Controls.MenuItem mi ? $"{mi.Header}{(mi.ItemCount > 0 ? " ▸ " + string.Join(" | ", mi.Items.Select(k => k is Avalonia.Controls.MenuItem km ? km.Header : "----")) : "")}" : "----"));
    var send = menu.Items.OfType<Avalonia.Controls.MenuItem>().First(m => (m.Header as string)!.StartsWith("📤"));
    send.IsSubMenuOpen = true;
    Pump(800);
    Save(sw, Path.Combine(args[1], "1-pack-menu.png"));
    menu.Hide();
    Pump(300);
    var page = sw.GetVisualDescendants().OfType<AssetLibrarian.App.Views.Pages.PacksPage>().First();
    var cardVm = (PackCard)card.DataContext!;
    var target = svm.ProjectChoices.First(x => x.Name == "Holiday Film");
    var ask = typeof(AssetLibrarian.App.Views.Pages.PacksPage).GetMethod("AskSend", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    cardVm.Info.Licence = "Personal use only";
    var pending = (Task)ask.Invoke(page, new object[] { cardVm, target })!;
    Pump(4000);
    Save(sw, Path.Combine(args[1], "2-check-before-send.png"));
    var dialog = (Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(sw)?.Children ?? new Avalonia.Controls.Controls())
        .SelectMany(l => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(l).Prepend(l)).OfType<FluentAvalonia.UI.Controls.ContentDialog>().FirstOrDefault();
    foreach (var btn in dialog == null ? Enumerable.Empty<Avalonia.Controls.Button>() : Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(dialog).OfType<Avalonia.Controls.Button>().Where(x => x.IsEffectivelyVisible))
        Console.WriteLine($"dialog button: {btn.Content}");
    Console.WriteLine("dialog found: " + (dialog != null) + " pending: " + pending.Status + " " + pending.Exception?.GetBaseException().Message);
    dialog?.Hide(FluentAvalonia.UI.Controls.ContentDialogResult.Primary);
    for (int n = 0; n < 50 && !pending.IsCompleted; n++) Pump(100);
    Pump(2000);
    Console.WriteLine("Status: " + svm.Status);
    svm.SelectedProject = target;
    sw.Navigate("unity");
    Pump(2500);
    Save(sw, Path.Combine(args[1], "3-projects-video-editor.png"));
    Console.WriteLine("Film folder: " + string.Join(", ", Directory.EnumerateFiles(film, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(film, f))));
    var sending = svm.SendPack(cardVm, svm.ProjectChoices.First(x => x.Name == "My Game"));
    for (int n = 0; n < 100 && !sending.IsCompleted; n++) Pump(100);
    svm.SelectedProject = svm.ProjectChoices.First(x => x.Name == "My Game");
    Pump(2500);
    var add = sw.GetVisualDescendants().OfType<Avalonia.Controls.DropDownButton>().First(d => (d.Content as Avalonia.Controls.TextBlock)?.Text?.Contains("Add project") == true);
    add.Flyout!.ShowAt(add);
    Pump(1000);
    Save(sw, Path.Combine(args[1], "4-projects-unity-add-menu.png"));
    Console.WriteLine("Game folder: " + string.Join(", ", Directory.EnumerateFiles(game, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(game, f))));
    svm.Settings.Projects.RemoveAll(x => x.Name is "My Game" or "Holiday Film"); svm.Settings.Save();
    return 0;
}

// "multipacks <outDir> <workDir>": Ctrl+click and Shift+click several packs, open them together in Library, and the one
// check before sending them all (with each restricted pack listed in red).
if (args[0] == "multipacks")
{
    var work = args[2];
    var root = Path.Combine(work, "Library");
    foreach (var (pack, files) in new[] {
        ("3D/Kenney/Cars", new[] { "Models/Car.obj", "Textures/Paint.png" }),
        ("3D/Kenney/Trees", new[] { "Models/Oak.obj", "Models/Pine.obj" }),
        ("3D/Someone/Castle", new[] { "Models/Tower.obj", "Models/Wall.obj" }),
        ("Audio/Someone/Bells", new[] { "Bell.wav" }) })
        foreach (var f in files) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, pack, f))!); File.WriteAllText(Path.Combine(root, pack, f), f.EndsWith(".obj") ? "v 0 0 0\n" : "x"); }
    var game = Path.Combine(work, "My Game");
    Directory.CreateDirectory(Path.Combine(game, "Assets")); Directory.CreateDirectory(Path.Combine(game, "ProjectSettings"));
    var mvm = new MainViewModel();
    var mw = new MainWindow { DataContext = mvm, Width = 1500, Height = 950 };
    mw.Show();
    mvm.OpenLibrary(root);
    if (mvm.Assets.Count == 0) { mvm.ScanCommand.Execute(null); Pump(4000); }
    mvm.Settings.Projects.RemoveAll(x => x.Name == "My Game");
    mvm.Settings.Projects.Add(new AssetLibrarian.Core.Model.ProjectEntry { Name = "My Game", UnityPath = game });
    typeof(MainViewModel).GetMethod("RefreshProjectChoices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(mvm, null);
    mw.Navigate("packs");
    Pump(1500);
    var cards = mw.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Where(b => b.Classes.Contains("packcard")).ToList();
    void Click(Avalonia.Controls.Control c, Avalonia.Input.RawInputModifiers mods)
    {
        var at = c.TranslatePoint(new Point(40, 40), mw) ?? new Point();
        mw.MouseDown(at, Avalonia.Input.MouseButton.Left, mods);
        mw.MouseUp(at, Avalonia.Input.MouseButton.Left, mods);
        Pump(400);
    }
    Click(cards[0], Avalonia.Input.RawInputModifiers.Control);
    Click(cards[2], Avalonia.Input.RawInputModifiers.Shift);
    Console.WriteLine($"picked: {mvm.PickedPacksText}: {string.Join(", ", mvm.PickedPackCards.Select(c => c.Info.Name))}; page still packs: {mw.GetVisualDescendants().OfType<AssetLibrarian.App.Views.Pages.PacksPage>().First().IsEffectivelyVisible}");
    Save(mw, Path.Combine(args[1], "1-picked.png"));
    var picked = mvm.PickedPackCards;
    foreach (var c in picked) c.Info.Licence = c.Info.Name == "Castle" ? "Personal use only" : c.Info.Name == "Bells" ? "" : "CC0";
    var page = mw.GetVisualDescendants().OfType<AssetLibrarian.App.Views.Pages.PacksPage>().First();
    var ask = typeof(AssetLibrarian.App.Views.Pages.PacksPage).GetMethod("AskSend", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var pending = (Task)ask.Invoke(page, new object[] { picked, mvm.ProjectChoices.First() })!;
    Pump(7000);
    Save(mw, Path.Combine(args[1], "2-send-check.png"));
    var dialog = (Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(mw)?.Children ?? new Avalonia.Controls.Controls())
        .SelectMany(l => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(l).Prepend(l)).OfType<FluentAvalonia.UI.Controls.ContentDialog>().FirstOrDefault();
    dialog?.Hide(FluentAvalonia.UI.Controls.ContentDialogResult.Primary);
    for (int n = 0; n < 50 && !pending.IsCompleted; n++) Pump(100);
    Pump(1000);
    Console.WriteLine("Status: " + mvm.Status);
    mvm.OpenPickedPacksCommand.Execute(null);
    Pump(2000);
    Console.WriteLine($"Library: {mvm.PackButtonLabel}; {mvm.OpenPacksText}; rows: {string.Join(", ", mvm.Assets.Select(a => a.Record.Name))}");
    Save(mw, Path.Combine(args[1], "3-open-together.png"));
    mvm.CloseOpenPacksCommand.Execute(null);
    Pump(800);
    Console.WriteLine($"After ✕: {mvm.PackButtonLabel}; rows: {mvm.Assets.Count}");
    mvm.Settings.Projects.RemoveAll(x => x.Name == "My Game"); mvm.Settings.Save();
    return 0;
}

// "duplicates <outDir> <workDir>": packs imported before. The pop-up, choices set, the review of an Overwrite pack,
// then several picked packs on the Packs page with Delete asked.
if (args[0] == "duplicates")
{
    var work = args[2];
    var root = Path.Combine(work, "Library");
    var dl = Path.Combine(work, "Downloads");
    Directory.CreateDirectory(root); Directory.CreateDirectory(dl);
    string MakeZip(string name, string folder, params string[] files)
    {
        var full = Path.Combine(dl, name);
        using var z = System.IO.Compression.ZipFile.Open(full, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var f in files) { using var w = new StreamWriter(z.CreateEntry($"{folder}/{f}").Open()); w.Write(f.EndsWith(".obj") ? "v 0 0 0\n" : "Licence text for " + folder); }
        return full;
    }
    var zips = new[]
    {
        MakeZip("POLYGON Farm.zip", "POLYGON Farm", "Barn.obj", "Cow.obj", "License.txt"),
        MakeZip("Nature Kit.zip", "Nature Kit", "Tree.obj", "Rock.obj", "License.txt"),
        MakeZip("Space Kit.zip", "Space Kit", "Rocket.obj", "License.txt"),
    };
    var dpaths = new AssetLibrarian.Core.Model.LibraryPaths(root);
    var dcat = new AssetLibrarian.Core.Model.Catalogue();
    foreach (var (z, vendor) in new[] { (zips[0], "Synty"), (zips[1], "Kenney") })
    {
        var r = AssetLibrarian.Core.Import.PackImporter.Analyse(z);
        r.Vendor = vendor; r.Domain = "3D";
        AssetLibrarian.Core.Import.PackImporter.Apply(r, dcat, dpaths, new DateTime(2026, 12, 1, 10, 0, 0));
    }
    dcat = new AssetLibrarian.Core.Scanning.Scanner(root).Scan(dcat);
    AssetLibrarian.Core.Model.CatalogueStore.Save(dpaths, dcat);
    var dvm = new MainViewModel();
    var dw = new MainWindow { DataContext = dvm, Width = 1500, Height = 900 };
    dw.Show();
    dvm.OpenLibrary(root);
    Pump(1500);
    var queue = zips.Select(z => (Path.GetFileName(z), (Func<AssetLibrarian.Core.Import.PackReview>)(() => AssetLibrarian.Core.Import.PackImporter.Analyse(z)))).ToList();
    var done = new List<string>();
    var check = (Task<List<(string, Func<AssetLibrarian.Core.Import.PackReview>)>>)typeof(MainViewModel)
        .GetMethod("CheckAlreadyImported", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .Invoke(dvm, new object[] { queue, done })!;
    Pump(2500);
    Save(dw, Path.Combine(args[1], "1-already-imported.png"));
    var ask = dw.GetVisualDescendants().OfType<AssetLibrarian.App.Views.Pages.AlreadyImportedView>().First().DataContext as AlreadyImportedViewModel;
    ask!.SetAll = "Overwrite";
    ask.Rows[1].Choice = "Make a copy";
    Pump(800);
    Save(dw, Path.Combine(args[1], "2-choices.png"));
    ask.ContinueCommand.Execute(null);
    for (int n = 0; n < 50 && !check.IsCompleted; n++) Pump(100);
    var next = check.Result;
    Console.WriteLine($"Going on to the review: {string.Join(", ", next.Select(q => q.Item1))}");
    var review = new ImportReviewViewModel(dvm, next);
    _ = dw.ShowImportReview(review);
    Pump(2000);
    Console.WriteLine($"Review: {review.Header} | {review.DuplicateNote} | blocker: {review.Review?.Blocker}");
    Save(dw, Path.Combine(args[1], "3-review-overwrite.png"));
    review.StopCommand.Execute(null);
    Pump(1500);
    dw.Navigate("packs");
    Pump(1500);
    foreach (var c in dvm.PackCards.Take(2).ToList()) dvm.TogglePick(c);
    Pump(500);
    var page = dw.GetVisualDescendants().OfType<AssetLibrarian.App.Views.Pages.PacksPage>().First();
    var items = page.MenuFor(dvm.PickedPackCards[0]);
    Console.WriteLine("Menu: " + string.Join(" | ", items.Select(i => i?.Header ?? "---")));
    dvm.DeletePickedPacksCommand.Execute(null);
    Pump(1000);
    Console.WriteLine("Delete text: " + dvm.DeleteText);
    Save(dw, Path.Combine(args[1], "4-delete-several.png"));
    return 0;
}

// "duppacks <outDir> <workDir>": Tools > Duplicate packs with two packs imported twice, all but the oldest ticked.
if (args[0] == "duppacks")
{
    var work = args[2];
    var root = Path.Combine(work, "Library");
    var dl = Path.Combine(work, "Downloads");
    Directory.CreateDirectory(root); Directory.CreateDirectory(dl);
    var paths = new AssetLibrarian.Core.Model.LibraryPaths(root);
    var cat = new AssetLibrarian.Core.Model.Catalogue();
    foreach (var (name, vendor) in new[] { ("POLYGON Farm", "Synty"), ("Nature Kit", "Kenney"), ("Space Kit", "Kenney") })
    {
        var zip = Path.Combine(dl, name + ".zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            foreach (var f in new[] { "A.obj", "B.obj", "License.txt" }) { using var sw = new StreamWriter(z.CreateEntry($"{name}/{f}").Open()); sw.Write(f.EndsWith(".obj") ? "v 0 0 0\n" : "Licence for " + name); }
        for (int copy = 0; copy < (name == "Space Kit" ? 1 : name == "Nature Kit" ? 3 : 2); copy++)
        {
            var r = AssetLibrarian.Core.Import.PackImporter.Analyse(zip);
            r.Vendor = vendor; r.Domain = "3D";
            AssetLibrarian.Core.Import.PackImporter.Apply(r, cat, paths, new DateTime(2026, 12, 1 + copy * 11, 10, 0, 0));
        }
    }
    cat = new AssetLibrarian.Core.Scanning.Scanner(root).Scan(cat);
    AssetLibrarian.Core.Model.CatalogueStore.Save(paths, cat);
    var pvm = new MainViewModel();
    var pw = new MainWindow { DataContext = pvm, Width = 1500, Height = 950 };
    pw.Show();
    pvm.OpenLibrary(root);
    Pump(1500);
    pw.Navigate("tools");
    pvm.CheckDuplicatePacksCommand.Execute(null);
    Pump(2000);
    pvm.TickNewerDuplicatePacksCommand.Execute(null);
    Pump(500);
    var card = pw.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().First(t => t.Text == "📦 Duplicate packs");
    var scroller = card.GetVisualAncestors().OfType<Avalonia.Controls.ScrollViewer>().First();
    var at = card.TranslatePoint(new Point(0, 0), (Avalonia.Visual)scroller.Content!) ?? new Point();
    scroller.Offset = new Vector(0, Math.Max(0, at.Y - 20));
    Pump(800);
    Console.WriteLine(pvm.DuplicatePacksText + " | " + pvm.RemoveDuplicatePacksText);
    Save(pw, Path.Combine(args[1], "5-tools-duplicate-packs.png"));
    return 0;
}

// "importlist <library> <outDir> <list.json> <unityProject>": Tools > Send files from a list: the card, the check page, then the result.
if (args[0] == "importlist")
{
    var jvm = new MainViewModel();
    var jw = new MainWindow { DataContext = jvm, Width = 1500, Height = 1000 };
    jw.Show();
    jvm.OpenLibrary(args[1]);
    jvm.ProjectChoices.Add(new AssetLibrarian.Core.Model.ProjectEntry { Name = Path.GetFileName(args[4]), UnityPath = args[4] });
    Pump(1000);
    jw.Navigate("tools");
    Pump(800);
    Save(jw, Path.Combine(args[2], "1-tools-card.png"));
    _ = (Task)typeof(MainViewModel).GetMethod("OpenImportListFile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(jvm, new object[] { args[3] })!;
    Pump(3000);
    Save(jw, Path.Combine(args[2], "2-check.png"));
    var page = jw.GetVisualDescendants().OfType<AssetLibrarian.App.Views.Pages.ProjectImportView>().First();
    _ = ((ProjectImportViewModel)page.DataContext!).SendCommand.ExecuteAsync(null);
    Pump(3000);
    Save(jw, Path.Combine(args[2], "3-sent.png"));
    jvm.SelectedProject = jvm.ProjectChoices.Last();
    jw.Navigate("unity");
    Pump(1500);
    Save(jw, Path.Combine(args[2], "4-projects.png"));
    return 0;
}

// "scrollpanel <library> <outDir> <archive>": turns the mouse wheel over every scroll area in the preview panel (Info/Tags/
// Related, the "what's inside" picker, the Import review's variations) at a few window sizes. Exits 1 if any end can't be reached.
if (args[0] == "scrollpanel")
{
    bool allOk = true;
    void Check(Avalonia.Controls.Window win, string name)
    {
        var panel = win.GetVisualDescendants().OfType<AssetLibrarian.App.Views.Controls.PreviewStack>().First(p => p.IsEffectivelyVisible);
        Save(win, Path.Combine(args[2], name + "-1-top.png"));
        // Only the panel's own scroll areas, not the ones inside text boxes and lists.
        foreach (var area in panel.GetVisualDescendants().OfType<Avalonia.Controls.ScrollViewer>().Where(a => a.IsEffectivelyVisible && a.TemplatedParent == null).ToList())
        {
            var content = (Avalonia.Controls.Control)area.Content!;
            // Near the left edge, clear of lists that scroll by themselves.
            var at = area.TranslatePoint(new Point(4, area.Bounds.Height / 2), win)!.Value;
            for (int i = 0; i < 40; i++) { win.MouseWheel(at, new Vector(0, -1)); Pump(10); }
            Pump(300);
            double bottom = content.TranslatePoint(new Point(0, content.Bounds.Height), area)!.Value.Y;
            bool ok = bottom <= area.Bounds.Height + 1;
            allOk &= ok;
            Console.WriteLine($"{name}: {content.GetType().Name} shown {area.Bounds.Height:0}, content {content.Bounds.Height:0}, scrolled {area.Offset.Y:0}: {(ok ? "end reachable" : "CUT OFF")}");
        }
        Save(win, Path.Combine(args[2], name + "-2-bottom.png"));
    }
    foreach (var (pw, ph) in new[] { (1920, 1030), (1280, 720) })
    {
        var cvm = new MainViewModel();
        var cw = new MainWindow { DataContext = cvm, Width = pw, Height = ph };
        cw.Show();
        cvm.OpenLibrary(args[1]);
        Pump(1200);
        foreach (var kind in new[] { AssetLibrarian.Core.Model.AssetKind.Model, AssetLibrarian.Core.Model.AssetKind.Archive })
        {
            var row = cvm.Assets.FirstOrDefault(a => a.Record.Kind == kind && !a.Record.IsInContainer);
            if (row == null) { Console.WriteLine($"no {kind} in the library"); continue; }
            cw.SelectAssets(new HashSet<string> { row.Record.Id }, false);
            Pump(2500);
            Check(cw, $"library-{kind}-{ph}".ToLowerInvariant());
            // Collapsing Info gives its room to the preview; opening it again squeezes the area and it still scrolls.
            var info = cw.GetVisualDescendants().OfType<Avalonia.Controls.Expander>().First(x => x.IsEffectivelyVisible && x.Header is Avalonia.Controls.TextBlock { Text: "Info" });
            info.IsExpanded = false; Pump(800);
            Check(cw, $"library-{kind}-{ph}-info-closed".ToLowerInvariant());
            info.IsExpanded = true; Pump(800);
            Check(cw, $"library-{kind}-{ph}-info-reopened".ToLowerInvariant());
        }
        var review = new ImportReviewViewModel(cvm, new List<string> { args[3] });
        _ = cw.ShowImportReview(review);
        Pump(1500);
        review.Selected = review.Entries.First(e => e.Entry.Name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase) || e.Entry.Name.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase));
        Pump(2000);
        Check(cw, $"import-{ph}");
        cw.Close();
    }
    return allOk ? 0 : 1;
}

if (args[0] == "setup")
{
    var uvm = new MainViewModel();
    var uw = new MainWindow { DataContext = uvm, Width = 1500, Height = 900 };
    uw.Show();
    uvm.OpenLibrary(args[2]);
    var setup = new SetupViewModel(uvm);
    typeof(SetupViewModel).GetMethod("AddLibraryRow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(setup, new object[] { args[3] });
    _ = uw.ShowSetup(setup);
    Pump(800);
    setup.NextScan = false; setup.NextImport = true; // as if the Import option was clicked
    Pump(300);
    var sv = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(uw).OfType<Avalonia.Controls.ScrollViewer>().FirstOrDefault(x => x.DataContext == setup);
    sv?.ScrollToEnd();
    Pump(800);
    Save(uw, Path.Combine(args[1], "setup-import-into.png"));
    Console.WriteLine($"import into: {setup.ImportInto?.Name} ({setup.ImportInto?.Root}), shown = {setup.ShowImportInto}");
    return 0;
}

var lib = args[0];
var outDir = args[1];
var search = args.Length > 2 ? args[2] : "";

var vm = new MainViewModel();
// SHOT_SIZE=1920x1040 renders at another window size (default 1500x900).
var size = (Environment.GetEnvironmentVariable("SHOT_SIZE") ?? "1500x900").Split('x');
var w = new MainWindow { DataContext = vm, Width = double.Parse(size[0]), Height = double.Parse(size[1]) };
w.Show();
if (File.Exists("/usr/bin/blender")) vm.Settings.BlenderPath = "/usr/bin/blender"; // the Linux box this runs on
vm.OpenLibrary(lib);
if (vm.Assets.Count == 0) { vm.ScanCommand.Execute(null); Pump(4000); }
vm.SearchText = search;
Pump(500);
Save(w, Path.Combine(outDir, "main.png"));
// The Source page: the same browser, listing only source files.
w.Navigate("source");
Pump(800);
Save(w, Path.Combine(outDir, "source.png"));
w.Navigate("library");
Pump(500);

var item = vm.Assets.FirstOrDefault(a => a.Record.Kind == AssetLibrarian.Core.Model.AssetKind.Model && !a.Record.IsInContainer) ?? vm.Assets.FirstOrDefault();
if (item != null)
{
    w.SelectAssets(new HashSet<string> { item.Record.Id }, false);
    Pump(4000);
    Save(w, Path.Combine(outDir, "model.png"));
}
var archive = vm.Assets.FirstOrDefault(a => a.Record.Kind == AssetLibrarian.Core.Model.AssetKind.Archive && !a.Record.IsInContainer);
if (archive != null)
{
    w.SelectAssets(new HashSet<string> { archive.Record.Id }, false);
    Pump(2500);
    Save(w, Path.Combine(outDir, "archive.png"));
    // Pick a model inside the archive: the preview shows under the asset picker, which keeps its own scroll.
    var pc = vm.PackageContents;
    var first = pc?.Sections.FirstOrDefault()?.Items.FirstOrDefault();
    if (pc != null && first != null)
    {
        pc.Sections[0].Selected = first;
        Pump(4000);
        Save(w, Path.Combine(outDir, "archive-model.png"));
        // Collapse every section (asset picker, Info, Tags, Related): the preview takes the room.
        foreach (var ex in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Avalonia.Controls.Expander>().ToList()) ex.IsExpanded = false;
        Pump(1500);
        Save(w, Path.Combine(outDir, "archive-collapsed.png"));
    }
}
vm.ShowTiles = true;
vm.SearchText = "";
Pump(5000);
Save(w, Path.Combine(outDir, "tiles.png"));
w.Navigate("packs");
Pump(3000);
Save(w, Path.Combine(outDir, "packs.png"));
return 0;

static void Pump(int ms)
{
    var end = DateTime.Now.AddMilliseconds(ms);
    while (DateTime.Now < end) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); }
}

static void Save(Avalonia.Controls.Window w, string path)
{
    var frame = w.CaptureRenderedFrame();
    frame?.Save(path);
    Console.WriteLine("saved " + path);
}
