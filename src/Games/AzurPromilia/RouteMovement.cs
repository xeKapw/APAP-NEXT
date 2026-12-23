namespace Apap.Games.AzurPromilia;

// Arrival belongs to the incoming leg. Only a task can insert a visit before departure.
public static partial class RouteMovement
{
    internal static FarmAction Lift(double seconds, AltitudeMode mode) =>
        new(seconds > 0 ? "ascend" : "descend", Math.Abs(seconds), mode);

    // A moving hold belongs to the departing leg. Check the expanded order so a
    // descent before landing or a visit cannot silently move to after the visit.
    internal static bool LeavesInFlight(Route route, int index, FarmAction[] steps, int action) =>
        action == steps.Length - 1 && action >= 0 &&
        steps[action] is { Kind: "ascend" or "descend", Mode: AltitudeMode.Smooth } &&
        index + 1 < route.Points.Length && route.Points[index + 1].Travel == Travel.Air;

    internal static FarmAction[] Authored(Waypoint p)
    {
        List<FarmAction> actions = [];
        if (p.Kind == WaypointKind.Takeoff) actions.Add(new("takeoff"));
        if (p.AltitudeSeconds != 0) actions.Add(Lift(p.AltitudeSeconds, p.AltitudeMode) with
            { HoldMeters = p.HoldMeters is double amount ? Math.Abs(amount) : null });
        if (p.Kind == WaypointKind.Land) actions.Add(new("land"));
        return [.. actions];
    }

    internal static FarmAction[] Steps(Route route, int index, FarmAction[]? visit = null)
    {
        var point = route.Points[index];
        var next = index + 1 < route.Points.Length ? route.Points[index + 1] : route.Loop ? route.Points[0] : null;
        var incoming = point.Travel == Travel.Air;
        var outgoing = next?.Travel == Travel.Air;
        var actions = point.Actions ?? Authored(point);
        var touchdown = Array.FindIndex(actions, a => a.Kind is "land" or "dismount");
        if (touchdown < 0 && incoming && visit != null)
            while (touchdown + 1 < actions.Length && actions[touchdown + 1].Kind == "descend") touchdown++;
        var steps = new List<FarmAction>();
        if (index == 0 && point.Teleport != null) steps.Add(new("teleport"));
        else if (index > 0) steps.Add(new(incoming ? "air" : "ground"));
        bool target = point.Vertical != null || point.Altitude != null;
        if (target && index > 0) steps.Add(new("target"));
        if (point.Kind == WaypointKind.Interact) steps.Add(new("interact"));
        bool airborne = incoming;
        void Append(FarmAction action)
        {
            if (action.Kind == "takeoff")
            {
                if (airborne) return;
                airborne = true;
                steps.Add(action);
                if (index == 0 && target) steps.Add(new("target"));
                return;
            }
            if (action.Kind is "land" or "dismount")
            {
                if (steps.LastOrDefault()?.Kind is "land" or "dismount") return;
                airborne = false;
            }
            steps.Add(action);
        }

        for (int i = 0; i <= touchdown; i++) Append(actions[i]);
        if (visit != null)
        {
            if (airborne) Append(new("dismount", Automatic: true));
            steps.AddRange(visit);
        }
        if (point.DwellSeconds > 0) steps.Add(new("wait", point.DwellSeconds));
        for (int i = touchdown + 1; i < actions.Length; i++)
        {
            if (outgoing && !airborne && actions[i].Kind is "ascend" or "descend")
                Append(new("takeoff", Automatic: true));
            Append(actions[i]);
        }
        if (outgoing && !airborne) Append(new("takeoff", Automatic: true));
        if (next?.Travel == Travel.Ground && airborne) Append(new("dismount", Automatic: true));
        return [.. steps];
    }
}
