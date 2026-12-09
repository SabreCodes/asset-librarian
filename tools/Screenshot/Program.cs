// Dev tool: renders the app headlessly and saves screenshots, so the UI can be checked without Windows.
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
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
