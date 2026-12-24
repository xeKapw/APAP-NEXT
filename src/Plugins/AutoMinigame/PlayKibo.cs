using System.Text.RegularExpressions;
using Apap.Core;
using Apap.Games.AzurPromilia.Minigames;

namespace Apap.Plugins.AutoMinigame;

public sealed partial class AutoMinigameTask
{
    private List<((int Col, int Row) First, (int Col, int Row) Second, int Turns)> _kiboPlan = [];
    private Dictionary<(int Col, int Row), int> _kiboExpected = [];
    private Dictionary<(int Col, int Row), int>? _kiboResetFrom;
    private string _kiboSignature = "";
    private long _kiboStableSince, _lastKiboClick, _kiboMissingSince;
    private long _kiboNextInput, _kiboResetDeadline;
    private int _kiboResets, _kiboAttempts;

    private async ValueTask<StepResult> PlayKiboAsync(Frame frame, RunContext run, CancellationToken cancel)
    {
        long now = run.NowMs;
        // ok-ap 原任务每帧都重新确认「重置按钮（在局标志）」，且盘面必须有底板；
        // 结算画面/其它白色 UI 不再被 ReadByCards 兜底误读成一副牌。
        var button = game.Minigames.Kibo.ResetButton(frame);
        var board = button == null ? null : game.Minigames.Kibo.Read(frame);
        if (button == null || board == null || board.Panel == null || board.Count == 0)
        {
            _kiboPlan.Clear(); _kiboExpected.Clear(); _kiboSignature = "";
            _kiboStableSince = 0; _kiboAttempts = 0;
            if (_kiboResetFrom != null)
            {
                // 重开确认期间看不到新盘面：原实现等待 10 秒后停止，不把它当作任务完成。
                if (now >= _kiboResetDeadline)
                {
                    _kiboResetFrom = null;
                    return run.Unavailable("minigame.kiboResetUnconfirmed");
                }
                return StepResult.Continue;
            }
            _kiboMissingSince = _kiboMissingSince == 0 ? now : _kiboMissingSince;
            return now - _kiboMissingSince >= 1500 ? StepResult.Done : StepResult.Continue;
        }
        _kiboMissingSince = 0;

        string signature = Signature(board);
        if (signature != _kiboSignature)
        {
            _kiboSignature = signature; _kiboStableSince = now;
            return StepResult.Continue;
        }
        if (now - _kiboStableSince < 80) return StepResult.Continue;

        var cells = board.Cells;
        var counts = KiboPairSolver.TypeCounts(cells);
        int unknown = board.UnknownCount;
        bool complete = counts.Count > 0 && unknown == 0 && counts.Values.All(n => n % 2 == 0);

        if (_kiboResetFrom is { } before)
        {
            // 一两张标签改变也可能只是悬停或动画；未确认新局前不再发重置。
            if (!complete || board.Count <= before.Count || now - _kiboStableSince < 350 ||
                !await KiboRemainingMatchesAsync(frame, board.Count, cancel).ConfigureAwait(false))
                return StepResult.Continue;
            _kiboResetFrom = null;
            _kiboPlan.Clear();
        }

        if (now < _kiboNextInput) return StepResult.Continue;

        if (board.Count % 2 == 1 || unknown > board.Count * 0.35)
        {
            return now - _kiboStableSince >= 3000
                ? run.Unavailable("minigame.kiboIncomplete")
                : StepResult.Continue;
        }

        // 计划只保留格号。两张都消失才推进；挪牌或重排后用本帧重新求解。
        if (_kiboPlan.Count > 0 && !SameCells(cells, _kiboExpected))
        {
            var first = _kiboPlan[0];
            var without = _kiboExpected.Where(p => p.Key != first.First && p.Key != first.Second)
                .ToDictionary(p => p.Key, p => p.Value);
            if (SameCells(cells, without)) _kiboPlan.RemoveAt(0);
            else _kiboPlan.Clear();
            _kiboAttempts = 0;
        }
        var bounds = board.Bounds();
        if (_kiboPlan.Count == 0)
        {
            _kiboPlan = KiboPairSolver.PlanAll(cells, bounds);
            _kiboAttempts = 0;
        }
        _kiboExpected = new(cells);

        Pixel point;
        if (_kiboPlan.Count > 0)
        {
            var move = _kiboPlan[0];
            if (KiboPairSolver.ConnectTurns(cells, move.First, move.Second, bounds) == null)
            {
                _kiboPlan.Clear();
                return StepResult.Continue;
            }
            if (_kiboAttempts >= 8) return run.Unavailable("minigame.kiboStale");
            var target = board.Selected == move.First ? move.Second : move.First;
            if (!board.Boxes.TryGetValue(target, out var box)) return StepResult.Continue;
            point = new Pixel((int)Math.Round(box.Center.X * frame.Width / 1920d),
                (int)Math.Round(box.Center.Y * frame.Height / (double)Math.Max(1, board.ReferenceHeight)));
        }
        else
        {
            // 先等游戏自行重排。未知图案、奇数张或仍有合法走法的棋盘都不能丢弃。
            if (now - _kiboStableSince < 2400) return StepResult.Continue;
            if (!complete || board.Selected != null || _kiboResets >= 5)
                return run.Unavailable("minigame.kiboNoMoves");
            if (!await KiboTextConfirmAsync(frame, cancel).ConfigureAwait(false) ||
                !await KiboRemainingMatchesAsync(frame, board.Count, cancel).ConfigureAwait(false))
                return run.Unavailable("minigame.kiboNoMoves");
            point = button.Value;
        }

        if (_kiboPlan.Count == 0)
        {
            // 提交前先记下待核对：若设备抛错或立刻失焦，下次进来也不会重复提交重置。
            _kiboResetFrom = new Dictionary<(int Col, int Row), int>(cells);
            _kiboResetDeadline = run.NowMs + 10_000;
        }
        run.Send(new InputAction(InputKind.Click, From: point));
        if (_kiboPlan.Count > 0)
        {
            _kiboAttempts++;
            _kiboNextInput = run.NowMs + (board.Selected is { } selected &&
                (selected == _kiboPlan[0].First || selected == _kiboPlan[0].Second) ? 350 : 200);
        }
        else
        {
            _kiboResets++;
            run.Status("minigame.kibo.reset");
            _kiboPlan.Clear(); _kiboExpected.Clear(); _kiboSignature = "";
            _kiboStableSince = 0;
        }
        return StepResult.Continue;
    }

    private static string Signature(KiboBoard board) =>
        string.Join(",", board.Cells.OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Value}")) +
        $"/{board.Selected}/" +
        string.Join(",", board.Boxes.OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Value.X},{p.Value.Y},{p.Value.Width},{p.Value.Height}")) +
        $"/{board.ReferenceHeight}";

    private async ValueTask<bool> KiboTextConfirmAsync(Frame frame, CancellationToken cancel)
    {
        var rules = game.Minigames.KiboText;
        if (rules == null) return true;
        if (await KiboZoneMatchesAsync(frame, rules.Title, cancel).ConfigureAwait(false)) return true;
        return await KiboZoneMatchesAsync(frame, rules.Remaining, cancel).ConfigureAwait(false);
    }

    private async ValueTask<bool> KiboZoneMatchesAsync(Frame frame, KiboTextRules.Zone? zone, CancellationToken cancel)
    {
        if (zone?.Regex == null) return false;
        var hits = await game.ReadHudText(frame, KiboZone(zone, frame), game.Settings.GameLocale, cancel)
            .ConfigureAwait(false);
        foreach (var hit in hits)
            if (zone.Regex.IsMatch(TextMatch.Compact(hit.Text))) return true;
        return false;
    }

    private async ValueTask<bool> KiboRemainingMatchesAsync(Frame frame, int count, CancellationToken cancel)
    {
        var zone = game.Minigames.KiboText?.Count;
        if (zone == null) return true;
        var hits = await game.ReadHudText(frame, KiboZone(zone, frame), game.Settings.GameLocale, cancel)
            .ConfigureAwait(false);
        foreach (var hit in hits)
            foreach (Match digits in Regex.Matches(hit.Text, "[0-9]+"))
                if (int.TryParse(digits.Value, out int value) && value == count) return true;
        return false;
    }

    private static PixelRect KiboZone(KiboTextRules.Zone zone, Frame frame)
    {
        int x = (int)Math.Round(zone.X * frame.Width), y = (int)Math.Round(zone.Y * frame.Height);
        int right = (int)Math.Round(zone.ToX * frame.Width), bottom = (int)Math.Round(zone.ToY * frame.Height);
        return new PixelRect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
    }

    private void ResetKibo()
    {
        _kiboPlan.Clear(); _kiboExpected.Clear(); _kiboResetFrom = null; _kiboSignature = "";
        _kiboStableSince = _lastKiboClick = _kiboMissingSince = 0;
        _kiboNextInput = _kiboResetDeadline = 0;
        _kiboResets = 0; _kiboAttempts = 0;
    }
}
