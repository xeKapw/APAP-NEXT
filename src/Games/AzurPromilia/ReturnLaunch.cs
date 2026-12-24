using Apap.Core;

namespace Apap.Games.AzurPromilia;

// All decisions are local to one observed return. Repeat the check after walking and braking.
internal sealed class ReturnLaunch(FlightTerrain terrain, GroundPlanner planner, FlightSpeed speed,
    WorldPoint anchor, double target, long now)
{
    internal const int MaxDistance = 80;
    private const int WalkRadius = 20;

    internal string? Check(WorldPoint here, out FlightTerrain.Pad? surface)
    {
        surface = null;
        double distance = terrain.Distance(here, anchor);
        if (distance > MaxDistance) return "tooFar";
        if (terrain.Landing(terrain.CellAt(here)) is not { } pad) return "noPad";
        double launch = pad.Height + Altitude.TakeoffHeight;
        if (launch > target) return "launchHeight";
        double hold = Altitude.Hold(speed, target - launch, now);
        if (!double.IsFinite(hold) || Math.Abs(hold) > 15) return "liftBudget";
        if (!planner.Clear(here, anchor)) return "fence";
        if (distance > 3 && !terrain.Approach(here, anchor, hold == 0 ? launch : target)) return "approach";
        surface = pad;
        return null;
    }

    internal WorldPoint? Nearby(WorldPoint here, CancellationToken token)
    {
        var center = terrain.CellAt(here);
        // A neighbouring pad may be on the far side of a wall or cliff.
        foreach (var offset in Offsets)
        {
            token.ThrowIfCancellationRequested();
            var cell = center + offset;
            var p = terrain.World(cell.X, cell.Z);
            if (terrain.Distance(here, p) is <= 1 or > WalkRadius || !planner.Clear(here, p) ||
                Check(p, out _) != null || !terrain.Walk(here, p)) continue;
            return p;
        }
        return null;
    }

    private static readonly Cell[] Offsets = (from x in Enumerable.Range(-WalkRadius, 2 * WalkRadius + 1)
                                              from z in Enumerable.Range(-WalkRadius, 2 * WalkRadius + 1)
                                              orderby x * x + z * z
                                              select new Cell(x, z)).ToArray();

    // Sample only on manual review. Merge adjacent 2 m squares into rows for both maps.
    internal WorldPoint[] Areas()
    {
        var a = terrain.CellAt(anchor);
        List<WorldPoint> rows = [];
        int edge = a.X + MaxDistance;
        for (int z = a.Z - MaxDistance; z <= a.Z + MaxDistance; z += 2)
        {
            int? start = null;
            for (int x = a.X - MaxDistance; x <= edge + 2; x += 2)
            {
                if (x <= edge && Check(terrain.World(x, z), out _) == null)
                {
                    start ??= x;
                    continue;
                }
                if (start is not int left) continue;
                rows.Add(terrain.World(left - 1, z + 1));
                rows.Add(terrain.World(x - 1, z - 1));
                start = null;
            }
        }
        return [.. rows];
    }
}
