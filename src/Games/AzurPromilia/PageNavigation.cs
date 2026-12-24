using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum NavigationState { Waiting, Ready, Unavailable }

/// <summary>Records only the last hop taken. Each following hop is selected again from a fresh observation.</summary>
public sealed class PageNavigation(PageGraph pages, Settings settings)
{
    private readonly Dictionary<string, int> _misses = [];
    private readonly HashSet<string> _visited = [];
    private PageEdge? _last;
    private long _tryUntil;
    private int _ineffective;
    private int _menuRetries;
    private bool _stepBack;
    private bool _resetAttempted;
    public string? Goal { get; private set; }
    public bool MapKeyOnly { get; set; }

    public void Reset()
    {
        _misses.Clear();
        _visited.Clear();
        _last = null;
        _ineffective = 0;
        _menuRetries = 0;
        _stepBack = false;
        _tryUntil = 0;
        _resetAttempted = false;
        Goal = null;
    }

    public NavigationState Go(GameSession game, Scene scene, string target, RunContext run)
    {
        if (Goal != target)
        {
            Reset();
            Goal = target;
        }
        if (scene.Page == target && scene.Overlay == null)
        {
            Reset();
            return NavigationState.Ready;
        }

        bool firstVisit = _visited.Add(scene.Page);
        if (_stepBack)
        {
            _stepBack = false;
            if (scene.Page == "ap.world" && scene.Overlay == null)
            {
                game.Act(run, scene, new(InputKind.Tap, settings.Bindings["backward"], 350), 600);
                return NavigationState.Waiting;
            }
        }
        if (_last != null)
        {
            if (scene.Page == _last.From)
            {
                if (run.NowMs < _tryUntil) return NavigationState.Waiting;
                if (target == "ap.buildings" && _last.Id == "ap.openMenu" && scene.Overlay == null && _menuRetries < 2)
                {
                    _menuRetries++;
                    _stepBack = true;
                    _last = null;
                    game.Act(run, scene, new(InputKind.Tap, settings.Bindings["forward"], 350), 500);
                    return NavigationState.Waiting;
                }
                // The world HUD returns before the map shortcut works after a reward.
                // Give key-only navigation one more fresh-world attempt before changing route.
                if (!(MapKeyOnly && _last.Id == "ap.openMap" && scene.Overlay == null && _ineffective == 1))
                    _misses[_last.Id] = _misses.GetValueOrDefault(_last.Id) + 1;
                run.Log.Add("nav.alternate", _last.Id);
            }
            else if (scene.Page != _last.To)
            {
                _misses[_last.Id] = _misses.GetValueOrDefault(_last.Id) + 1;
            }
            else if (firstVisit) _ineffective = 0;
            else _misses[_last.Id] = _misses.GetValueOrDefault(_last.Id) + 1;
            _last = null;
        }

        bool Visible(PageEdge e) => e.Hit != null
            ? !(MapKeyOnly && e.Hit == "minimap") && scene.Hits.ContainsKey(e.Hit)
            : e.Binding != null && settings.Bindings.ContainsKey(e.Binding);
        var path = pages.Path(scene.Page, target, Visible, _misses);
        if (path.Length == 0 || _ineffective >= 7)
        {
            if (!_resetAttempted && scene.Page != "ap.world")
            {
                _resetAttempted = true;
                _misses.Clear();
                _ineffective = 0;
                path = pages.Path(scene.Page, "ap.world", Visible);
            }
            if (path.Length == 0 || _ineffective >= 7)
            {
                run.Status("nav.unavailable");
                return NavigationState.Unavailable;
            }
        }
        _last = path[0];
        _ineffective++;
        int settleMs = scene.Page is "ap.map" or "ap.region" or "ap.home" or "ap.buildings" or "ap.mill" or "ap.smelt" or "ap.hatch"
            || _last.To == "ap.home" ? 850 : 250;
        settleMs = Math.Max(game.MinimumSettleMs, settleMs);
        if (MapKeyOnly && _last.Id == "ap.openMap") settleMs = Math.Max(450, settleMs);
        _tryUntil = run.NowMs + (target == "ap.buildings" && _last.Id == "ap.openMenu" ? 4300 : settleMs + 1050);
        run.Status("nav.opening");
        if (_last.Hit != null) game.Click(run, scene, _last.Hit, settleMs);
        else game.Key(run, scene, _last.Binding!, settleMs);
        return NavigationState.Waiting;
    }
}
