using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using FluentAvalonia.Styling;

namespace AssetLibrarian.App.Services;

/// <summary>Applies the light/dark choice and accent colour from Settings to the whole app.</summary>
public static class ThemeService
{
    public static readonly string[] Themes = { "System", "Light", "Dark" };

    /// <summary>Accent colours offered in Settings ("Windows" uses the Windows accent colour).</summary>
    public static readonly (string Name, Color? Colour)[] Accents =
    {
        ("Windows", null),
        ("Blue", Color.Parse("#0067C0")),
        ("Teal", Color.Parse("#038387")),
        ("Green", Color.Parse("#107C10")),
        ("Purple", Color.Parse("#8764B8")),
        ("Pink", Color.Parse("#C239B3")),
        ("Red", Color.Parse("#C42B1C")),
        ("Orange", Color.Parse("#CA5010")),
        ("Gold", Color.Parse("#C19C00")),
        ("Slate", Color.Parse("#68768A")),
    };

    public static string ThemeLabel(string theme) => theme switch { "Light" => "Light", "Dark" => "Dark", _ => "Follow Windows" };

    public static void Apply(string? theme, string? accent)
    {
        var app = Application.Current;
        if (app == null) return;
        var fa = app.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault();
        switch (theme)
        {
            case "Light": if (fa != null) fa.PreferSystemTheme = false; app.RequestedThemeVariant = ThemeVariant.Light; break;
            case "Dark": if (fa != null) fa.PreferSystemTheme = false; app.RequestedThemeVariant = ThemeVariant.Dark; break;
            default: if (fa != null) fa.PreferSystemTheme = true; app.RequestedThemeVariant = ThemeVariant.Default; break;
        }
        if (fa == null) return;
        var colour = Accents.FirstOrDefault(a => a.Name == accent).Colour;
        if (colour is { } c) { fa.PreferUserAccentColor = false; fa.CustomAccentColor = c; }
        else { fa.CustomAccentColor = null; fa.PreferUserAccentColor = true; }
    }
}
