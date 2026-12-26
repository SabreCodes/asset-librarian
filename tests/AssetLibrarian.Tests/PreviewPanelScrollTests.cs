using AssetLibrarian.App.Views.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>
/// The sections under the preview (Info, Tags, Related) scroll when they don't fit, instead of being cut off. Laid out in a
/// real window that isn't shown on screen, because the bug only appeared with a complete scroll area in it.
/// </summary>
public class PreviewPanelScrollTests
{
    private sealed class TestApp : Application
    {
        public override void Initialize() => Styles.Add(new FluentTheme());
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }

    /// <summary>A 700 tall panel: a 280 tall preview, a gap of 10, then a scroll area holding <paramref name="contentHeight"/>.</summary>
    private static async Task InPanel(double contentHeight, Action<Border, ScrollViewer, Border> test)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestApp));
        await session.Dispatch(() =>
        {
            var content = new Border { Height = contentHeight };
            var area = new ScrollViewer { Content = content };
            var preview = new Border { MinHeight = 280 };
            PreviewStack.SetGrows(preview, true);
            var window = new Window { Width = 500, Height = 700, Content = new PreviewStack { Spacing = 10, Children = { preview, area } } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            test(preview, area, content);
            window.Close();
        }, CancellationToken.None);
    }

    private static void AssertScrollsToTheEnd(ScrollViewer area)
    {
        Assert.Equal(410, area.Bounds.Height, 1); // 700 - 280 preview - 10 gap
        Assert.Equal(410, area.Viewport.Height, 1); // it used to believe all 1000 were on screen, so it never scrolled
        area.ScrollToEnd();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(590, area.Offset.Y, 1);
    }

    [Fact]
    public Task A_section_too_tall_for_the_panel_scrolls_to_its_end() =>
        InPanel(1000, (_, area, _) => AssertScrollsToTheEnd(area));

    [Fact]
    public Task A_section_that_grows_past_the_panel_starts_scrolling() => InPanel(100, (_, area, content) =>
    {
        Assert.Equal(100, area.Bounds.Height, 1);
        content.Height = 1000; // a section was opened, or a list filled in
        Dispatcher.UIThread.RunJobs();
        AssertScrollsToTheEnd(area);
    });

    [Fact]
    public Task A_section_that_shrinks_gives_its_room_to_the_preview() => InPanel(1000, (preview, area, content) =>
    {
        content.Height = 100; // a section was collapsed
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(100, area.Bounds.Height, 1);
        Assert.Equal(590, preview.Bounds.Height, 1);
    });
}
