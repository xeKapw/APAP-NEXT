using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record AtlasInfo(
    string Id = "sprout-valley", string Version = "1", int Width = 8192, int Height = 8192,
    double MetersPerPixel = 0.256348, bool HasImage = false, string Revision = "0")
{
    public bool Contains(WorldPoint p) =>
        p.X >= 0 && p.Y >= 0 && p.X < Width * MetersPerPixel && p.Y < Height * MetersPerPixel;
}

public enum WaypointKind { Stop, Pass, Interact, Takeoff, Land }
public enum Travel { Ground, Air }
public enum AltitudeMode { Stop, Smooth }
public enum RouteSource { Local, Builtin, Workshop }

public sealed record FarmStation(int Seconds, int Soft, int Hard, string Mode = "auto",
    WorldPoint[]? Inner = null, WorldPoint[]? Outer = null, WorldPoint[]? Sweep = null, int Laps = 1,
    int BossCampKills = 5, double BossRespawnS = 60, int BossDailyLimit = 5)
{
    public WorldPoint? ResolveBoss(WorldPoint center, IEnumerable<WorldPoint> sites)
    {
        if (Mode == "normal") return null;
        double limit = Mode == "boss" ? Math.Max(80, Soft + 35) : Math.Max(35, Soft + 15);
        WorldPoint? nearest = null;
        foreach (var site in sites)
        {
            double distance = center.DistanceTo(site);
            if (distance > limit || nearest.HasValue && distance == limit) continue;
            nearest = site;
            limit = distance;
        }
        return nearest;
    }

    public static bool Outside(WorldPoint[]? vertices, int radius, WorldPoint center, WorldPoint position) =>
        vertices is { Length: >= 3 } ? !Geometry.Inside(position, vertices) :
        radius > 0 && center.DistanceTo(position) > radius;

    public bool AtBoss(WorldPoint center, WorldPoint position, WorldPoint boss, WorldPoint[] sites) =>
        !Outside(Outer, Hard, center, position) && ResolveBoss(position, sites) == boss;

    public void Check(AtlasInfo atlas, WorldPoint center)
    {
        if (BossCampKills is < 1 or > 20 || BossDailyLimit is < 0 or > 50 ||
            !double.IsFinite(BossRespawnS) || BossRespawnS is < 5 or > 600)
            throw new DataError("farm.badCamp");
        if (Mode is not ("auto" or "normal" or "boss") || Laps is < 1 or > 20 ||
            Sweep is { Length: < 2 or > 128 }) throw new DataError("farm.badZone");
        foreach (var path in new[] { Inner, Outer })
            if (path != null && (path.Length is < 3 or > 128 || !path.All(atlas.Contains) ||
                !Geometry.Inside(center, path))) throw new DataError("farm.badZone");
        foreach (var p in Sweep ?? [])
            if (!atlas.Contains(p) || Outside(Outer, Hard, center, p) || Outside(Inner, Soft, center, p))
                throw new DataError("farm.badZone");
    }
}

public sealed record Waypoint(double X, double Y, WaypointKind Kind = WaypointKind.Stop,
    double Radius = 3, int Layer = 0, Travel Travel = Travel.Ground, string Interaction = "",
    WorldPoint? Teleport = null, double? Height = null, double AltitudeSeconds = 0,
    AltitudeMode AltitudeMode = AltitudeMode.Stop, string? BossName = null, string? BossLocale = null, FarmStation? Station = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldPoint Position => new(X, Y);
}

public sealed record FarmPreset(bool Smart, string[]? Axis, int Delay, int DeathRetryCount, int Rounds);

public sealed record Route(
    string Id, string Name, string MapId, string MapVersion, int Revision, Waypoint[] Points,
    WorldPoint[][]? Fences = null, WorldPoint[][]? Roads = null, bool Loop = false, string? BaseHash = null,
    bool Flight = false, bool PreviewOnly = false, FarmPreset? FarmOptions = null)
{
    // Existing imported boss names predate language tags and were calibrated on the Simplified Chinese client.
    [System.Text.Json.Serialization.JsonIgnore]
    public string ClientLocale => Points.FirstOrDefault() is { BossName: { Length: > 0 } } first
        ? first.BossLocale ?? "zh-CN" : "common";

    public WorldPoint? HealingPin(WorldPoint? here)
    {
        if (Points.FirstOrDefault() is not { Teleport: { } start } first) return null;
        if (string.IsNullOrWhiteSpace(first.BossName)) return start;
        return Points.Where(p => string.IsNullOrWhiteSpace(p.BossName) && p.Teleport.HasValue && p.Teleport != start)
            .OrderBy(p => p.Teleport!.Value.DistanceTo(here ?? first.Position))
            .Select(p => p.Teleport).FirstOrDefault();
    }

    public static bool GroundLeg(Waypoint? from, Waypoint to, int layer) =>
        to.Layer == layer && to.Travel == Travel.Ground && to.Kind is not (WaypointKind.Takeoff or WaypointKind.Land)
        && (from == null || from.Layer == layer && from.Kind != WaypointKind.Takeoff && from.Travel == Travel.Ground);

    // A supervised flight starts at a measured origin. Timed vertical inputs must be explicit.
    public static bool LevelFlightLeg(Waypoint? from, Waypoint to, int layer) =>
        to.Layer == layer && to.Height is null &&
        (to.Kind == WaypointKind.Takeoff && to.Travel == Travel.Ground && from is null ||
         to.Kind is WaypointKind.Pass or WaypointKind.Stop && to.Travel == Travel.Air && to.Teleport is null &&
         from != null && from.Layer == layer && (from.Kind == WaypointKind.Takeoff || from.Travel == Travel.Air));

    public bool CanContinueMoving(int index)
    {
        if (index <= 0 || index >= Points.Length || (index + 1 == Points.Length && !Loop)) return false;
        var here = Points[index];
        var next = Points[(index + 1) % Points.Length];
        if (here.Kind != WaypointKind.Pass || here.Teleport != null || next.Teleport != null ||
            (here.AltitudeSeconds != 0 && here.AltitudeMode == AltitudeMode.Stop) ||
            !(GroundLeg(here, next, Points[0].Layer) ||
              Flight && LevelFlightLeg(here, next, Points[0].Layer))) return false;
        var incoming = Geometry.Bearing(Points[index - 1].Position, here.Position);
        var outgoing = Geometry.Bearing(here.Position, next.Position);
        return Math.Abs(Geometry.Turn(incoming, outgoing)) <= 32;
    }

    public Route Checked(AtlasInfo atlas, bool editing = false)
    {
        if (MapId != atlas.Id || MapVersion != atlas.Version) throw new DataError("route.version");
        if (Points == null || (!editing && Points.Length == 0) || Points.Length > 4096)
            throw new DataError("route.pointCount");
        if (!editing && (string.IsNullOrWhiteSpace(Name) || Name.Length > 100))
            throw new DataError("route.name");
        if (FarmOptions is { } preset && (preset.Axis != null && !BattleSequence.Valid(preset.Axis) ||
            preset.Delay is < 180 or > 5000 || preset.DeathRetryCount is < 0 or > 2 || preset.Rounds is < 1 or > 999))
            throw new DataError("convert.axis");
        int planned = Points.Length;
        var points = new Waypoint[Points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var point = Points[i];
            if (point == null || !atlas.Contains(point.Position) ||
                (point.Teleport is { } anchor && !atlas.Contains(anchor)))
                throw new DataError("route.bounds");
            if (point.Station is { } area)
            {
                area.Check(atlas, point.Position);
                if (area.Sweep != null) planned += (area.Sweep.Length + 1) * area.Laps;
                if (planned > 4096) throw new DataError("farm.badZone");
            }
            if (point.Station is { } site &&
                (point.Kind != WaypointKind.Stop || point.Travel != Travel.Ground || site.Seconds is < 1 or > 600
                || site.Soft is < 0 or > 500 || site.Hard is < 0 or > 500 || site.Hard > 0 && site.Soft >= site.Hard))
                throw new DataError("farm.zoneError");
            if (!double.IsFinite(point.AltitudeSeconds) || Math.Abs(point.AltitudeSeconds) > 30 ||
                (point.AltitudeSeconds != 0 && !Flight)) throw new DataError("route.flight");
            if (!editing && Flight && (Loop || !LevelFlightLeg(i > 0 ? points[i-1] : null, point, Points[0].Layer)))
                throw new DataError("route.flight");
            points[i] = point with
            {
                Radius = Math.Clamp(point.Radius, .5, 60),
                Interaction = (point.Interaction ?? "").Trim(),
                BossName = i == 0 && point.Travel == Travel.Ground && point.Teleport.HasValue
                    ? point.BossName?.Trim() : null,
                Layer = Math.Clamp(point.Layer, -128, 128)
            };
        }
        var fences = Lines(Fences, 3, atlas, editing);
        var roads = Lines(Roads, 2, atlas, editing);
        return this with { Points = points, Fences = fences, Roads = roads, Name = Name?.Trim() ?? "" };
    }

    private static WorldPoint[][] Lines(WorldPoint[][]? lines, int minCount, AtlasInfo atlas, bool editing)
    {
        if (lines == null) return [];
        if (lines.Length > 1024 || lines.Any(line => line == null ||
            (!editing && line.Length < minCount) || line.Any(p => !atlas.Contains(p))) ||
            lines.Sum(line => (long)line.Length) > 30000)
            throw new DataError("route.geometry");
        return lines.Where(line => line.Length >= minCount).ToArray();
    }
}

public sealed record RouteSummary(string Id, string Name, int Revision, RouteSource Source,
    int PointCount, string MapVersion, string MapId, bool Flight, bool PreviewOnly, bool ManualStart);
public sealed record Leg(int From, int To, WorldPoint[] Path, bool Gap, int Layer, Travel Travel);
public sealed record RoutePlan(Leg[] Legs, double Distance);
