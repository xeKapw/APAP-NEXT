using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.Farm;

public sealed class Farm : IActivity
{
    public static readonly PluginSpec Spec = new("farm", "task.farm", "1.0.0", ["routeId", "rounds", "fightSeconds", "axis", "delay", "cooldown", "dwell", "soft", "hard", "smart", "collect", "deathRetryCount"]);
    public static bool Accepts(Job job) => !string.IsNullOrWhiteSpace(job.RouteId)
        && (job.Axis == null || BattleSequence.Valid(job.Axis))
        && job.Delay is >= 180 and <= 5000 && job.Cooldown is >= 0 and <= 180 && job.Dwell is >= 0 and <= 600
        && job.Soft is >= 0 and <= 500 && job.Hard is >= 0 and <= 500 && (job.Hard == 0 || job.Hard > job.Soft)
        && job.DeathRetryCount is >= 0 and <= 2 && !job.Resume && !job.Loop && job.FightSeconds is >= 1 and <= 600;
    private readonly GameSession _game;
    private readonly Route _route;
    private readonly GroundTravel _travel;
    private readonly Job _job;
    private readonly WorldPoint[] _bosses;
    private readonly KiboSite[] _sites;
    private BossCamp? _camp;
    private Positioning? _healing;
    private WorldPoint? _healingPin;
    private long _healUntil;
    private int _heals;
    private readonly Dictionary<int, Waypoint> _circuits = new();
    private bool _logged;
    private readonly int _dwellMs;
    private long _until;
    private int _next, _missed, _revivals;
    private bool _target, _continuous;
    private WorldPoint? _hint;
    public string Label => _route.Name;
    public string MapId => _route.MapId;
    public int Count => _route.Points.Length + (_route.Loop && _route.Points.Length > 1 ? 1 : 0);

    public Farm(GameSession game, AtlasInfo atlas, Route route, Job job, KiboSite[] bosses)
    {
        _game = game;
        _job = job;
        _sites = bosses;
        _bosses = bosses.Select(s => new WorldPoint(s.X, s.Y)).ToArray();
        var path = new List<Waypoint>();
        foreach (var point in route.Points)
        {
            if (point.Station is not { Sweep: { Length: > 0 } sweep } station)
            {
                path.Add(point);
                continue;
            }
            path.Add(point with { Station = null });
            _circuits[path.Count-1] = point;
            for (int lap = 0; lap < station.Laps; lap++)
            {
                foreach (var p in sweep)
                {
                    _circuits[path.Count] = point;
                    path.Add(new Waypoint(p.X,p.Y,WaypointKind.Pass,Layer:point.Layer));
                }
                _circuits[path.Count] = point;
                path.Add(point with { Teleport = null, Station = lap+1 == station.Laps ? station : null });
            }
        }
        route = route with { Points = path.ToArray() };
        if (!job.Collect) route = route with { Points = route.Points.Select(p => p.Kind == WaypointKind.Interact
            ? p with { Kind = WaypointKind.Stop, Interaction = "" } : p).ToArray() };
        _route = route;
        _travel = new(game, atlas, route);
        _dwellMs = job.Dwell * 1000;
        game.EnableBattleWatch(_route.HealingPin(null) == null ? job with { DeathRetryCount = 0 } : job, _bosses);
    }

    public void Reset()
    {
        _game.Reset();
        _travel.Reobserve();
        _until = 0;
        _continuous = _target = false;
        if (_camp != null) _camp.Turns = 0;
        _healing?.Reset(_healUntil == 0 ? _healingPin : null, _healingPin, requireTeleport: true);
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!_logged)
        {
            run.Log.Add("farm.begin", $"{_route.Name} · smart={_job.Smart} · soft={_job.Soft} · hard={_job.Hard} · dwell={_job.Dwell} · collect={_job.Collect}");
            if (_job.DeathRetryCount > 0 && _route.HealingPin(null) == null) run.Log.Add("farm.noHealingPin");
            _logged = true;
        }
        if (_healing != null) return await HealAsync(frame, run, cancel).ConfigureAwait(false);
        int index = _next % _route.Points.Length;
        var point = _route.Points[index];
        var anchor = _circuits.GetValueOrDefault(index) ?? point;
        if (!_target)
        {
            BindStation(run, anchor, index);
            var previous = _next == 0 ? null : _route.Points[(_next - 1) % _route.Points.Length];
            int layer = _route.Points[0].Layer;
            if (!Route.GroundLeg(previous, point, layer) && !Route.LevelFlightLeg(previous, point, layer))
                return run.Unavailable("nav.gap");
            var local = _camp is { Reached: true, Waiting: true } ? _camp.ReturnPoint() : null;
            run.Update(run.Live with { Target = local?.Position ?? point.Position, WaitUntilMs = 0,
                Status = local == null ? "farm.travel" : "farm.returnSite" });
            _travel.Target(index, _hint, _continuous, _next + 1 == Count, local);
            _target = true;
        }
        int soft = anchor.Station?.Soft ?? _job.Soft;
        int hard = anchor.Station?.Hard ?? _job.Hard;
        int dwell = anchor.Station?.Seconds * 1000 ?? _dwellMs;
        Arrival arrival;
        if (_until != 0)
        {
            int before = _game.Discontinuity;
            var scene = await _game.ObserveAsync(frame, run, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (BattleResult(run) is { } result) return result;
            if (_game.BlockedReason is { } blocked) return run.Unavailable(blocked);
            if (_game.Discontinuity != before && _camp == null)
            {
                _travel.Reobserve();
                _target = false;
                _continuous = false;
                _until = 0;
                return StepResult.Continue;
            }
            if (scene is not { Page: "ap.world", Overlay: null } || frame == null) return StepResult.Continue;
            // Keep the special-target and party checks above active between stationary position samples.
            if (_camp is { Waiting: true } idle && !_game.BossInView && run.NowMs < idle.NextProbe &&
                !idle.Expired(run.NowMs)) return StepResult.Continue;
            if (_camp != null || soft > 0 || hard > 0 || anchor.Station?.Inner != null || anchor.Station?.Outer != null)
            {
                var distance = _game.MeasureFence(frame, scene, anchor.Position, run, cancel);
                if (distance is {} meters && run.Live.Pose is {} pos && FarmStation.Outside(anchor.Station?.Outer,hard,anchor.Position,pos))
                {
                    run.Release();
                    run.Status("farm.boundary");
                    run.Log.Add("farm.boundary", meters.ToString("F1"));
                    return StepResult.Review;
                }
                if (_camp is { } camp && camp.Expired(run.NowMs) && !_game.BossInView)
                {
                    run.Log.Add("farm.noRespawn", camp.Subject);
                    return FinishCamp(run);
                }
                if (distance is {} offset && run.Live.Pose is {} here && FarmStation.Outside(anchor.Station?.Inner,soft,anchor.Position,here))
                {
                    run.Log.Add("farm.back", offset.ToString("F1"));
                    _until = 0;
                    _target = _continuous = false;
                    _travel.Reobserve();
                    return StepResult.Continue;
                }
                if (_camp is { } visit)
                {
                    if (visit.Waiting && _game.BossInView)
                    {
                        visit.Due = 0;
                        visit.Turns = 0;
                        _until = run.NowMs + dwell;
                        run.Update(run.Live with { WaitUntilMs = 0 });
                        run.Log.Add("farm.respawned", visit.Subject);
                    }
                    if (!visit.Waiting && run.NowMs >= _until) return FinishCamp(run);
                    run.Status(visit.Waiting ? run.NowMs < visit.Due ? "farm.respawn" : "farm.probe" : "farm.waiting");
                    if (run.NowMs >= visit.NextProbe)
                    {
                        bool probe = visit.Waiting ? run.NowMs >= visit.Due : _game.BossInView;
                        if ((visit.Waiting || probe) && distance.HasValue && run.Live.Pose is { } measured &&
                            visit.Area.AtBoss(anchor.Position, measured, visit.Site, _bosses))
                            _game.ProbeBoss(frame, scene, run, measured, ref visit.Turns, probe, cancel);
                        visit.NextProbe = run.NowMs + (probe ? 1200 : 450);
                    }
                    if (visit.Waiting) return StepResult.Continue;
                }
            }
            if (run.NowMs < _until) return StepResult.Continue;
            arrival = Arrival.Confirmed;
            _until = 0;
        }
        else
        {
            arrival = await _travel.AdvanceAsync(frame, run, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (BattleResult(run) is { } result) return result;
            if (arrival == Arrival.Approaching && run.Live.Pose is {} location &&
                (_camp is { Reached: true } || point.Kind == WaypointKind.Pass && _circuits.ContainsKey(index)) &&
                FarmStation.Outside(anchor.Station!.Outer,hard,anchor.Position,location))
            {
                run.Release();
                run.Log.Add("farm.boundary", location.DistanceTo(anchor.Position).ToString("F1"));
                run.Status("farm.boundary");
                return StepResult.Review;
            }
            if (arrival == Arrival.Confirmed && _camp is { } visit)
            {
                if (!visit.Reached && point.Kind == WaypointKind.Stop)
                {
                    visit.Reached = true;
                    if (visit.Done(Today(run, visit))) return FinishCamp(run);
                    _game.WatchStation(anchor, visit.Site, visit.ObserveAfter);
                }
                if (visit.Reached && visit.Waiting) return WaitForBoss(run, visit);
            }
            if (arrival == Arrival.Confirmed && (!_circuits.ContainsKey(index) || point.Station != null) && dwell > 0 && point.Kind == WaypointKind.Stop && point.Travel == Travel.Ground)
            {
                run.Release();
                run.Status("farm.waiting");
                run.Log.Add("farm.waiting", $"#{index+1} · {dwell/1000}s · {soft}/{hard}m");
                _until = run.NowMs + dwell;
                return StepResult.Continue;
            }
        }
        cancel.ThrowIfCancellationRequested();
        return AdvancePoint(run, arrival);
    }

    private StepResult AdvancePoint(RunContext run, Arrival arrival, bool finishCamp = false)
    {
        if (arrival == Arrival.Approaching) return StepResult.Continue;
        if (arrival == Arrival.Unavailable) return StepResult.Unavailable;
        _continuous = arrival == Arrival.Confirmed && !finishCamp;
        if (!finishCamp) run.Log.Add(_continuous ? "farm.point" : "patrol.skipped", (_next+1).ToString());
        _hint = arrival == Arrival.Confirmed ? run.Live.Pose : null;
        if (arrival == Arrival.Skip) _missed++;
        if (_camp != null && _next >= _camp.End) _camp = null;
        _target = false;
        run.Update(run.Live with { GoalIndex = ++_next, Target = null, Prediction = null, Rejoin = null, WaitUntilMs = 0 });
        if (_next < Count) return StepResult.Continue;
        if (_missed == Count) return StepResult.Unavailable;
        return _missed > 0 ? StepResult.Partial : StepResult.Done;
    }

    private StepResult? BattleResult(RunContext run)
    {
        if (_game.SpecialSeen) return StepResult.Review;
        if (_game.BattleError is { } failure) return run.Unavailable(failure);
        if (_game.Revivals == _revivals)
        {
            if (_game.FallenParty != 0 && _healing == null && _route.HealingPin(run.Live.Pose ?? _hint) is { } pin)
            {
                if (_revivals + _heals >= 3) return run.Unavailable("farm.deathLimit");
                run.Release();
                _healingPin = pin;
                _healing = new(_game);
                _healing.Reset(pin, requireTeleport: true);
                _healUntil = 0;
                _game.WatchStation(_route.Points[0], null);
                run.Update(run.Live with { Status = "farm.healing", Target = pin, Prediction = null, Rejoin = null,
                    WaitUntilMs = 0 });
                run.Log.Add("farm.partialDeath", $"({pin.X:F1}, {pin.Y:F1})");
                return StepResult.Continue;
            }
            if (_game.TakeDefeat() is { } site && _camp is { } camp && camp.Site == site)
                return RecordKill(run, camp);
            return null;
        }
        _revivals = _game.Revivals;
        if (_revivals + _heals > 3) return run.Unavailable("farm.deathLimit");
        return RetryRoute(run);
    }

    private async ValueTask<StepResult> HealAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        var position = _healing!;
        var scene = await _game.ObserveAsync(frame, run, cancel, acceptTeleport: position.AwaitingDetail,
            seekMap: position.InMap, inTransit: position.InTransit(run.NowMs)).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        if (BattleResult(run) is { } result) return result;
        if (_game.BlockedReason is { } blocked) return run.Unavailable(blocked);
        if (scene == null || frame == null) return StepResult.Continue;
        var state = position.Observe(frame, scene, run, cancel);
        if (state == LocationState.Unavailable) return run.Unavailable("farm.healFailed");
        if (state != LocationState.Measured || !_game.IsCurrent(frame)) return StepResult.Continue;
        if (_game.Healed(frame, scene))
        {
            _heals++;
            run.Log.Add("farm.healed");
            return RetryRoute(run);
        }
        run.Status("farm.checkHealing");
        if (_healUntil == 0) _healUntil = run.NowMs + 14000;
        return run.NowMs >= _healUntil ? run.Unavailable("farm.healFailed") : StepResult.Continue;
    }

    private StepResult RetryRoute(RunContext run)
    {
        _healing = null;
        _healingPin = null;
        _healUntil = 0;
        bool restart = _route.Points[0].Teleport.HasValue;
        if (restart)
        {
            _next = _missed = 0;
            _camp = null;
        }
        else if (_camp != null) _camp.Turns = 0;
        _hint = null;
        _until = 0;
        _continuous = _target = false;
        _travel.Reobserve();
        run.Update(run.Live with { GoalIndex = _next, Target = null, Prediction = null, Rejoin = null });
        run.Log.Add(restart ? "farm.retryStart" : "farm.retryPoint", $"{_revivals + _heals}/3 · #{_next + 1}");
        return StepResult.Continue;
    }

    private static int Today(RunContext run, BossCamp camp) =>
        run.Journal.Completions(camp.Subject, DateOnly.FromDateTime(DateTime.Now)).Count;

    private void BindStation(RunContext run, Waypoint anchor, int index)
    {
        if (!ReferenceEquals(_camp?.Anchor, anchor) && anchor.Station is { } area)
        {
            if (area.ResolveBoss(anchor.Position, _bosses) is { } site)
            {
                var entry = _sites[Array.IndexOf(_bosses, site)];
                int end = index;
                while (_next < _route.Points.Length && _circuits.TryGetValue(end + 1, out var next) &&
                       ReferenceEquals(anchor, next)) end++;
                _camp = new(anchor, site, $"farm/{MapId}/{entry.Id}", _next == index ? end : _next);
                var now = DateTimeOffset.Now;
                var prior = run.Journal.Completions(_camp.Subject, DateOnly.FromDateTime(now.LocalDateTime));
                _camp.ResumeWait(run.NowMs, now.ToUnixTimeMilliseconds() - prior.LastMs);
                run.Log.Add("farm.boundBoss", $"#{index + 1} · {entry.Label} · {site.DistanceTo(anchor.Position):F1} m · {prior.Count}");
            }
            else run.Log.Add(area.Mode == "boss" ? "farm.noBoss" : "farm.ordinary", $"#{index + 1}");
        }
        _game.WatchStation(anchor, _camp is { } camp && !camp.Done(Today(run, camp)) ? camp.Site : null,
            _camp?.ObserveAfter ?? 0);
    }

    private StepResult RecordKill(RunContext run, BossCamp camp)
    {
        var now = DateTimeOffset.Now;
        int today = run.Journal.Complete(run.Id, _next, camp.Subject, now);
        camp.Kills++;
        run.Update(run.Live with { CompletedActions = run.Live.CompletedActions + 1 });
        run.Log.Add("farm.bossKill", $"{camp.Subject} · {camp.Kills}/{camp.Area.BossCampKills} · {today}");
        camp.ResumeWait(run.NowMs, 0);
        _game.WatchStation(camp.Anchor, camp.Done(today) ? null : camp.Site, camp.ObserveAfter);
        if (!camp.Reached) return StepResult.Continue;
        if (camp.Done(today)) return FinishCamp(run);
        if (run.Live.Pose is { } here && (here.DistanceTo(camp.Site) > 8 || camp.OutsideSoft(here)))
        {
            _until = 0;
            _hint = here;
            _continuous = _target = false;
            return StepResult.Continue;
        }
        return WaitForBoss(run, camp);
    }

    private StepResult WaitForBoss(RunContext run, BossCamp camp)
    {
        run.Release();
        _until = camp.Due + 10000;
        run.Update(run.Live with { Status = "farm.respawn", WaitUntilMs = camp.Due, Target = camp.Site,
            Prediction = null, Rejoin = null });
        run.Log.Add("farm.respawn", $"{camp.Subject} · {Math.Max(0, camp.Due - run.NowMs) / 1000d:F1} s");
        return StepResult.Continue;
    }

    private StepResult FinishCamp(RunContext run)
    {
        var camp = _camp!;
        run.Release();
        int today = Today(run, camp);
        if (camp.Done(today))
            run.Log.Add(camp.DailyFull(today) ? "farm.dailyFull" : "farm.campDone", $"{camp.Subject} · {today}");
        _until = 0;
        _next = camp.End;
        _travel.Reobserve();
        return AdvancePoint(run, Arrival.Confirmed, finishCamp: true);
    }

    public void Dispose() => _game.Dispose();
}
