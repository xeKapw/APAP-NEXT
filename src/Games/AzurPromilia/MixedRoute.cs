using Apap.Core;

namespace Apap.Games.AzurPromilia;

// Timed changes always use the authored 900-speed seconds. Preview and execution infer
// transitions again after each edit. No stale takeoffs are saved with the waypoint.
public sealed record FarmAction(string Kind, double? Seconds = null, AltitudeMode? Mode = null, bool? Automatic = null,
    double? HoldMeters = null)
{
    // The action kind owns the direction in the file. Transient waypoints use signed values.
    internal Waypoint ApplyLift(Waypoint point) => point with
    {
        Travel = Travel.Air, AltitudeMode = Mode!.Value,
        AltitudeSeconds = Kind == "descend" ? -Seconds!.Value : Seconds!.Value,
        HoldMeters = Kind == "descend" ? -HoldMeters : HoldMeters
    };

    // A TP command may still be showing the world at the departure point.
    public bool GuardWalk(Waypoint target) => Kind == "s" || Kind == "ground" && target.Teleport == null;
}

public static class MixedRoute
{
    public static bool CanBypassGround(Route route, int index) =>
        index > 0 && index + 1 < route.Points.Length &&
        route.Points[index] is { Travel: Travel.Ground, Kind: WaypointKind.Pass or WaypointKind.Stop,
            Teleport: null, Station: not { Mode: "boss" }, Actions: null or [], DwellSeconds: null or 0,
            AltitudeSeconds: 0, Vertical: null, Altitude: null } &&
        !route.Points[index].DirectGround &&
        route.Points[index + 1] is { Travel: Travel.Ground, DirectGround: false };

    // Only a fresh takeoff into a landing or final destination can borrow height.
    // An intermediate pass, authored lift or XYZ profile owns its own clearance.
    internal static bool AutomaticTransfer(Route route, int index) =>
        route.Purpose == RoutePurpose.Mixed && index > 0 && route.SpatialVersion == null &&
        route.Points[index] is { Travel: Travel.Air, Vertical: null, AltitudeSeconds: 0 } &&
        Steps(route, index - 1) is [.., { Kind: "takeoff" }] &&
        Steps(route, index) switch
        {
            [{ Kind: "air" }, { Kind: "land" or "dismount" }, ..] => true,
            [{ Kind: "air" }] => !route.Loop && index == route.Points.Length - 1,
            _ => false
        };

    internal static bool SingleLandingScan(Route route, int index, bool fight) =>
        !fight || route.Points[index].Teleport.HasValue || route.FarmOptions?.PatrolLanding == true;

    public static Job NormalBattle(Route route)
    {
        var preset = route.FarmOptions;
        return new("farm", route.Id, Smart: preset?.Smart ?? true, Axis: preset?.Axis,
            Delay: preset?.Delay ?? 140, Cooldown: route.FarmOrigin == "v92-farm" ? 0 : 5);
    }

    // Preserve the library key so checks, discoveries and playlists still refer to this line.
    public static bool GroundStations(Route route) =>
        route is { Purpose: RoutePurpose.Patrol, Flight: false, Loop: false, PreviewOnly: false } &&
        route.Points.Any(p => p.Station != null) && route.Points[0].Travel == Travel.Ground &&
        !route.Points.Skip(1).Any(p => p.Teleport != null) && route.Points.All(p =>
            p.Travel == Travel.Ground && p.Layer == route.Points[0].Layer && p.Altitude == null &&
            p.Kind is not (WaypointKind.Takeoff or WaypointKind.Land));

    public static Route Upgrade(Route source)
    {
        if (source is not { Purpose: RoutePurpose.FarmShiny, SpatialVersion: 1 } && !GroundStations(source)) return source;
        return FromFarm(source) with { Id = source.Id, Revision = source.Revision, BaseHash = source.BaseHash };
    }

    public static bool SpatialFlight(Route route) => route.Points.Any(p => p.Vertical != null);

    internal static Route FromFarm(Route source, string? owner = null)
    {
        if (owner != null && (source.SpatialVersion != null || source.FlightReference != null ||
            source.FarmVersion != null || source.Purpose != RoutePurpose.Patrol || source.Points is not { Length: > 0 and <= 4096 } ||
            source.Points.Any(p => p == null || p.Actions != null || p.PointId != null || p.Vertical != null ||
                p.HoldTarget != null || p.HoldMeters != null || p.AutoHold)))
            throw new DataError("convert.version");
        if (source.Purpose == RoutePurpose.Mixed) return source with { Id = "", BaseHash = null, Revision = 1 };
        bool shiny = source.Purpose == RoutePurpose.FarmShiny;
        if (!RoutePurpose.Known(source.Purpose) || owner is not (null or "farm") || shiny && owner != null ||
            !shiny && owner == null && !source.Points.Any(p => p.Station != null))
            throw new DataError("route.purpose");
        var points = source.Points.Select((p, i) =>
        {
            var station = source.CombatStop(p) ? new FarmStation(0, 0, Search: "rotate", Combat: "s")
                : p.Station is { } site ? site with { Search = "sweep", Combat = "normal" } : null;
            var actions = RouteMovement.Authored(p);
            return p with
            {
                PointId = $"p{i + 1}", Station = station, Actions = actions.Length > 0 ? actions : null,
                Kind = p.Kind is WaypointKind.Takeoff or WaypointKind.Land ? WaypointKind.Stop : p.Kind,
                HoldTarget = null, HoldMeters = null, AutoHold = false, AltitudeSeconds = 0, AltitudeMode = AltitudeMode.Stop
            };
        }).ToArray();
        return source with
        {
            Id = "", BaseHash = null, Revision = 1, Purpose = RoutePurpose.Mixed, FarmVersion = 1,
            FarmOrigin = owner == "farm" ? "isolated" : source.Purpose,
            SourceId = source.SourceId ?? source.Id, Points = points, PreviewOnly = true, Flight = false, SpatialVersion = null, FlightReference = null
        };
    }

    internal static void Check(Route route)
    {
        if (route.FarmVersion != 1 || route.Flight || route.SpatialVersion != null)
            throw new DataError("route.mixedVersion");
        HashSet<string> ids = [];
        for (int i = 0; i < route.Points.Length; i++)
        {
            var p = route.Points[i];
            if (p == null || string.IsNullOrWhiteSpace(p.PointId) || !ids.Add(p.PointId))
                throw new DataError("route.mixedId");
            if (i == 0 && p.Travel != Travel.Ground || i != 0 && p.Teleport != null ||
                p.Kind is WaypointKind.Takeoff or WaypointKind.Land)
                throw new DataError("route.mixedStart");
            if (p.Station is { } site && (site.Search is not ("sweep" or "rotate") || site.Combat is not ("normal" or "s")))
                throw new DataError("farm.badZone");
            foreach (var action in p.Actions ?? [])
            {
                if (action == null || action.Automatic != null) throw new DataError("convert.action");
                if (action.Kind is "ascend" or "descend")
                {
                    if (action.Seconds is not (> 0 and <= FlightSpeed.MaxReferenceSeconds) || action.Mode is not (AltitudeMode.Stop or AltitudeMode.Smooth))
                        throw new DataError("route.flight");
                    if (action.HoldMeters is double amount)
                    {
                        var lift = action.ApplyLift(p);
                        if (!(amount > 0) || !FlightSpeed.MatchesMeters(lift.HoldMeters!.Value, lift.AltitudeSeconds, lift.AltitudeMode))
                            throw new DataError("route.verticalTarget");
                    }
                }
                else if (action.Kind is not ("takeoff" or "land" or "dismount" or "mount") ||
                    action.Seconds != null || action.Mode != null || action.HoldMeters != null) throw new DataError("convert.action");
            }
        }
    }

    public static string? PreviewReason(Route route)
    {
        if (route.FarmVersion != 1 || route.Flight || route.SpatialVersion != null) return "route.mixedVersion";
        if (route.Loop) return "route.mixedTravel";
        if (!route.Points.Any(p => p.Station != null)) return "convert.noStations";
        bool spatial = SpatialFlight(route);
        if (spatial && route.Points[0].Teleport == null) return "route.flightOrigin";
        for (int i = 0; i < route.Points.Length; i++)
        {
            var p = route.Points[i];
            if (p.Layer != route.Points[0].Layer || p.Travel == Travel.Air && p.Kind == WaypointKind.Interact)
                return "route.mixedTravel";
            var steps = Steps(route, i);
            if (steps.Any(s => s.Kind == "mount")) return "route.mixedTravel";
            if (!HeightSupported(route, i, steps, spatial)) return "route.mixedHeight";
        }
        return null;
    }

    internal static bool HeightSupported(Route route, int index, FarmAction[] steps, bool spatial)
    {
        var p = route.Points[index];
        if (p.Altitude != null || p.CalibrateGround || p.StationaryAltitude ||
            spatial && index > 0 && (p.Travel != Travel.Air || p.Vertical == null || p.DwellSeconds > 0))
            return false;
        bool airborne = p.Travel == Travel.Air;
        for (int j = 0; j < steps.Length; j++)
        {
            var step = steps[j];
            if (step.Kind == "takeoff") airborne = true;
            if (step.Kind is "land" or "dismount") airborne = false;
            if (step.Kind is not ("ascend" or "descend")) continue;
            if (spatial || !airborne || step.Mode != AltitudeMode.Stop &&
                !RouteMovement.LeavesInFlight(route, index, steps, j)) return false;
        }
        return true;
    }

    public static bool EndsAtStation(Route route, int index, bool lastLine) =>
        lastLine && !route.Loop && index == route.Points.Length - 1 && route.Points[index].Station is { } site &&
        Steps(route, index)[^1].Kind == site.Combat;

    // S has a fixed itinerary only when the author explicitly chose a usable path.
    // A closing edge returns to the first vertex without searching it a second time.
    public static IEnumerable<(Waypoint Target, bool Scan)> ShinyStops(Waypoint anchor)
    {
        if (anchor.Station is not { Combat: "s", Search: "sweep" } site || !site.HasCircuit()) yield break;
        var ring = site.DistinctVertices();
        Waypoint Stop(WorldPoint at) => at == anchor.Position ? anchor.CenterStop() :
            new(at.X, at.Y, Radius: 2, Layer: anchor.Layer);
        for (int lap = 0; lap < site.Laps; lap++)
        {
            foreach (var at in ring)
                yield return (Stop(at), at != anchor.Position);
            if (!site.ClosedSweep && lap + 1 < site.Laps && ring[^1] != anchor.Position)
                yield return (anchor.CenterStop(), false);
        }
        if (site.ClosedSweep) yield return (Stop(ring[0]), false);
    }

    // A single arrival includes the optional TP or interaction. The station owns search
    // and combat together. S also owns its landing so its pre-landing scan happens once.
    public static IEnumerable<(FarmAction Action, Waypoint Target)> Commands(Route route, int index, bool skipStation = false,
        WorldPoint? healedAt = null, SweepCircuit? circuit = null)
    {
        var p = route.Points[index];
        var commands = new List<FarmAction> { new(p.Travel == Travel.Air ? "air" : "ground") };
        var steps = Steps(route, index);
        for (int j = 0; j < steps.Length; j++)
        {
            var step = steps[j];
            if (RouteMovement.LeavesInFlight(route, index, steps, j)) continue;
            if (step.Kind is "teleport" or "ground" or "air" or "interact" or "sweep" or "hold" or "rotate" or "target") continue;
            // Filter before S takes ownership of the landing. A cooling camp still
            // owns every authored arrival, wait and departure, including a dismount.
            if (skipStation && step.Kind is "normal" or "s") continue;
            if (step.Kind == "s" && commands[^1].Kind is "dismount" or "land")
                commands.RemoveAt(commands.Count - 1);
            commands.Add(step);
        }
        // Old ordinary TP anchors can contain only the icon. In that case use the
        // locator's normal landing window at departure, never a 3 m flight-stop radius.
        if (index == 0 && p.Teleport == p.Position && string.IsNullOrEmpty(p.BossName) &&
            p.Station == null && p.Kind != WaypointKind.Interact)
            p = p with { Radius = Math.Max(24, p.Radius) };
        // The shared locator has already confirmed this landing. Keep every arrival
        // action, and the real landing coordinates even when they differ from the pin.
        if (index == 0 && healedAt.HasValue && healedAt == p.Teleport && string.IsNullOrWhiteSpace(p.BossName))
            p = p with { Teleport = null };
        var here = p with { Teleport = null, BossName = null, BossLocale = null, Travel = Travel.Ground,
            Kind = WaypointKind.Stop, Actions = null, Station = null, DirectGround = false };
        bool afterStation = false;
        foreach (var a in commands)
        {
            switch (a.Kind)
            {
                case "air" or "ground":
                    if (a.Kind == "air" && index > 0)
                    {
                        var prior = Steps(route, index - 1);
                        if (RouteMovement.LeavesInFlight(route, index - 1, prior, prior.Length - 1))
                            p = prior[^1].ApplyLift(p);
                    }
                    yield return (a, commands.Count > 1 && p.Kind == WaypointKind.Pass
                        ? p with { Kind = WaypointKind.Stop } : p);
                    break;
                case "takeoff":
                    if (afterStation) yield return (new("ground"), here);
                    afterStation = false;
                    yield return (a, here with { Kind = WaypointKind.Takeoff });
                    break;
                case "ascend" or "descend":
                    yield return (a, a.ApplyLift(here));
                    break;
                case "s":
                    yield return (a, here);
                    // The one S action owns its optional stops and return. After a
                    // stationary fight recheck the launch point before taking off.
                    afterStation = !p.Station!.HasCircuit();
                    break;
                case "normal":
                    yield return (a, here);
                    // The v92 visit ends with a measured return. An explicit
                    // centre dwell can start a fight and move the player again.
                    afterStation = circuit is not { VisitSeconds: > 0 };
                    break;
                default:
                    yield return (a, here);
                    break;
            }
        }
    }

    public static FarmAction[] Steps(Route route, int index) =>
        RouteMovement.Steps(route, index, route.Points[index].Station is { } station
            ? [new(station.SearchStep()), new(station.Combat!)] : null);
}
