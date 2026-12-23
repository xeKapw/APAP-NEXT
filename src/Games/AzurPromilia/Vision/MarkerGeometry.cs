using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

// v92 HUD ellipse. The icon centre must be inside, but its texture and label may extend past it.
internal readonly record struct MarkerGeometry(PixelRect Content, bool Pin = false)
{
    public double X => Content.X + Content.Width * .5;
    public double Y => Content.Y + Content.Height * (555d / 1080);
    // Preserve the flag detector's v92 squared-radius tolerance of 1.04.
    private double Margin => Pin ? Math.Sqrt(1.04) : 1;
    public double A => Content.Width * (660d / 1920) * Margin;
    public double B => Content.Height * (395d / 1080) * Margin;

    public bool Contains(int x, int y)
    {
        double dx = (x - X) / A, dy = (y - Y) / B;
        return dx * dx + dy * dy <= 1;
    }

    public PixelRect SearchArea()
    {
        int pad = Scale(32);
        int left = (int)Math.Floor(X - A) - pad, top = (int)Math.Floor(Y - B) - pad;
        return new PixelRect(left, top, (int)Math.Ceiling(X + A) + pad - left,
            (int)Math.Ceiling(Y + B) + pad - top).Intersect(Content);
    }

    private int Scale(int n) => (int)Math.Round(n * Content.Height / 1080d);

    public PixelRect? Label(int x, int y)
    {
        if (!Contains(x, y)) return null;
        var box = new PixelRect(x - Scale(Pin ? 44 : 42), y + Scale(Pin ? 10 : 11),
            Scale(Pin ? 88 : 84), Scale(Pin ? 36 : 42));
        return box.Width > 0 && box.Height > 0 && box.Intersect(Content) == box ? box : null;
    }

    // A rounded range and an uncertain XY fix constrain |delta Z|, never its sign.
    internal static (double Low, double High)? VerticalBand(int meters, double horizontal)
    {
        double tolerance = Math.Max(3, meters * .05);
        if (meters <= 0 || !double.IsFinite(horizontal) || horizontal < 0 || horizontal > meters + tolerance)
            return null;
        static double Height(double r, double d) => Math.Sqrt(Math.Max(0, (r - d) * (r + d)));
        return (Height(meters - 1, horizontal + tolerance), Height(meters + 1, Math.Max(0, horizontal - tolerance)));
    }

    internal static bool ConfirmsDistance(string original, int meters)
    {
        string text = TextMatch.Compact(original);
        string expected = meters.ToString(System.Globalization.CultureInfo.InvariantCulture) + "m";
        return text.StartsWith(expected, StringComparison.OrdinalIgnoreCase) &&
            (text.Length == expected.Length || text.Length == expected.Length + 1 && !char.IsDigit(text[^1]));
    }

    internal static int Parse(IReadOnlyList<TextHit> lines, PixelRect box, int min, int max)
    {
        if (lines.Count != 1 || Math.Abs(lines[0].Bounds.Center.X - box.Center.X) > box.Width * .2) return 0;
        string text = TextMatch.Compact(lines[0].Text);
        if (text.Length is < 2 or > 4 || text[^1] is not ('m' or 'M') || text[0] == '0') return 0;
        return int.TryParse(text.AsSpan(0, text.Length - 1), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int meters) && meters >= min && meters <= max
            ? meters : 0;
    }
}
