namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>Pure link-game solver: at most two turns, never through an occupied cell.</summary>
public static class KiboPairSolver
{
    private static readonly (int Dx, int Dy)[] Directions = [(0, -1), (0, 1), (-1, 0), (1, 0)];

    public static int? ConnectTurns(IReadOnlyDictionary<(int Col, int Row), int> cells,
        (int Col, int Row) start, (int Col, int Row) end, (int LoX, int LoY, int HiX, int HiY) outer, int limit = 2)
    {
        if (start == end || !cells.TryGetValue(start, out int a) || !cells.TryGetValue(end, out int b) || a < 0 || b < 0 || a != b)
            return null;
        for (int allowed = 0; allowed <= limit; allowed++)
        {
            var found = Search(cells, start, end, outer, allowed);
            if (found != null) return found;
        }
        return null;
    }

    private static int? Search(IReadOnlyDictionary<(int Col, int Row), int> cells,
        (int Col, int Row) start, (int Col, int Row) end, (int LoX, int LoY, int HiX, int HiY) outer, int allowed)
    {
        var best = new Dictionary<(int X, int Y, int Dir), int>();
        var queue = new Queue<(int X, int Y, int Dir, int Turns)>();
        for (int dir = 0; dir < Directions.Length; dir++)
        {
            int nx = start.Col + Directions[dir].Dx, ny = start.Row + Directions[dir].Dy;
            if (nx < outer.LoX || nx > outer.HiX || ny < outer.LoY || ny > outer.HiY) continue;
            if (!Passable(cells, (nx, ny), end)) continue;
            best[(nx, ny, dir)] = 0; queue.Enqueue((nx, ny, dir, 0));
        }
        while (queue.Count > 0)
        {
            var (x, y, direction, turns) = queue.Dequeue();
            if ((x, y) == end) return turns;
            for (int dir = 0; dir < Directions.Length; dir++)
            {
                int nextTurns = turns + (dir == direction ? 0 : 1);
                if (nextTurns > allowed) continue;
                int nx = x + Directions[dir].Dx, ny = y + Directions[dir].Dy;
                if (nx < outer.LoX || nx > outer.HiX || ny < outer.LoY || ny > outer.HiY) continue;
                if (!Passable(cells, (nx, ny), end)) continue;
                var state = (nx, ny, dir);
                if (best.TryGetValue(state, out int known) && known <= nextTurns) continue;
                best[state] = nextTurns; queue.Enqueue((nx, ny, dir, nextTurns));
            }
        }
        return null;
    }

    private static bool Passable(IReadOnlyDictionary<(int Col, int Row), int> cells,
        (int Col, int Row) point, (int Col, int Row) target) => point == target || !cells.ContainsKey(point);

    private static int Openness(IReadOnlyDictionary<(int Col, int Row), int> cells, (int Col, int Row) p) =>
        Directions.Count(d => !cells.ContainsKey((p.Col + d.Dx, p.Row + d.Dy)));

    public static List<((int Col, int Row) First, (int Col, int Row) Second, int Turns)> FindMoves(
        IReadOnlyDictionary<(int Col, int Row), int> cells, (int LoX, int LoY, int HiX, int HiY) bounds)
    {
        var groups = new Dictionary<int, List<(int Col, int Row)>>();
        foreach (var pair in cells)
            if (pair.Value >= 0) (groups.TryGetValue(pair.Value, out var list) ? list : groups[pair.Value] = []).Add(pair.Key);
        var moves = new List<((int, int), (int, int), int)>();
        foreach (var positions in groups.Values)
        {
            positions.Sort();
            for (int i = 0; i < positions.Count; i++)
            for (int j = i + 1; j < positions.Count; j++)
                if (ConnectTurns(cells, positions[i], positions[j], bounds) is int turns)
                    moves.Add((positions[i], positions[j], turns));
        }
        return moves.OrderBy(m => m.Item3)
            .ThenByDescending(m => Openness(cells, m.Item1) + Openness(cells, m.Item2)).ToList();
    }

    public static List<((int Col, int Row) First, (int Col, int Row) Second, int Turns)> PlanAll(
        IReadOnlyDictionary<(int Col, int Row), int> cells, (int LoX, int LoY, int HiX, int HiY) bounds)
    {
        var remaining = new Dictionary<(int Col, int Row), int>(cells);
        var plan = new List<((int, int), (int, int), int)>();
        while (true)
        {
            var moves = FindMoves(remaining, bounds);
            if (moves.Count == 0) break;
            var move = moves[0];
            plan.Add(move); remaining.Remove(move.First); remaining.Remove(move.Second);
        }
        return plan;
    }

    public static Dictionary<int, int> TypeCounts(IReadOnlyDictionary<(int Col, int Row), int> cells)
    {
        var counts = new Dictionary<int, int>();
        foreach (int label in cells.Values)
            if (label >= 0) counts[label] = counts.GetValueOrDefault(label) + 1;
        return counts;
    }
}
