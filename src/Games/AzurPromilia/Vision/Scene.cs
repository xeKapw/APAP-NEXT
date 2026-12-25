using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public enum TeleportRead { None, Options, Boss, Marker }

/// <summary>All detections use a single frame, with coordinates in physical client pixels.</summary>
public sealed record Scene(
    long FrameId, string Page, string? Overlay, IReadOnlyDictionary<string, PixelRect> Hits,
    double? HeadingDeg = null, double? CameraDeg = null)
{
    public IReadOnlyList<string> Layers { get; init; } = Overlay is null ? [] : [Overlay];
    public InteractionRow[] Interactions { get; init; } = [];
    public string[] PanelLabels { get; init; } = [];
    public string? CardReview { get; init; }
    public bool Transition => Page == "ap.loading";
    public bool InCombat => Hits.ContainsKey("combat");
    public bool Mounted => Hits.ContainsKey("mounted") || Flying;
    public bool Flying => Hits.ContainsKey("flying");
    public PixelRect? MiniMap => Hits.TryGetValue("minimap", out var rect) ? rect : null;
}

/// <summary>Position is absent for an ambiguous match, even when the highest peak is strong.</summary>
public sealed record MiniFix(WorldPoint? Position, double Score, double RunnerUp, bool Ambiguous);

/// <summary>For one map view only. World coordinates are metres east and south of the map image origin.</summary>
public sealed class MapFix
{
    private readonly double a, b, tx, ty, det;

    internal MapFix(double a, double b, double tx, double ty, PixelRect viewport,
        Pixel? marker, double score, int inliers)
    {
        (this.a, this.b, this.tx, this.ty) = (a, b, tx, ty);
        det = a * a + b * b;
        Viewport = viewport;
        Position = marker is { } p ? Unproject(p) : null;
        Score = score;
        Inliers = inliers;
    }

    public PixelRect Viewport { get; }
    internal double WorldUnitsPerPixel => Math.Sqrt(det);
    public WorldPoint? Position { get; }
    public double Score { get; }
    public int Inliers { get; }

    public Pixel Project(WorldPoint point)
    {
        double x = point.X - tx, y = point.Y - ty;
        return new((int)Math.Round((a * x + b * y) / det), (int)Math.Round((-b * x + a * y) / det));
    }

    public WorldPoint Unproject(Pixel pixel) =>
        new(a * pixel.X - b * pixel.Y + tx, b * pixel.X + a * pixel.Y + ty);
}
