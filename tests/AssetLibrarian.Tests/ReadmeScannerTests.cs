using AssetLibrarian.Core.Import;

namespace AssetLibrarian.Tests;

public class ReadmeScannerTests
{
    private static ReadmeFindings Scan(string text, string name = "readme.txt") => ReadmeScanner.Scan(new[] { (name, text) });

    [Fact]
    public void ChestWoWStyle_readme_gives_CC0_and_both_names()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "chestwowstyle-readme.txt"));
        var f = Scan(text);
        Assert.Equal("CC0 (public domain)", f.Licence);
        Assert.Null(f.Warning);
        Assert.Contains("CC0", f.LicenceQuote);
        var names = f.Authors.Select(a => a.Name).ToList();
        Assert.Contains("Nobiax", names);
        Assert.Contains("yughues", names);
        Assert.DoesNotContain(names, n => n.Equals("me", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("OpenGameArt", f.Sites);
        Assert.Contains("DeviantArt", f.Sites);
    }

    [Theory]
    [InlineData("Licensed under CC BY-NC 4.0", true)]
    [InlineData("Creative Commons Attribution-NonCommercial 4.0", true)]
    [InlineData("For personal use only.", true)]
    [InlineData("CC BY-ND 4.0", true)]
    [InlineData("You can use it even for commercial purposes. CC0", false)]
    public void Restrictive_terms_warn(string text, bool warn) => Assert.Equal(warn, Scan(text).Warning != null);

    [Theory]
    [InlineData("License: CC-BY 3.0", "CC BY 3.0 (credit needed)")]
    [InlineData("https://creativecommons.org/licenses/by/4.0/", "CC BY 4.0 (credit needed)")]
    [InlineData("Released under CC BY-SA 3.0", "CC BY-SA 3.0 (credit, share alike)")]
    [InlineData("Creative Commons Zero (CC0)", "CC0 (public domain)")]
    [InlineData("MIT License\nCopyright (c) 2024 Jane Doe", "MIT")]
    [InlineData("Bought on the Unity Asset Store", "Unity Asset Store EULA")]
    public void Licences_are_recognised(string text, string label) => Assert.Equal(label, Scan(text).Licence);

    [Fact]
    public void Unstated_CC_BY_version_says_so()
    {
        var f = Scan("Licence: CC-BY. Credit Kenney.");
        Assert.Equal("CC BY 4.0 (credit needed)", f.Licence);
        Assert.NotNull(f.Note);
    }

    [Fact]
    public void Copyright_and_itch_names_are_found()
    {
        var f = Scan("Copyright (c) 2023 Kay Lousberg\nMore at https://kaylousberg.itch.io");
        var names = f.Authors.Select(a => a.Name).ToList();
        Assert.Contains("Kay Lousberg", names);
        Assert.Contains("kaylousberg", names);
        Assert.Contains("itch.io", f.Sites);
    }
}
