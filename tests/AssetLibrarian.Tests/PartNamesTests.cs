using AssetLibrarian.Core.Blender;

public class PartNamesTests
{
    [Theory]
    [InlineData("Plank.1", "Plank", 1)]
    [InlineData("Plank.002", "Plank", 2)]
    [InlineData("Plank_03", "Plank_03", null)]
    [InlineData("Plank 4", "Plank 4", null)]
    [InlineData("Scroll-2", "Scroll-2", null)]
    [InlineData("Plank", "Plank", null)]
    [InlineData("Crate2", "Crate2", null)]
    [InlineData("SM_Prop_Barrel_01", "SM_Prop_Barrel_01", null)]
    [InlineData("book17.001", "book17", 1)]
    public void SplitsTheNumberOff(string name, string b, int? n) => Assert.Equal((b, n), PartNames.Split(name));

    [Fact]
    public void PlainNameIsTheTarget()
    {
        var names = new[] { "Plank.2", "Plank", "Plank.1", "Barrel" };
        Assert.Equal("Plank", PartNames.MergeTarget("Plank.2", names));
        Assert.Equal("Plank", PartNames.MergeTarget("Plank.1", names));
        Assert.Null(PartNames.MergeTarget("Plank", names));
        Assert.Null(PartNames.MergeTarget("Barrel", names));
    }

    [Fact]
    public void WithoutAPlainNameTheLowestNumberIsTheTarget()
    {
        var names = new[] { "Plank.3", "Plank.01", "Plank.2", "plank.10" };
        Assert.Equal("Plank.01", PartNames.MergeTarget("Plank.2", names));
        Assert.Equal("Plank.01", PartNames.MergeTarget("plank.10", names));
        Assert.Null(PartNames.MergeTarget("Plank.01", names));
        Assert.Equal(3, PartNames.Suggestions(names).Count);
    }

    [Fact]
    public void DifferentNamesAreLeftAlone()
    {
        Assert.Empty(PartNames.Suggestions(new[] { "Plank.1", "Planks.2", "Board.3" }));
        // Numbered on purpose: separate models.
        Assert.Empty(PartNames.Suggestions(new[] { "Scroll-1", "Scroll-2", "Scroll-3", "SM_Prop_01", "SM_Prop_02" }));
    }
}
