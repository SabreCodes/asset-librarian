namespace AssetLibrarian.Core.Preview;

/// <summary>Sizing rules for the preview panel, kept here (not in the UI) so they can be tested.</summary>
public static class PreviewSizing
{
    /// <summary>Most pixels one 3D render may have: the renderer is software, so drags stay smooth on big screens.</summary>
    public const int MaxPixels = 420_000;

    /// <summary>The render size for a view area: its device pixels, shrunk to <see cref="MaxPixels"/> keeping the shape.</summary>
    public static (int Width, int Height) RenderSize(double width, double height, double scale = 1)
    {
        double w = Math.Max(1, width * scale), h = Math.Max(1, height * scale);
        double area = w * h;
        if (area > MaxPixels) { double f = Math.Sqrt(MaxPixels / area); w *= f; h *= f; }
        return (Math.Max(64, (int)Math.Round(w)), Math.Max(48, (int)Math.Round(h)));
    }

    /// <summary>
    /// Shares <paramref name="room"/> between sections wanting <paramref name="natural"/> heights: any that fit in an equal
    /// share get all they want, the rest split what remains equally (and scroll inside).
    /// </summary>
    public static double[] Share(IReadOnlyList<double> natural, double room)
    {
        var give = new double[natural.Count];
        var open = Enumerable.Range(0, natural.Count).ToList();
        room = Math.Max(0, room);
        while (open.Count > 0)
        {
            double share = room / open.Count;
            var fits = open.Where(i => natural[i] <= share).ToList();
            if (fits.Count == 0)
            {
                foreach (var i in open) give[i] = share;
                break;
            }
            foreach (var i in fits) { give[i] = natural[i]; room -= natural[i]; open.Remove(i); }
        }
        return give;
    }
}
