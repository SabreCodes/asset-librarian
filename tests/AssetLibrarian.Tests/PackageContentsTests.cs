using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using AssetLibrarian.Core.Scanning;
using Xunit;

namespace AssetLibrarian.Tests;

public class PackageContentsTests
{
    internal static string MakePackage(string path, params (string Guid, string PathName, byte[]? Asset)[] items)
    {
        using var fs = File.Create(path);
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        using var tar = new TarWriter(gz);
        foreach (var (g, p, data) in items)
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{g}/pathname") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(p + "\n00")) });
            if (data != null) tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{g}/asset") { DataStream = new MemoryStream(data) });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{g}/asset.meta") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("guid: " + g)) });
        }
        return path;
    }

    [Fact]
    public void Contents_lists_files_not_folders_and_extracts_several_in_one_pass()
    {
        var dir = Path.Combine(Path.GetTempPath(), "al-pkg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string G(char c) => new string(c, 32);
            var pkg = MakePackage(Path.Combine(dir, "Town.unitypackage"),
                (G('a'), "Assets/Synty/Town/Models/House.fbx", Encoding.UTF8.GetBytes("fbx-bytes")),
                (G('b'), "Assets/Synty/Town/Textures/Town_Texture_01.png", new byte[] { 1, 2, 3, 4 }),
                (G('c'), "Assets/Synty/Town/Models", null));
            var list = UnityPackageReader.Contents(pkg);
            Assert.Equal(new[] { "Assets/Synty/Town/Models/House.fbx", "Assets/Synty/Town/Textures/Town_Texture_01.png" }, list.Select(x => x.Path));
            Assert.Equal(9, list[0].Size);

            var files = UnityPackageReader.ExtractManyToTemp(pkg, new Dictionary<string, string> { [G('a')] = ".fbx", [G('b')] = ".png" }, Path.Combine(dir, "tmp"));
            Assert.Equal("fbx-bytes", File.ReadAllText(files[G('a')]));
            Assert.Equal(4, new FileInfo(files[G('b')]).Length);
            Assert.True(File.Exists(pkg)); // only read
        }
        finally { Directory.Delete(dir, true); }
    }
}
