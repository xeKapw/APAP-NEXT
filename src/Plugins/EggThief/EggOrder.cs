using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.EggThief;

internal static class EggOrder
{
    // Ranking weights only. Do not add these estimates to timeouts or to the displayed flight time.
    public static double TransferCost(AtlasInfo atlas, WorldPoint? from, WorldPoint? pin, WorldPoint nest) =>
        from is { } start && pin is { } target
            ? atlas.DistanceMeters(start, target) / 95 + atlas.DistanceMeters(start, nest) / 180 : 0;

    // Last row contains the cost of starting independently. Compare marginal travel cost,
    // so an expensive climb required at every visit cannot push a nearby nest to the end.
    public static (int From, int To)[] Order(double[,] costs, double[] baseline, bool located = false)
    {
        int n = costs.GetLength(1);
        double best = double.PositiveInfinity;
        (int, int)[] order = [];
        // With a fresh origin, choose a first stop in the closest cluster even if
        // starting at the far end could save a little time over the whole tour.
        double limit = located && n > 0
            ? Enumerable.Range(0, n).Min(j => costs[n, j] - baseline[j]) + 1.5 : double.PositiveInfinity;
        for (int first = 0; first < n; first++)
        {
            if (costs[n, first] - baseline[first] > limit) continue;
            var used = new bool[n];
            var path = new (int, int)[n];
            double total = 0;
            int from = n;
            for (int step = 0; step < n; step++)
            {
                int next = first;
                if (step > 0)
                {
                    double min = double.PositiveInfinity;
                    for (int j = 0; j < n; j++)
                    {
                        if (used[j]) continue;
                        double extra = costs[from, j] - baseline[j];
                        if (extra < min) (next, min) = (j, extra);
                    }
                }
                used[next] = true;
                total += costs[from, next];
                path[step] = (from, next);
                from = next;
            }
            if (total < best) (best, order) = (total, path);
        }
        return order;
    }
}
