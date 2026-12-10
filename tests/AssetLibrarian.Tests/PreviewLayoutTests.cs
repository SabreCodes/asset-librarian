using AssetLibrarian.Core.Preview;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>The preview panel layout: sections share the room fairly, and renders follow the panel's shape.</summary>
public class PreviewLayoutTests
{
    [Fact]
    public void Sections_that_fit_get_their_natural_height()
    {
        var give = PreviewSizing.Share(new double[] { 24, 100, 150 }, 400);
        Assert.Equal(new double[] { 24, 100, 150 }, give);
    }

    [Fact]
    public void Big_sections_split_what_is_left_after_small_ones()
    {
        // Title 24 fits; asset picker and info both want more than their share, so they split the remaining 276.
        var give = PreviewSizing.Share(new double[] { 24, 900, 500 }, 300);
        Assert.Equal(24, give[0]);
        Assert.Equal(138, give[1], 3);
        Assert.Equal(138, give[2], 3);
    }

    [Fact]
    public void A_short_section_gives_its_spare_room_to_a_long_one()
    {
        var give = PreviewSizing.Share(new double[] { 50, 900 }, 300);
        Assert.Equal(50, give[0]);
        Assert.Equal(250, give[1], 3);
    }

    [Fact]
    public void No_room_gives_zero_not_negative()
    {
        var give = PreviewSizing.Share(new double[] { 24, 100 }, -10);
        Assert.All(give, g => Assert.Equal(0, g));
    }

    [Fact]
    public void Render_size_keeps_a_landscape_shape()
    {
        var (w, h) = PreviewSizing.RenderSize(496, 279, 1);
        Assert.Equal(496, w);
        Assert.Equal(279, h);
        Assert.True(w > h);
    }

    [Fact]
    public void Render_size_is_capped_for_big_panels_but_keeps_its_shape()
    {
        var (w, h) = PreviewSizing.RenderSize(1200, 675, 2); // 2400 x 1350 device pixels
        Assert.True(w * h <= PreviewSizing.MaxPixels + 2000);
        Assert.Equal(16.0 / 9.0, (double)w / h, 2);
    }

    [Fact]
    public void Landscape_render_has_the_size_asked_for()
    {
        var model = new PreviewModel();
        model.Meshes.Add(new PreviewMesh
        {
            Positions = new[] { new System.Numerics.Vector3(0, 0, 0), new(1, 0, 0), new(0, 2, 0) },
            Indices = new[] { 0, 1, 2 },
        });
        var img = ModelPreview.Render(model, 320, 180, background: 0xFF000000);
        Assert.Equal(320, img.Width);
        Assert.Equal(180, img.Height);
    }
}
