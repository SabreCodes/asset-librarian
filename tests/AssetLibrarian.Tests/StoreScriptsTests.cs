using AssetLibrarian.Core.DownloadScripts;
using Xunit;

namespace AssetLibrarian.Tests;

public class StoreScriptsTests
{
    [Fact]
    public void Every_offered_script_is_built_in_and_a_userscript()
    {
        var offered = StoreScripts.All.Where(s => s.Available).ToList();
        Assert.Contains(offered, s => s.Store == "itch.io");
        Assert.Contains(offered, s => s.Store == "Kenney");
        foreach (var s in offered)
        {
            var js = s.Script();
            Assert.NotNull(js);
            Assert.StartsWith("// ==UserScript==", js);
            Assert.Contains("GM_registerMenuCommand", js);
        }
    }

    [Fact]
    public void Stores_that_forbid_scripts_get_no_script_and_say_why()
    {
        foreach (var s in StoreScripts.All.Where(s => !s.Available))
        {
            Assert.Null(s.Script());
            Assert.StartsWith("Not offered", s.Terms);
        }
        foreach (var store in new[] { "Unity Asset Store", "Fab", "Humble Bundle", "Synty" })
            Assert.DoesNotContain(StoreScripts.All, s => s.Store == store && s.Available);
    }
}
