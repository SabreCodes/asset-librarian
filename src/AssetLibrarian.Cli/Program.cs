using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Preview;
using AssetLibrarian.Core.Scanning;

// Command-line companion to the app: handy for scripting and for testing without the UI.
// Nothing here deletes files. "organise" only prints the plan unless --apply is given.
if (args.Length < 2)
{
    Console.WriteLine("""
        assetlib scan <libraryRoot>               scan (incremental) and save the catalogue
        assetlib report <libraryRoot>             duplicates, overlaps and shared package content
        assetlib organise <libraryRoot> [--apply] show (or apply) the tidy-up plan
        assetlib extract <libraryRoot> <zipRel>   unzip into _Inbox, move zip to _Archives
        assetlib undo <libraryRoot>               undo the last batch of moves
        assetlib catalogue <libraryRoot> <outDir> write the CSV/Markdown catalogue
        assetlib related <libraryRoot> <id>       show what an asset needs
        assetlib export <libraryRoot> <unityProject> <id>...  copy assets + what they need into Unity
        assetlib render <modelFile> <out.ppm>     render a model preview
        assetlib split-blend <file.blend> [blender.exe]  one FBX per model, into "<name> (split)"
        assetlib split-all <libraryRoot> [blender.exe]   split every .blend into _Inbox, park originals in _Blend Sources
        assetlib smart-tag <libraryRoot> [--pack <key>] [--apply | --revert]  show (or add, or take off) smart tags
        """);
    return 1;
}

var cmd = args[0];
if (cmd == "split-blend")
{
    var exe = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(args.Length > 2 ? args[2] : null)
              ?? throw new InvalidOperationException("Blender not found; pass the path to blender.exe.");
    var res = await AssetLibrarian.Core.Blender.BlendSplitter.SplitAsync(exe, Path.GetFullPath(args[1]));
    Console.WriteLine($"Blender {res.BlenderVersion}, split by {res.Mode}: {res.Files.Count} FBX in {res.OutputDir}");
    foreach (var f in res.Files) Console.WriteLine("  " + Path.GetFileName(f));
    return 0;
}
if (cmd == "split-all")
{
    var exe = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(args.Length > 2 ? args[2] : null)
              ?? throw new InvalidOperationException("Blender not found; pass the path to blender.exe.");
    var lp = new LibraryPaths(Path.GetFullPath(args[1]));
    var c = CatalogueStore.Load(lp) ?? new Scanner(lp.Root).Scan(null);
    var r = await AssetLibrarian.Core.Blender.BlendBatch.RunAsync(exe, AssetLibrarian.Core.Blender.BlendBatch.Candidates(c), c, lp, new Progress<string>(Console.WriteLine));
    CatalogueStore.Save(lp, new Scanner(lp.Root).Scan(c));
    Console.WriteLine($"Split {r.Split} .blend(s) into {r.Models} FBX; {r.AlreadySplit} already split; {r.Errors.Count} error(s) {string.Join("; ", r.Errors)}");
    return 0;
}
if (cmd == "smart-tag")
{
    var lp = new LibraryPaths(Path.GetFullPath(args[1]));
    var c = CatalogueStore.Load(lp) ?? throw new InvalidOperationException("Scan the library first (assetlib scan).");
    int pi = Array.IndexOf(args, "--pack");
    var pack = pi > 0 && pi + 1 < args.Length ? args[pi + 1] : null;
    if (args.Contains("--revert"))
    {
        Console.WriteLine($"Took smart tags off {SmartTagger.RevertAll(c, pack)} file(s).");
        CatalogueStore.Save(lp, c);
        return 0;
    }
    var plan = SmartTagger.Plan(c, pack, r => r.InnerPath == null && r.Size < 100_000 && File.Exists(lp.Full(r.Path)) ? File.ReadAllText(lp.Full(r.Path)) : null);
    foreach (var g in plan.GroupBy(s => s.Tag).OrderByDescending(g => g.Count()))
        Console.WriteLine($"{g.Key}: {g.Count()} file(s), from {string.Join(", ", g.Select(s => s.Why).Distinct().Take(3))}. e.g. {string.Join(", ", g.Take(3).Select(s => s.Asset.Name))}");
    Console.WriteLine($"{plan.Count} tag(s) for {plan.Select(s => s.Asset).Distinct().Count()} file(s).");
    if (args.Contains("--apply"))
    {
        Console.WriteLine($"Added smart tags to {SmartTagger.Apply(plan)} file(s).");
        CatalogueStore.Save(lp, c);
    }
    return 0;
}
if (cmd == "render")
{
    var model = ModelPreview.Load(args[1]);
    Console.WriteLine($"{model.Meshes.Count} meshes, {model.Triangles} tris, {model.Animations} anims, {model.Bones} bones, textures: {string.Join(", ", model.TextureNames)}");
    if (args.Length > 3) foreach (var m in model.Meshes) m.Texture = LoadPpmOrTga(args[3]);
    var px = ModelPreview.Render(model, 256, 256, background: 0xFF303030);
    using var f = File.Create(args[2]);
    var header = System.Text.Encoding.ASCII.GetBytes($"P6\n{px.Width} {px.Height}\n255\n");
    f.Write(header);
    foreach (var c in px.Data) { f.WriteByte((byte)(c >> 16)); f.WriteByte((byte)(c >> 8)); f.WriteByte((byte)c); }
    return 0;
}

var paths = new LibraryPaths(args[1]);
var cat = CatalogueStore.Load(paths);
var progress = new Progress<ScanProgress>(p => { if (p.Done % 500 == 0) Console.Error.WriteLine($"{p.Stage} {p.Done}/{p.Total} {p.Current}"); });

switch (cmd)
{
    case "scan":
        var sw = System.Diagnostics.Stopwatch.StartNew();
        cat = new Scanner(paths.Root).Scan(cat, progress);
        CatalogueStore.Save(paths, cat);
        Console.WriteLine($"{cat.Assets.Count} records, {cat.Packs.Count} packs in {sw.Elapsed.TotalSeconds:0.0}s");
        foreach (var p in cat.Packs) Console.WriteLine($"  [{p.Domain}] {p.Vendor} / {p.Name}  ({p.SourceType}, {p.FileCount} files, {CatalogueExporter.Bytes(p.TotalBytes)}, {p.Licence})  key={p.Key}");
        break;
    case "report":
        Need(cat);
        var dups = DuplicateFinder.FindExact(cat!, paths, progress);
        Console.WriteLine($"Duplicate groups: {dups.Count}, reclaimable {CatalogueExporter.Bytes(dups.Sum(d => d.WastedBytes))}");
        foreach (var d in dups.Take(10)) Console.WriteLine($"  {d.Size} bytes: {string.Join(" | ", d.Members.Select(m => m.DisplayPath))}");
        foreach (var o in DuplicateFinder.FindPackOverlaps(cat!)) Console.WriteLine($"Overlap: {o.A.Name} <-> {o.B.Name}: {o.SharedFiles} shared. {o.Recommendation}");
        foreach (var s in DuplicateFinder.FindSharedPackageContent(cat!)) Console.WriteLine($"Shared: {s.InnerFolder} {s.Files} files {CatalogueExporter.Bytes(s.Bytes)} in {s.Packages.Count} packages");
        CatalogueStore.Save(paths, cat!);
        break;
    case "organise":
        Need(cat);
        var plan = OrganisePlanner.Plan(cat!, paths);
        foreach (var m in plan.Moves) Console.WriteLine($"  {m.From}\n    -> {m.To}");
        foreach (var s in plan.Skipped) Console.WriteLine($"  SKIP {s.Path}: {s.Reason}");
        foreach (var z in plan.ArchivesToExtract) Console.WriteLine($"  EXTRACT FIRST {z}");
        Console.WriteLine($"{plan.Moves.Count} moves, {plan.Skipped.Count} skipped, {plan.ArchivesToExtract.Count} archives to extract");
        if (args.Contains("--apply"))
        {
            var (moved, failures, batch) = OrganisePlanner.Apply(plan, cat!, paths, progress);
            CatalogueStore.Save(paths, cat!);
            Console.WriteLine($"Moved {moved}, failed {failures.Count}, batch {batch}");
            foreach (var f in failures) Console.WriteLine($"  FAIL {f.From}: {f.Reason}");
        }
        break;
    case "extract":
        Need(cat);
        var (target, files) = ArchiveExtractor.Extract(args[2], cat!, paths);
        cat = new Scanner(paths.Root).Scan(cat, progress);
        CatalogueStore.Save(paths, cat);
        Console.WriteLine($"Extracted {files} files to {target}");
        break;
    case "undo":
        Need(cat);
        var ops = new FileOps(paths);
        var last = ops.UndoableBatches().FirstOrDefault();
        if (last.Batch == null) { Console.WriteLine("Nothing to undo"); break; }
        var fails = ops.Undo(last.Batch, cat);
        cat!.RekeyPacks();
        CatalogueStore.Save(paths, cat);
        Console.WriteLine($"Undid {last.Label} ({last.Moves} moves), {fails.Count} problems");
        foreach (var f in fails) Console.WriteLine($"  {f.From}: {f.Reason}");
        break;
    case "catalogue":
        Need(cat);
        var extras = new CatalogueExporter.Extras
        {
            Duplicates = DuplicateFinder.FindExact(cat!, paths), Overlaps = DuplicateFinder.FindPackOverlaps(cat!),
            Shared = DuplicateFinder.FindSharedPackageContent(cat!),
        };
        var built = CatalogueExporter.Build(cat!, extras);
        CatalogueExporter.WriteTo(args[2], built);
        Console.WriteLine($"Wrote {built.Count} files to {args[2]}");
        break;
    case "export":
        Need(cat);
        var rf = new RelationFinder(cat!);
        var picked = args.Skip(3).Select(id => cat!.Assets.First(a => a.Id.EndsWith(id, StringComparison.OrdinalIgnoreCase))).ToList();
        var closure = rf.Closure(picked, includeSuggested: false);
        var rep = UnityExporter.Export(closure, cat!, paths, args[2]);
        foreach (var w in rep.Written) Console.WriteLine($"  + {w}");
        foreach (var w in rep.Skipped) Console.WriteLine($"  = {w}");
        foreach (var w in rep.Errors) Console.WriteLine($"  ! {w}");
        break;
    case "related":
        Need(cat);
        var asset = cat!.Assets.FirstOrDefault(a => a.Id.Equals(args[2], StringComparison.OrdinalIgnoreCase))
                    ?? cat.Assets.First(a => a.Id.EndsWith(args[2], StringComparison.OrdinalIgnoreCase));
        var rel = new RelationFinder(cat).Find(asset);
        Console.WriteLine($"{asset.DisplayPath}");
        foreach (var r in rel.Required) Console.WriteLine($"  needs   {r.Kind,-10} {r.DisplayPath}");
        foreach (var r in rel.Suggested.Take(30)) Console.WriteLine($"  maybe   {r.Kind,-10} {r.DisplayPath}");
        foreach (var n in rel.Notes) Console.WriteLine($"  note: {n}");
        break;
}
return 0;

static void Need(Catalogue? c) { if (c == null) { Console.Error.WriteLine("No catalogue yet, run scan first."); Environment.Exit(2); } }

static Pixels? LoadPpmOrTga(string path) => path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) ? TextureDecoder.DecodeTgaOrDds(path) : null;
