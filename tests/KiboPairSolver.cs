using Apap.Games.AzurPromilia.Minigames;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static Dictionary<(int Col, int Row), int> KiboBoard(params string[] rows)
    {
        var cells = new Dictionary<(int Col, int Row), int>();
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
                if (rows[y][x] != '.') cells[(x, y)] = rows[y][x] - '0';
        return cells;
    }

    private static (int LoX, int LoY, int HiX, int HiY) KiboOuter(
        Dictionary<(int Col, int Row), int> cells, int padding)
    {
        int minX = cells.Keys.Min(p => p.Col), minY = cells.Keys.Min(p => p.Row);
        int maxX = cells.Keys.Max(p => p.Col), maxY = cells.Keys.Max(p => p.Row);
        return (minX - padding, minY - padding, maxX + padding, maxY + padding);
    }

    private static void KiboPairSolverChecks()
    {
        var line = KiboBoard("11");
        Check(KiboPairSolver.ConnectTurns(line, (0, 0), (1, 0), (0, 0, 1, 0)) == 0, "kibo straight line");
        var unknown = new Dictionary<(int, int), int> { [(0, 0)] = -1, [(1, 0)] = -1 };
        Check(KiboPairSolver.ConnectTurns(unknown, (0, 0), (1, 0), (0, 0, 1, 0)) == null, "kibo unknown is not a pair");

        var blocked = KiboBoard("121");
        Check(KiboPairSolver.ConnectTurns(blocked, (0, 0), (2, 0), KiboOuter(blocked, 0)) == null, "kibo blocked straight");
        Check(KiboPairSolver.ConnectTurns(blocked, (0, 0), (2, 0), KiboOuter(blocked, 1)) == 2, "kibo outer ring turns");
        var bent = KiboBoard("1.", ".1");
        Check(KiboPairSolver.ConnectTurns(bent, (0, 0), (1, 1), KiboOuter(bent, 0)) == 1, "kibo one turn");
        var above = KiboBoard("...", "121");
        Check(KiboPairSolver.ConnectTurns(above, (0, 1), (2, 1), (0, 0, 2, 1)) == 2, "kibo two turns");
        var enclosed = KiboBoard("2222", "2122", "2222", "2221");
        Check(KiboPairSolver.ConnectTurns(enclosed, (1, 1), (3, 3), (0, 0, 3, 3)) == null, "kibo enclosed pair");
        var one = KiboBoard("1");
        Check(KiboPairSolver.ConnectTurns(one, (0, 0), (0, 0), KiboOuter(one, 0)) == null, "kibo same cell");
        var different = KiboBoard("12");
        Check(KiboPairSolver.ConnectTurns(different, (0, 0), (1, 0), KiboOuter(different, 0)) == null, "kibo different labels");
        var blockedUnknown = new Dictionary<(int, int), int> { [(0, 0)] = 1, [(1, 0)] = -1, [(2, 0)] = 1 };
        Check(KiboPairSolver.ConnectTurns(blockedUnknown, (0, 0), (2, 0), KiboOuter(blockedUnknown, 0)) == null, "kibo unknown blocks");
        Check(KiboPairSolver.ConnectTurns(blockedUnknown, (0, 0), (2, 0), KiboOuter(blockedUnknown, 1)) == 2, "kibo unknown rings");

        var moves = KiboPairSolver.FindMoves(KiboBoard("111", "222", "333"), (0, 0, 2, 2));
        Check(moves.Count > 0 && moves[0].Turns == moves.Min(m => m.Turns), "kibo prefers fewer turns");
        Check(KiboPairSolver.FindMoves(unknown, (0, 0, 1, 0)).Count == 0, "kibo unknown never pairs");
        Check(KiboPairSolver.TypeCounts(KiboBoard("112", "1.2")).OrderBy(p => p.Key)
            .SequenceEqual([new KeyValuePair<int, int>(1, 3), new KeyValuePair<int, int>(2, 2)]), "kibo type counts");

        var planned = KiboPairSolver.PlanAll(KiboBoard("11", "22"), (0, 0, 1, 1));
        Check(planned.Count == 2, "kibo plan all");
        var remaining = KiboBoard("1122");
        var partial = KiboPairSolver.PlanAll(remaining, (0, 0, 3, 0));
        Check(partial.Count == 2, "kibo plan runs to empty board");
    }
}
