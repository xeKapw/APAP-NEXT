namespace Apap.Games.AzurPromilia;

public static class OverlayEdge
{
    // Intersect the bearing ray with the inset rounded square, in pixels relative to the player.
    public static (double X, double Y)? Project(double dx, double dy, double width, double inset, double radius)
    {
        double extent = width / 2 - inset, longest = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (!(extent > 0 && longest > 0 && double.IsFinite(longest))) return null;
        double t = extent / longest;
        double corner = Math.Max(0, radius - inset), flat = extent - corner;
        if (Math.Min(Math.Abs(dx), Math.Abs(dy)) * t > flat)
        {
            double a = dx * dx + dy * dy, b = flat * (Math.Abs(dx) + Math.Abs(dy));
            t = (b + Math.Sqrt(Math.Max(0, b * b - a * (2 * flat * flat - corner * corner)))) / a;
        }
        return t < 1 ? (dx * t, dy * t) : null;
    }
}
