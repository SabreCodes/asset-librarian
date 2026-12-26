using Avalonia;
using Avalonia.Controls;
using AssetLibrarian.Core.Preview;

namespace AssetLibrarian.App.Views.Controls;

/// <summary>
/// The picture area of a preview. With room to spare (a fixed height from its parent) it fills it; in a list that only
/// gives it a width, it takes a landscape shape (<see cref="Aspect"/> wide to 1 tall), so it never turns into a tall
/// square in a narrow panel.
/// </summary>
public class PreviewSurface : Decorator
{
    public static readonly StyledProperty<double> AspectProperty =
        AvaloniaProperty.Register<PreviewSurface, double>(nameof(Aspect), 16.0 / 9.0);

    /// <summary>Width divided by height when the parent doesn't fix the height.</summary>
    public double Aspect
    {
        get => GetValue(AspectProperty);
        set => SetValue(AspectProperty, value);
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? 480 : available.Width;
        double h = double.IsInfinity(available.Height) ? w / Math.Max(0.1, Aspect) : available.Height;
        Child?.Measure(new Size(w, h));
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Child?.Arrange(new Rect(final));
        return final;
    }
}

/// <summary>
/// Lays out a preview panel top to bottom: the child marked <see cref="GrowsProperty"/> (the preview) always gets its
/// natural landscape size and any room left over; the others (title, asset picker, info) get their natural height when
/// it fits, otherwise they share what's left fairly and scroll inside. Collapsing a section gives its room to the preview.
/// </summary>
public class PreviewStack : Panel
{
    public static readonly AttachedProperty<bool> GrowsProperty =
        AvaloniaProperty.RegisterAttached<PreviewStack, Control, bool>("Grows");

    public static bool GetGrows(Control c) => c.GetValue(GrowsProperty);
    public static void SetGrows(Control c, bool v) => c.SetValue(GrowsProperty, v);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<PreviewStack, double>(nameof(Spacing), 8);

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>The most of the panel the preview's natural size may take before the others are squeezed.</summary>
    public static readonly StyledProperty<double> PreviewShareProperty =
        AvaloniaProperty.Register<PreviewStack, double>(nameof(PreviewShare), 0.55);

    public double PreviewShare
    {
        get => GetValue(PreviewShareProperty);
        set => SetValue(PreviewShareProperty, value);
    }

    private double[] _heights = Array.Empty<double>();

    static PreviewStack()
    {
        AffectsMeasure<PreviewStack>(SpacingProperty, PreviewShareProperty);
    }

    protected override Size MeasureOverride(Size available)
    {
        var kids = Children.Where(c => c.IsVisible).ToList();
        double width = available.Width;
        _heights = new double[Children.Count];
        if (kids.Count == 0) return default;
        bool fixedHeight = !double.IsInfinity(available.Height);
        double total = fixedHeight ? available.Height : double.PositiveInfinity;
        double gaps = Spacing * (kids.Count - 1);

        var natural = new Dictionary<Control, double>();
        foreach (var k in kids)
        {
            k.Measure(new Size(width, double.PositiveInfinity));
            natural[k] = k.DesiredSize.Height;
        }
        if (!fixedHeight)
        {
            foreach (var k in kids) _heights[Children.IndexOf(k)] = natural[k];
            return new Size(width, natural.Values.Sum() + gaps);
        }

        var grower = kids.FirstOrDefault(GetGrows);
        var others = kids.Where(k => k != grower).ToList();
        double room = Math.Max(0, total - gaps);
        double previewMin = grower == null ? 0 : Math.Min(natural[grower], room * PreviewShare);
        var give = PreviewSizing.Share(others.Select(k => natural[k]).ToList(), room - previewMin);
        for (int i = 0; i < others.Count; i++) _heights[Children.IndexOf(others[i])] = give[i];
        if (grower != null) _heights[Children.IndexOf(grower)] = Math.Max(previewMin, room - give.Sum());

        // A child that has to be smaller than it wants is measured again at the height it gets. Without that its scroll area
        // believes everything is on screen and never scrolls. It's still safe when a list fills in later: a squeezed
        // child's share doesn't depend on how much more it wants, and one that shrinks to fit reports its new size.
        foreach (var k in kids)
        {
            double h = _heights[Children.IndexOf(k)];
            if (h < natural[k] - 0.01) k.Measure(new Size(width, h));
        }
        return new Size(width, total);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double y = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            var c = Children[i];
            if (!c.IsVisible) continue;
            double h = i < _heights.Length ? _heights[i] : c.DesiredSize.Height;
            c.Arrange(new Rect(0, y, final.Width, h));
            y += h + Spacing;
        }
        return final;
    }
}
