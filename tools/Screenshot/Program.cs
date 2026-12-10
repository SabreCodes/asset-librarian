// Dev tool: renders the app headlessly and saves screenshots, so the UI can be checked without Windows.
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AssetLibrarian.App.ViewModels;
using AssetLibrarian.App.Views;

AppBuilder.Configure<AssetLibrarian.App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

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
var w = new MainWindow { DataContext = vm, Width = 1500, Height = 900 };
w.Show();
vm.OpenLibrary(lib);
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
