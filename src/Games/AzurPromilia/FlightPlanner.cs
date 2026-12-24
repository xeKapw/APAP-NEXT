using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record FlightPlan(Route Route, int[] Indices, int Moving, int Stops)
{
    public FlightBand[] Bands { get; init; } = [];
}

/// <summary>Plan a flight on a drawn polyline. Distances and heights are scene metres.</summary>
public static partial class FlightPlanner
{
    private const double Band = 5;
    private const double ShortLegCapacity = 3;
    private const double SlopeRemainder = 3;
    private const double ShallowDip = 8;
    private const double PassRadius = 2;
    private const int MaxPoints = 2049;
    private static readonly double Forward = FlightSpeed.ForwardAtReference;

    // Intermediate samples never become route points unless a hold starts there.
    private sealed class Node(Waypoint point, int index, double ground)
    {
        internal readonly Waypoint Point = point;
        internal readonly int Index = index;
        internal readonly double Ground = ground;
        internal double Minimum = ground;
        internal double Up, Down, Reserve, Peak;
        internal bool Level;
    }

    /// <summary>Supply a surface in route XY coordinates. Only the launch vertex uses landingZ.</summary>
    public static FlightPlan? Generate(Route route, AtlasInfo atlas, Func<WorldPoint, double?> elevation,
        double clearance, bool preserveManual = true, double? landingZ = null, CancellationToken cancel = default)
        => GenerateCore(route, atlas, elevation, clearance, preserveManual, landingZ, cancel, null, false);

    internal static FlightPlan? GenerateCore(Route route, AtlasInfo atlas, Func<WorldPoint, double?> elevation,
        double clearance, bool preserveManual, double? landingZ, CancellationToken cancel,
        FlightLayers? layers, bool flyOver)
    {
        if (route.Purpose != RoutePurpose.Patrol || route.Loop || !route.Flight ||
            route.Points is not { Length: >= 2 and <= MaxPoints } || !(clearance is >= 0 and <= 5000)) return null;
        var original = route.Checked(atlas, editing: true).Points;
        var retained = Enumerable.Range(0, original.Length).Where(i => !Replaceable(original, i, preserveManual)).ToArray();
        var points = retained.Select(i => original[i]).ToArray();
        int count = points.Length;
        var surface = new double[count];
        var distances = new double[count];
        for (int i = 0; i < count; i++)
        {
            var p = points[i];
            if (p.CalibrateGround || !Route.LevelFlightLeg(i == 0 ? null : points[i - 1], p, points[0].Layer)) return null;
            surface[i] = (i == 0 ? landingZ : null) ?? elevation(p.Position) ?? double.NaN;
            if (!double.IsFinite(surface[i])) return null;
            if (i > 0) distances[i] = distances[i - 1] + atlas.DistanceMeters(points[i - 1].Position, p.Position);
        }

        layers?.Scan(points, atlas, clearance, landingZ, flyOver, cancel);
        for (int attempt = 0; ; attempt++)
        {
            var plan = Compile(route, atlas, original, retained, points, surface, distances, elevation,
                layers, clearance, preserveManual, cancel);
            if (plan == null || layers == null) return plan;
            // Raising a nearby crest can invalidate another crossing. Bound replanning
            // by reverting to the upper surface on the final pass.
            if (!layers.RejectConflicts(plan.Route.Points, atlas, surface[0], cancel))
                return plan with { Bands = layers.Export() };
            if (attempt == 2) layers.UseUpper();
        }
    }

    private static FlightPlan? Compile(Route route, AtlasInfo atlas, Waypoint[] original, int[] retained,
        Waypoint[] points, double[] surface, double[] distances, Func<WorldPoint, double?> elevation,
        FlightLayers? layers, double clearance, bool preserveManual, CancellationToken cancel)
    {
        int count = points.Length;
        var ground = (double[])surface.Clone();
        if (layers != null)
            for (int i = 1; i < count; i++) ground[i] = layers.Floor(distances[i], surface[i]);
        List<Waypoint> result = [];
        int[] indices = new int[count];
        double level = ground[0] + Altitude.TakeoffHeight;
        double units = atlas.UnitsPerMeter;
        bool Pinned(int i) => preserveManual && points[i] is { AutoHold: false } p &&
            (p.HoldMeters.HasValue || p.HoldTarget != null || p.AltitudeSeconds != 0);
        void Add(Waypoint point, double target, AltitudeMode mode, int index = -1)
        {
            if (index >= 0) indices[index] = result.Count;
            double delta = target - level;
            double seconds = Math.Abs(delta) <= .01 ? 0 : Math.Round(FlightSpeed.ReferenceSeconds(delta, mode), 8);
            if (seconds == 0 && index < 0) return;
            result.Add(point with
            {
                Vertical = null, StationaryAltitude = false, HoldMeters = null,
                AltitudeMode = seconds == 0 ? AltitudeMode.Stop : mode, AltitudeSeconds = seconds,
                AutoHold = seconds != 0, HoldTarget = seconds == 0 ? null : new(.01, Z: target)
            });
            level += FlightSpeed.ReferenceMeters(seconds, mode);
        }

        // A manual hold owns its outgoing leg. Never split it or change its height reference.
        for (int i = 0; i < count;)
        {
            cancel.ThrowIfCancellationRequested();
            if (Pinned(i))
            {
                var p = points[i];
                int at = Altitude.ReferenceIndex(p, i);
                var amount = Altitude.Adjustment(p, level, at < count ? surface[at] : null);
                if (p.HoldTarget != null && (at >= count || amount == null)) return null;
                double seconds = amount.HasValue ? Math.Round(FlightSpeed.ReferenceSeconds(amount.Value, p.AltitudeMode), 8)
                    : p.AltitudeSeconds;
                indices[i++] = result.Count;
                result.Add(p with { AltitudeSeconds = seconds });
                level += p.HoldMeters ?? FlightSpeed.ReferenceMeters(seconds, p.AltitudeMode);
                continue;
            }
            var nodes = new List<Node> { new(points[i], i, ground[i]) };
            while (i + 1 < count && !Pinned(i))
            {
                i++;
                if (!Sample(nodes, points[i], i, ground[i], elevation, layers, distances[i - 1], units, cancel)) return null;
            }
            // Work in surface elevations until the final emission. Look ahead across drawn
            // vertices so a short cliff can borrow the preceding leg for a moving climb.
            Shape(nodes, level - clearance);
            for (int j = 0; j + 1 < nodes.Count; j++)
            {
                var a = nodes[j];
                var b = nodes[j + 1];
                double start = a.Minimum + clearance, end = b.Minimum + clearance;
                if (a.Level)
                {
                    Add(a.Point, start, AltitudeMode.Stop, a.Index);
                    continue;
                }
                double span = atlas.DistanceMeters(a.Point.Position, b.Point.Position);
                bool launch = j == 0 && start - level > .01;
                if (launch) Add(a.Point, start, AltitudeMode.Stop, a.Index);
                double delta = end - level;
                if (delta < -.01 && span > 0)
                {
                    double offset = span - (b.Point.Radius + PassRadius) / units -
                        Math.Abs(FlightSpeed.ReferenceSeconds(delta, AltitudeMode.Smooth)) * Forward;
                    if (!launch) Add(a.Point, level, AltitudeMode.Stop, a.Index);
                    Add(Pass(a.Point, b.Point, offset / span), end, AltitudeMode.Smooth);
                }
                else if (delta > .01 && span > 0)
                {
                    if (launch) Add(Pass(a.Point, b.Point, a.Reserve / span), end, AltitudeMode.Smooth);
                    else Add(a.Point, end, AltitudeMode.Smooth, a.Index);
                }
                else if (!launch) Add(a.Point, level, AltitudeMode.Stop, a.Index);
            }
            if (i == count - 1 && !Pinned(i))
            {
                double last = ground[i] + clearance;
                Add(points[i], last > level || level - last >= Band ? last : level, AltitudeMode.Stop, i);
                i++;
            }
        }
        if (result.Count > MaxPoints) return null;

        // Bind relative targets after all inserted passes are known. A smooth action
        // refers to its next point. A stationary action refers to the current point.
        var floors = new Dictionary<int, double>();
        // Runtime and other clients resolve AboveGround against the map's top surface.
        // A lower passage therefore needs an absolute target, even at a drawn vertex.
        for (int i = 0; i < count; i++) floors[indices[i]] = surface[i];
        int moving = 0, stops = 0;
        for (int j = 0; j < result.Count; j++)
        {
            var p = result[j];
            if (!(Math.Abs(p.AltitudeSeconds) <= FlightSpeed.MaxReferenceSeconds)) return null;
            if (p.AltitudeSeconds == 0) continue;
            if (p.AltitudeMode == AltitudeMode.Smooth && j + 1 < result.Count) moving++;
            else stops++;
            if (!p.AutoHold || p.HoldTarget?.Z is not double z) continue;
            if (floors.TryGetValue(Altitude.ReferenceIndex(p, j), out double floor) && Math.Abs(z - floor - clearance) < 1e-6)
                result[j] = p with { HoldTarget = new(.01, AboveGround: clearance) };
            else if (z is < -2000 or > 5000) return null;
        }
        var generated = route with
        {
            Points = [.. result], SpatialVersion = 1, FlightReference = FlightSpeed.ReferencePanel,
            Defaults = (route.Defaults ?? new FlightDefaults(clearance, 5, 4)) with { AboveGround = clearance }
        };
        // Keep selection stable for drawn points and map a replaced pass to the nearest
        // point on its own leg, even where the route crosses itself.
        var selection = new int[original.Length];
        for (int i = 0; i < count; i++)
        {
            selection[retained[i]] = indices[i];
            if (i == 0) continue;
            int cursor = indices[i - 1];
            for (int j = retained[i - 1] + 1; j < retained[i]; j++)
            {
                var at = original[j].Position;
                while (cursor < indices[i] && result[cursor + 1].Position.DistanceTo(at) <
                    result[cursor].Position.DistanceTo(at)) cursor++;
                selection[j] = cursor;
            }
        }
        return new(generated.Checked(atlas, editing: true), selection, moving, stops);
    }

    private static bool Replaceable(Waypoint[] points, int i, bool preserveManual)
    {
        if (i == 0 || i + 1 == points.Length || points[i] is not
            { AutoPass: true, AutoHold: true, Kind: WaypointKind.Pass, Travel: Travel.Air, Radius: PassRadius,
              Layer: var layer, Interaction: "", Station: null, Teleport: null, Height: null }) return false;
        var before = points[i - 1];
        var after = points[i + 1];
        if (before.Layer != layer || after.Layer != layer ||
            preserveManual && !before.AutoHold && before.AltitudeMode == AltitudeMode.Smooth &&
            (before.HoldTarget != null || before.HoldMeters != null || before.AltitudeSeconds != 0)) return false;
        var point = points[i].Position;
        double span = before.Position.DistanceTo(after.Position);
        double offset = before.Position.DistanceTo(point);
        return offset > 0 && offset < span &&
            Geometry.Lerp(before.Position, after.Position, offset / span).DistanceTo(point) < 1e-6;
    }

    private static Waypoint Pass(Waypoint from, Waypoint to, double fraction)
    {
        var p = Geometry.Lerp(from.Position, to.Position, fraction);
        return new(p.X, p.Y, WaypointKind.Pass, PassRadius, from.Layer, Travel.Air) { AutoPass = true };
    }

    private static double Capacity(double distance, bool up) =>
        Math.Abs(FlightSpeed.ReferenceMeters((up ? 1 : -1) * Math.Max(distance / Forward, 0), AltitudeMode.Smooth));

    private static bool Sample(List<Node> nodes, Waypoint target, int index, double end,
        Func<WorldPoint, double?> elevation, FlightLayers? layers, double offset, double units, CancellationToken cancel)
    {
        double Floor(WorldPoint p, double d) => elevation(p) is double z ? layers?.Floor(d, z) ?? z : double.NaN;
        var from = nodes[^1].Point;
        double span = from.Position.DistanceTo(target.Position) / units;
        int parts = Math.Max(1, (int)Math.Round(span / 48));
        for (int i = 1; i <= parts; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var a = nodes[^1];
            var p = i == parts ? target : Pass(from, target, i / (double)parts);
            double floor = i == parts ? end : Floor(p.Position, offset + i * span / parts);
            if (!double.IsFinite(floor)) return false;
            var b = new Node(p, i == parts ? index : -1, floor);
            nodes.Add(b);
            double length = span / parts;
            double radius = a.Point.Radius / units, next = p.Radius / units, margin = PassRadius / units;
            // A launch can require an initial stationary lift, followed by a pass in the same leg.
            a.Reserve = nodes.Count == 2 ? Math.Max(6, radius + 3) : 0;
            double lead = nodes.Count == 2 ? a.Reserve + margin : radius;
            a.Up = Capacity(length - lead - next, true);
            a.Down = Capacity(length - next - radius - 2 * margin - 2, false);
            double peak = a.Ground, at = 0;
            void Include(double d, double z)
            {
                if (z > peak) (peak, at) = (z, d);
                a.Minimum = Math.Max(a.Minimum, z - Capacity(d - lead, true));
                b.Minimum = Math.Max(b.Minimum, z - Capacity(length - d - next - 2 * margin, false));
            }
            // Cover a one-metre terrain cell at several offsets even on an oblique track.
            int steps = Math.Max(1, (int)Math.Ceiling(length * 4));
            for (int k = 0; k <= steps; k++)
            {
                double f = k / (double)steps, d = f * length;
                double z = k == 0 ? a.Ground : k == steps ? b.Ground :
                    Floor(Geometry.Lerp(a.Point.Position, p.Position, f), offset + (i - 1) * length + d);
                if (!double.IsFinite(z)) return false;
                Include(d, z);
            }
            layers?.Constrain(offset + (i - 1) * length, length, Include);
            a.Peak = peak;
            // At least one end must clear the entire intervening crest.
            if (at <= length / 2) a.Minimum = Math.Max(a.Minimum, peak);
            else b.Minimum = Math.Max(b.Minimum, peak);
        }
        return true;
    }

    private static void Shape(List<Node> nodes, double current)
    {
        // Several consecutive short legs with overlapping arrival radii cannot carry
        // a diagonal hold. Cross them level, changing height only at drawn points.
        for (int i = 0; i + 1 < nodes.Count;)
        {
            int end = i;
            while (end + 1 < nodes.Count && nodes[end] is { Index: >= 0, Down: <= ShortLegCapacity } a &&
                (a.Up <= ShortLegCapacity || a.Ground > nodes[end + 1].Ground)) end++;
            if (end - i >= 3)
            {
                for (int j = i; j < end; j++)
                {
                    var a = nodes[j];
                    a.Minimum = Math.Max(a.Minimum, a.Peak);
                    a.Level = true;
                    a.Up = a.Down = 0;
                }
            }
            i = Math.Max(end, i + 1);
        }

        // Collapse small undulations upwards, never through a crest.
        for (int i = 0; i < nodes.Count;)
        {
            int end = i + 1;
            double low = nodes[i].Minimum, high = low;
            while (end < nodes.Count)
            {
                double z = nodes[end].Minimum;
                // Finish a long descent when there is still room to fly down. Do not
                // mistake its residual height for a new undulation at the end.
                double range = Math.Max(high, z) - Math.Min(low, z);
                if (range >= Band || end == nodes.Count - 1 && i > 0 &&
                    nodes[i - 1].Minimum > high + Band && high - z > SlopeRemainder) break;
                low = Math.Min(low, z);
                high = Math.Max(high, z);
                end++;
            }
            while (i < end) nodes[i++].Minimum = high;
        }
        Constrain(nodes, current);

        // Descents finish late and climbs start early. With just one low vertex between
        // them a shallow dip would immediately reverse the keys. Only raise the trough:
        // both neighbouring holds get shorter and a broad valley retains its plateau.
        for (int i = 1; i + 1 < nodes.Count; i++)
        {
            double rim = Math.Min(nodes[i - 1].Minimum, nodes[i + 1].Minimum);
            if (rim - nodes[i].Minimum is > 0 and <= ShallowDip) nodes[i].Minimum = rim;
        }
        // Merge the short remainder of an asymmetric dip and recheck adjacent budgets.
        Constrain(nodes, current);
    }

    private static void Constrain(List<Node> nodes, double current)
    {
        for (int i = nodes.Count - 2; i >= 0; i--)
        {
            var a = nodes[i];
            var b = nodes[i + 1];
            if (a.Level && b.Level) continue;
            a.Minimum = Math.Max(a.Minimum, b.Minimum - a.Up);
            if (b.Minimum > a.Minimum && b.Minimum - a.Minimum < Band) a.Minimum = b.Minimum;
        }
        nodes[0].Minimum = Math.Max(nodes[0].Minimum, current);
        for (int i = 1; i < nodes.Count; i++)
        {
            var a = nodes[i - 1];
            var b = nodes[i];
            if (a.Level && b.Level) continue;
            b.Minimum = Math.Max(b.Minimum, a.Minimum - a.Down);
            bool finishing = i == nodes.Count - 1 && i >= 2 && nodes[i - 2].Minimum > a.Minimum + Band;
            if (a.Minimum > b.Minimum && a.Minimum - b.Minimum < (finishing ? SlopeRemainder : Band))
                b.Minimum = a.Minimum;
        }
    }
}
