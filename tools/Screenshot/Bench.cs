using Avalonia.Headless;
using AssetLibrarian.Core.Organising;
// Dev tool: a made-up big library (catalogue only, no real files) and timings of the slow spots Connor reported:
// opening/switching a library, typing in the search box, switching to tiles and back, and Finish setup with an import.
using System.Diagnostics;
using Avalonia.Threading;
using AssetLibrarian.App.ViewModels;
using AssetLibrarian.App.Views;
using AssetLibrarian.Core.Model;

static class Bench
{
    /// <summary>
    /// A library shaped like a big real one: Synty-style .unitypackages (GUIDs and references), zips, extracted pack
    /// folders with loose models and their textures, and source files (.blend, .psd, _Source folders).
    /// </summary>
    public static Catalogue Generate(string root, int unityPacks, int zipPacks, int loosePacks, int seed = 1)
    {
        var rnd = new Random(seed);
        var cat = new Catalogue { LibraryRoot = root, LastScanUtc = DateTime.UtcNow };
        string[] things = { "Barrel", "Crate", "Pallet", "Plank", "Fence", "Rock", "Tree", "House", "Wall", "Door", "Chair", "Table",
                            "Lamp", "Cart", "Wheel", "Sign", "Bush", "Cliff", "Bridge", "Tower", "Car", "Truck", "Bottle", "Box" };
        string[] tags = { "Prop", "Nature", "Building", "Vehicle/Car", "Furniture", "Author/Synty", "Vendor/Synty", "Medieval", "Farm" };
        var t0 = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        AssetRecord Rec(string path, string? inner, string name, AssetKind kind, string pack) => new()
        {
            Id = AssetRecord.MakeId(path, inner), Path = path, InnerPath = inner, Name = name,
            Extension = Path.GetExtension(name).ToLowerInvariant(), Kind = kind, Size = rnd.Next(1_000, 5_000_000),
            Modified = t0.AddMinutes(rnd.Next(0, 500_000)), PackKey = pack,
            Tags = new List<string> { tags[rnd.Next(tags.Length)], tags[rnd.Next(tags.Length)] }.Distinct().ToList(),
        };
        void Pack(string key, string name, string type, int files) =>
            cat.Packs.Add(new PackInfo { Key = key, Name = name, Vendor = "Vendor" + rnd.Next(20), Domain = "3D", SourceType = type, FileCount = files });

        // Synty-style packs: one .unitypackage of ~1,500 entries with GUID references, plus a _Source zip and a .blend.
        for (int p = 0; p < unityPacks; p++)
        {
            var key = $"3D/Synty/POLYGON_Pack{p:000}";
            var pkg = $"{key}/POLYGON_Pack{p:000}.unitypackage";
            cat.Assets.Add(Rec(pkg, null, Path.GetFileName(pkg), AssetKind.UnityPackage, key));
            var texGuids = new List<string>();
            for (int t = 0; t < 30; t++)
            {
                var r = Rec(pkg, $"Assets/Pack{p}/Textures/Pack{p}_Texture_{t:00}.png", $"Pack{p}_Texture_{t:00}.png", AssetKind.Texture, key);
                r.UnityGuid = Guid.NewGuid().ToString("N"); texGuids.Add(r.UnityGuid); cat.Assets.Add(r);
            }
            var matGuids = new List<string>();
            for (int m = 0; m < 60; m++)
            {
                var r = Rec(pkg, $"Assets/Pack{p}/Materials/Pack{p}_Mat_{m:00}.mat", $"Pack{p}_Mat_{m:00}.mat", AssetKind.Material, key);
                r.UnityGuid = Guid.NewGuid().ToString("N"); r.DependsOnGuids = new() { texGuids[m % texGuids.Count] };
                matGuids.Add(r.UnityGuid); cat.Assets.Add(r);
            }
            for (int i = 0; i < 450; i++)
            {
                var thing = things[rnd.Next(things.Length)];
                var mesh = Rec(pkg, $"Assets/Pack{p}/Models/SM_Prop_{thing}_{i:000}.fbx", $"SM_Prop_{thing}_{i:000}.fbx", AssetKind.Model, key);
                mesh.UnityGuid = Guid.NewGuid().ToString("N"); cat.Assets.Add(mesh);
                var prefab = Rec(pkg, $"Assets/Pack{p}/Prefabs/SM_Prop_{thing}_{i:000}.prefab", $"SM_Prop_{thing}_{i:000}.prefab", AssetKind.Prefab, key);
                prefab.UnityGuid = Guid.NewGuid().ToString("N"); prefab.DependsOnGuids = new() { mesh.UnityGuid, matGuids[rnd.Next(matGuids.Count)] };
                cat.Assets.Add(prefab);
            }
            for (int a = 0; a < 300; a++)
            {
                var r = Rec(pkg, $"Assets/Pack{p}/Animations/A_Anim_{a:000}.anim", $"A_Anim_{a:000}.anim", AssetKind.Animation, key);
                r.UnityGuid = Guid.NewGuid().ToString("N"); cat.Assets.Add(r);
            }
            for (int s = 0; s < 200; s++)
            {
                var r = Rec(pkg, $"Assets/Pack{p}/Scripts/Script{s:000}.cs", $"Script{s:000}.cs", AssetKind.Other, key);
                r.UnityGuid = Guid.NewGuid().ToString("N"); cat.Assets.Add(r);
            }
            var src = $"{key}/_Source/POLYGON_Pack{p:000}_SourceFiles.zip";
            cat.Assets.Add(Rec(src, null, Path.GetFileName(src), AssetKind.Archive, key));
            for (int s = 0; s < 40; s++)
                cat.Assets.Add(Rec(src, $"SourceFiles/FBX/SM_{things[s % things.Length]}_{s:00}.fbx", $"SM_{things[s % things.Length]}_{s:00}.fbx", AssetKind.Model, key));
            cat.Assets.Add(Rec($"{key}/_Source/Pack{p:000}.blend", null, $"Pack{p:000}.blend", AssetKind.SourceArt, key));
            Pack(key, $"POLYGON Pack {p}", "UnityPackage", 1);
        }

        // Zip packs: models and textures inside a zip (no GUIDs, so relations go by name).
        for (int z = 0; z < zipPacks; z++)
        {
            var key = $"Downloads/Zip{z:000}.zip";
            cat.Assets.Add(Rec(key, null, $"Zip{z:000}.zip", AssetKind.Archive, key));
            for (int i = 0; i < 250; i++)
            {
                var thing = things[rnd.Next(things.Length)];
                var m = Rec(key, $"Models/{thing}_{i:000}.fbx", $"{thing}_{i:000}.fbx", AssetKind.Model, key);
                m.ReferencedFiles = new() { $"{thing}_{i:000}_Albedo.png" }; cat.Assets.Add(m);
                cat.Assets.Add(Rec(key, $"Textures/{thing}_{i:000}_Albedo.png", $"{thing}_{i:000}_Albedo.png", AssetKind.Texture, key));
                cat.Assets.Add(Rec(key, $"Textures/{thing}_{i:000}_Normal.png", $"{thing}_{i:000}_Normal.png", AssetKind.Texture, key));
            }
            Pack(key, $"Zip pack {z}", "Zip", 1);
        }

        // Extracted packs: loose files on disk (these are the ~10k "source" files: models, textures, sounds, .psd).
        for (int f = 0; f < loosePacks; f++)
        {
            var key = $"3D/Vendor{f % 20}/Loose{f:000}";
            for (int i = 0; i < 25; i++)
            {
                var thing = things[rnd.Next(things.Length)];
                var m = Rec($"{key}/Models/{thing}_{i:00}.fbx", null, $"{thing}_{i:00}.fbx", AssetKind.Model, key);
                m.ReferencedFiles = new() { $"{thing}_{i:00}_BaseColor.png" }; cat.Assets.Add(m);
                cat.Assets.Add(Rec($"{key}/Textures/{thing}_{i:00}_BaseColor.png", null, $"{thing}_{i:00}_BaseColor.png", AssetKind.Texture, key));
                cat.Assets.Add(Rec($"{key}/Textures/{thing}_{i:00}_Normal.png", null, $"{thing}_{i:00}_Normal.png", AssetKind.Texture, key));
                cat.Assets.Add(Rec($"{key}/Sounds/{thing}_{i:00}.wav", null, $"{thing}_{i:00}.wav", AssetKind.Audio, key));
            }
            cat.Assets.Add(Rec($"{key}/Source/{key.Split('/')[^1]}.psd", null, $"{key.Split('/')[^1]}.psd", AssetKind.SourceArt, key));
            Pack(key, $"Loose pack {f}", "Folder", 101);
        }
        foreach (var p in cat.Packs) p.FileCount = cat.Assets.Count(a => a.PackKey == p.Key);
        return cat;
    }

    public static int Run(string[] args)
    {
        // bench <workDir> [unityPacks zipPacks loosePacks]
        var work = Path.GetFullPath(args[0]);
        int u = args.Length > 1 ? int.Parse(args[1]) : 80, z = args.Length > 2 ? int.Parse(args[2]) : 40, l = args.Length > 3 ? int.Parse(args[3]) : 100;
        var libA = Path.Combine(work, "LibraryA");
        var libB = Path.Combine(work, "LibraryB");
        foreach (var (lib, seed) in new[] { (libA, 1), (libB, 2) })
        {
            Directory.CreateDirectory(lib);
            var paths = new LibraryPaths(lib);
            if (!File.Exists(paths.CatalogueFile)) CatalogueStore.Save(paths, Generate(lib, u, z, l, seed));
        }
        var cat = CatalogueStore.Load(new LibraryPaths(libA))!;
        Console.WriteLine($"Library: {cat.Assets.Count:N0} records ({cat.Assets.Count(a => !a.IsInContainer):N0} loose files/packages, " +
                          $"{cat.Assets.Count(a => a.IsInContainer):N0} inside packages), {cat.Packs.Count} packs. Two libraries like this.");

        if (args.Contains("prof")) { Prof(libA); return 0; }
        if (args.Contains("dump"))
        {
            // Everything the speed-ups must not change, to compare against a build of the old code.
            var dc = CatalogueStore.Load(new LibraryPaths(libA))!;
            dc.RekeyPacks();
            var rf = new RelationFinder(dc);
            var gi = new GroupIndex(dc, rf);
            using var o = new StreamWriter(args[^1]);
            foreach (var a in dc.Assets) o.WriteLine($"K {a.Id} {a.PackKey} {AssetLibrarian.Core.Scanning.SourceFiles.IsSource(a)}");
            foreach (var g in gi.All.OrderBy(g => g.MainId, StringComparer.Ordinal)) o.WriteLine($"G {g.MainId} {string.Join(",", g.RelatedIds)}");
            foreach (var a in dc.Assets.Where((_, i) => i % 7 == 0))
            {
                var r = rf.Find(a);
                o.WriteLine($"F {a.Id} R={string.Join(",", r.Required.Select(x => x.Id))} S={string.Join(",", r.Suggested.Select(x => x.Id))} N={string.Join("|", r.Notes)}");
            }
            foreach (var p in dc.Packs) o.WriteLine($"P {p.Key} {p.Name} {p.FileCount}");
            var sorted = ListSorting.Sort(dc.Assets.Take(20000), FileSort.NameAToZ).Select(a => a.Id);
            o.WriteLine("S " + string.Join(",", sorted));
            return 0;
        }
        var vm = new MainViewModel();
        vm.Settings.AddLibrary(libA); vm.Settings.AddLibrary(libB);
        var w = new MainWindow { DataContext = vm, Width = 1500, Height = 900 };
        w.Show();
        w.Navigate("library");
        Settle(w, vm);

        var results = new List<string>();
        results.Add($"{"",-52}{"longest freeze",16}{"until shown",14}");
        void Report(string what, (double Worst, double Total) r)
        {
            results.Add($"{what,-52}{r.Worst,13:N0} ms{r.Total,11:N0} ms");
            Console.WriteLine(results[^1]);
        }
        var openAsync = typeof(MainViewModel).GetMethod("OpenLibraryAsync");
        // What clicking a library in the menu does: the background open where there is one, else the old blocking one.
        void Open(string lib, bool makeMain = true)
        {
            if (openAsync != null) openAsync.Invoke(vm, new object[] { lib, makeMain });
            else vm.OpenLibrary(lib, makeMain);
        }

        var shots = Array.IndexOf(args, "shots") is var si and >= 0 ? args[si + 1] : null;
        if (shots != null)
        {
            // What the window looks like while a big library opens, then the list once it's open.
            Directory.CreateDirectory(shots);
            Open(libA);
            Pump(w, 400);
            w.CaptureRenderedFrame()?.Save(Path.Combine(shots, "1-opening-library.png"));
            Settle(w, vm);
            vm.SearchText = "barrel";
            Pump(w, 30);
            w.CaptureRenderedFrame()?.Save(Path.Combine(shots, "2-typing.png"));
            Settle(w, vm);
            w.CaptureRenderedFrame()?.Save(Path.Combine(shots, "3-results.png"));
            vm.SearchText = "";
            Settle(w, vm);
        }

        Report("Open library A (like starting the app)", Measure(w, vm, () => Open(libA)));
        Report("Switch to library B", Measure(w, vm, () => Open(libB)));
        Report("Switch back to library A", Measure(w, vm, () => Open(libA)));

        // Typing: how long the window is frozen per key, and how long until the final list shows.
        foreach (var (label, kind) in new[] { ("only models", "Model"), ("every file", "All kinds") })
        {
            vm.SelectedKind = kind; Settle(w, vm);
            vm.SearchText = ""; Settle(w, vm);
            Report($"Type 'barrel', 8 keys/s ({label})", Measure(w, vm, () =>
            {
                foreach (var prefix in Prefixes("barrel")) { Key(w, () => vm.SearchText = prefix); Pump(w, 120); }
            }));
            Console.WriteLine("   " + vm.ResultCount);
            Report($"Clear the search ({label})", Measure(w, vm, () => vm.SearchText = ""));
        }
        Report("Collapse all packs", Measure(w, vm, () => vm.CollapseAllPacks()));
        Report("Open one pack", Measure(w, vm, () => vm.TogglePack(vm.Rows.OfType<PackRow>().First())));
        Report("Expand all packs", Measure(w, vm, () => vm.ExpandAllPacks()));
        Report("Collapse one pack", Measure(w, vm, () => vm.TogglePack(vm.Rows.OfType<PackRow>().First(p => p.IsOpen))));
        vm.ExpandAllPacks(); Settle(w, vm);
        Report("Show tiles", Measure(w, vm, () => vm.ShowTiles = true));
        Report("Back to list", Measure(w, vm, () => vm.ShowTiles = false));
        Report("Type 'crate' after tiles were shown once", Measure(w, vm, () => { foreach (var p in Prefixes("crate")) { Key(w, () => vm.SearchText = p); Pump(w, 120); } }));
        vm.SearchText = ""; Settle(w, vm);
        Report("Sort by Size", Measure(w, vm, () => vm.SortBy = vm.SortChoices[2]));
        Report("Sort by Name", Measure(w, vm, () => vm.SortBy = vm.SortChoices[0]));
        Report("Finish setup, import into library B", Measure(w, vm, () =>
        {
            vm.Settings.LibraryRoot = libA;
            if (openAsync != null) vm.GetType().GetMethod("FinishSetup")!.Invoke(vm, new object?[] { "browse-import", libB });
            else { vm.GetType().GetMethod("FinishSetup")!.Invoke(vm, new object?[] { "browse", null }); vm.OpenLibrary(libB, makeMain: false); } // what "import" did, minus the file picker
        }));

        Console.WriteLine();
        Console.WriteLine(string.Join(Environment.NewLine, results));
        return 0;
    }

    static void Prof(string lib)
    {
        var paths = new LibraryPaths(lib);
        for (int rep = 0; rep < 3; rep++)
        {
            var sw = Stopwatch.StartNew();
            var cat = CatalogueStore.Load(paths)!; var tLoad = sw.ElapsedMilliseconds; sw.Restart();
            cat.RekeyPacks(); var tRekey = sw.ElapsedMilliseconds; sw.Restart();
            var v = new LibraryView(new LibraryEntry { Root = lib, Name = "A" }) { Catalogue = cat };
            v.RefreshSourceKeys(); var tSrc = sw.ElapsedMilliseconds; sw.Restart();
            var rf = new RelationFinder(cat); var tRel = sw.ElapsedMilliseconds; sw.Restart();
            var gi = new GroupIndex(cat, rf); var tGroups = sw.ElapsedMilliseconds; sw.Restart();
            int n = cat.Assets.Count(a => v.IsSource(a)); var tSrc2 = sw.ElapsedMilliseconds; sw.Restart();
            var bases = cat.Assets.Where(GroupIndex.IsBase).ToList();
            sw.Restart(); foreach (var a in bases.Where(a => a.UnityGuid != null)) rf.Find(a); var tG = sw.ElapsedMilliseconds;
            sw.Restart(); foreach (var a in bases.Where(a => a.UnityGuid == null)) rf.Find(a); var tL = sw.ElapsedMilliseconds;
            Console.WriteLine($"find guid {tG} ({bases.Count(a => a.UnityGuid != null)})  find loose {tL} ({bases.Count(a => a.UnityGuid == null)})");
            var ml = cat.Assets.Where(a => a.Kind is AssetKind.Model or AssetKind.SourceArt || !a.IsInContainer && a.Kind is AssetKind.UnityPackage or AssetKind.Archive).ToList();
            foreach (var srt in new[] { FileSort.Largest, FileSort.NameAToZ, FileSort.Largest, FileSort.NameAToZ })
            {
                sw.Restart(); var rows = PackageTree.Build(ml, srt, null, _ => null, _ => null, false);
                var t1 = sw.ElapsedMilliseconds; GC.Collect();
                Console.WriteLine($"tree {srt} {t1} ms, {rows.Count} rows of {ml.Count}");
            }
            Console.WriteLine($"load {tLoad}  rekey {tRekey}  sourcekeys {tSrc}  relations {tRel}  groups {tGroups}  issource(cached) {tSrc2}");
        }
    }

    static IEnumerable<string> Prefixes(string word) => Enumerable.Range(1, word.Length).Select(n => word[..n]);

    static double _worst, _inPump;

    /// <summary>The longest time the window was frozen (one stretch of UI-thread work), and the time until the result was
    /// on screen, background work included.</summary>
    static (double Worst, double Total) Measure(MainWindow w, MainViewModel vm, Action act)
    {
        _worst = 0; _inPump = 0;
        var sw = Stopwatch.StartNew();
        var one = Stopwatch.StartNew();
        act();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        // Typing pumps the UI between keys (Pump records those stretches itself): count only the rest here.
        _worst = Math.Max(_worst, _inPump > 0 ? 0 : one.Elapsed.TotalMilliseconds);
        Settle(w, vm);
        return (_worst, sw.Elapsed.TotalMilliseconds);
    }

    static void Pump(MainWindow w, int ms)
    {
        var end = DateTime.Now.AddMilliseconds(ms);
        _inPump += 1;
        while (DateTime.Now < end) { Step(w); Thread.Sleep(5); }
    }

    /// <summary>Runs the UI until nothing is pending: no busy flag, no background search running.</summary>
    static void Settle(MainWindow w, MainViewModel vm)
    {
        var busy = typeof(MainViewModel).GetProperty("IsWorking");
        var deadline = DateTime.Now.AddMinutes(5);
        do
        {
            Step(w);
            if (busy?.GetValue(vm) is true) { Thread.Sleep(5); continue; }
            Step(w);
            if (busy?.GetValue(vm) is not true) break;
        } while (DateTime.Now < deadline);
    }

    /// <summary>One key press: the time until the window can take the next one.</summary>
    static void Key(MainWindow w, Action press)
    {
        var sw = Stopwatch.StartNew();
        press();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        _worst = Math.Max(_worst, sw.Elapsed.TotalMilliseconds);
    }

    static void Step(MainWindow w)
    {
        var sw = Stopwatch.StartNew();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        _worst = Math.Max(_worst, sw.Elapsed.TotalMilliseconds);
    }
}
