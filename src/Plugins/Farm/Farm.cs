using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Base;

namespace Apap.Plugins.Farm;

public sealed class Farm : IActivity
{
    public static readonly PluginSpec Spec = new("farm", "task.farm", "1.0.0", ["routeId", "rounds", "fightSeconds", "axis", "delay", "cooldown", "dwell", "soft", "hard", "smart", "collect", "deathRetryCount", "farmSettings"]);
    public static bool Accepts(Job job) => BattlePlan.Valid(job.FarmSettings) && !string.IsNullOrWhiteSpace(job.RouteId)
        && (job.Axis == null || BattleSequence.Valid(job.Axis))
        && job.Delay is >= 180 and <= 5000 && job.Cooldown is >= 0 and <= 180 && job.Dwell is >= 0 and <= 600
        && job.Soft is >= 0 and <= 500 && job.Hard is >= 0 and <= 500 && (job.Hard == 0 || job.Hard > job.Soft)
        && job.DeathRetryCount is >= 0 and <= 2 && !job.Resume && !job.Loop && job.FightSeconds is >= 1 and <= 600;
    private readonly GameSession _game;
    private readonly Route _route;
    private readonly GroundTravel _travel;
    private readonly Job _job;
    private readonly FarmStation _defaults;
    private readonly WorldPoint[] _bosses;
    private readonly KiboSite[] _sites;
    private BossCamp? _camp;
    private Positioning? _healing;
    private int _heals;
    private readonly Dictionary<int, Waypoint> _circuits = new();
    private bool _logged;
    private long _until;
    private long? _returnUntil;
    private int _next, _missed, _revivals;
    private bool _target, _continuous;
    private WorldPoint? _hint;
    private readonly bool _borrowed;
    private readonly ActionScript _scan = new();
    private SweepCircuit? _sweep;
    private bool Sweeping => _next == 1 && _sweep is { Returning: false } && !_returnUntil.HasValue;
    private int _turns;
    private double _turned;
    private double? _yaw;
    public string Label => _route.Name;
    public string MapId => _route.MapId;
    public int Count => _route.Points.Length + (_route.Loop && _route.Points.Length > 1 ? 1 : 0);

    // A mixed line lends its session and ground controller for the duration of this
    // station. Internal ring vertices never become goals in the enclosing batch.
    public static Farm AtStation(GameSession game, AtlasInfo atlas, Route route, int index, GroundTravel travel,
        KiboSite[] bosses, SweepCircuit? circuit, PartySlots? party = null)
    {
        var p = route.Points[index];
        if (p.Station is not { Combat: "normal" } station) throw new DataError("farm.badZone");
        var local = p.CenterStop() with { PointId = p.PointId,
            Station = circuit is { VisitSeconds: > 0 } ? station with { Seconds = 0 } :
                station.Seconds == 0 ? station with { Seconds = 45 } : station };
        return new(game, atlas, route with { Points = [local], Loop = false },
            MixedRoute.NormalBattle(route) with { Party = party }, bosses, travel, circuit);
    }

    public Farm(GameSession game, AtlasInfo atlas, Route route, Job job, KiboSite[] bosses, GroundTravel? shared = null,
        SweepCircuit? circuit = null)
    {
        route = BattlePlan.Apply(route, job.FarmSettings);
        if (job.FarmSettings?.DeathRetryCount is { } retry) job = job with { DeathRetryCount = retry };
        _game = game;
        _borrowed = shared != null;
        _sweep = circuit;
        _revivals = game.Revivals;
        _job = job;
        _defaults = new(job.Dwell, job.Soft, job.Hard);
        _sites = bosses;
        _bosses = bosses.Select(s => new WorldPoint(s.X, s.Y)).ToArray();
        var path = new List<Waypoint>();
        foreach (var point in route.Points)
        {
            if (point.Station is not { } station || !station.HasCircuit())
            {
                path.Add(point);
                continue;
            }
            path.Add(point with { Station = null });
            _circuits[path.Count-1] = point;
            if (_sweep != null)
            {
                // Keep the final centre pending while the shared circuit owns the legs.
                _circuits[path.Count] = point;
                path.Add(point);
                continue;
            }
            var sweep = station.Sweep!;
            var stops = station.Circuit(point.Position).ToArray();
            for (int i = 0; i < stops.Length; i++)
            {
                var p = stops[i];
                _circuits[path.Count] = point;
                bool last = i == stops.Length - 1;
                path.Add(last || !station.ClosedSweep && (i + 1) % (sweep.Length + 1) == 0
                    ? point with { Teleport = null, Station = last ? station : null }
                    : new Waypoint(p.X, p.Y, WaypointKind.Pass, Layer: point.Layer));
            }
        }
        route = route with { Points = path.ToArray() };
        if (!job.Collect) route = route with { Points = route.Points.Select(p => p.Kind == WaypointKind.Interact
            ? p with { Kind = WaypointKind.Stop, Interaction = "" } : p).ToArray() };
        _route = route;
        _travel = shared ?? new(game, atlas, route);
        game.EnableBattleWatch(_route.HealingPin(null) == null ? job with { DeathRetryCount = 0 } : job, _bosses, _route);
    }

    public void Reset(long releasedAt)
    {
        _game.Reset();
        _scan.Clear();
        _yaw = null;
        _travel.Reobserve(releasedAt);
        _sweep?.Delay(Environment.TickCount64 - releasedAt);
        if (_borrowed && _until != 0 && _camp?.Waiting != true)
            _until += Math.Max(0, Environment.TickCount64 - releasedAt);
        else if (!_borrowed) _until = 0;
        if (_until == 0 && !_circuits.ContainsKey(_next) && !_returnUntil.HasValue) _game.EndStation();
        _continuous = _target = false;
        if (_camp != null) _camp.Turns = 0;
        if (_healing != null) _game.ResumeHealing(releasedAt);
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!_logged)
        {
            run.Log.Add("farm.begin", $"{_route.Name} · smart={_job.FarmSettings?.Smart ?? _job.Smart} · soft={_job.Soft} · hard={_job.Hard} · dwell={_job.Dwell} · collect={_job.Collect}");
            if (_job.DeathRetryCount > 0 && _route.HealingPin(null) == null) run.Log.Add("farm.noHealingPin");
            _logged = true;
        }
        if (_healing != null) return await HealAsync(frame, run, cancel).ConfigureAwait(false);
        int index = _next % _route.Points.Length;
        var point = _route.Points[index];
        var anchor = _circuits.GetValueOrDefault(index) ?? point;
        bool returning = _returnUntil.HasValue || _sweep?.Returning == true;
        if (!_target)
        {
            if (!Sweeping && !returning) BindStation(run, anchor, index);
            var previous = _next == 0 ? null : _route.Points[(_next - 1) % _route.Points.Length];
            int layer = _route.Points[0].Layer;
            if (!Route.GroundLeg(previous, point, layer) && !Route.LevelFlightLeg(previous, point, layer))
                return run.Unavailable("nav.gap");
            var local = returning ? anchor.CenterStop()
                : _camp is { Reached: true, Waiting: true } ? _camp.ReturnPoint() : null;
            if (_sweep != null && _next == 0) local = anchor;
            bool extra = Sweeping && _sweep!.Extra;
            if (Sweeping)
            {
                _sweep!.BeginLeg(run.NowMs);
                local = _sweep.Destination();
                if (extra) run.Log.Add("farm.sweepCheck", $"({local.X:F1}, {local.Y:F1})");
            }
            run.Update(run.Live with { Target = local?.Position ?? point.Position, WaitUntilMs = 0,
                Status = returning ? "farm.returnCenter" : extra ? "farm.sweepCheck" :
                    local != null && _camp != null ? "farm.returnSite" : "farm.travel" });
            _travel.Target(index, _hint, _continuous, _next + 1 == Count, local ?? (_borrowed ? point : null),
                optional: extra, passThrough: Sweeping);
            _target = true;
        }
        var area = anchor.Station ?? _defaults;
        int soft = area.Soft, hard = area.Hard;
        int dwell = area.Seconds * 1000;
        _game.Patrolling = _until == 0 && _camp == null && !returning && _circuits.ContainsKey(index);
        Arrival arrival;
        if (_until != 0)
        {
            int before = _game.Discontinuity;
            var scene = await _game.ObserveAsync(frame, run, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (BattleResult(run) is { } result) return result;
            if (_game.BlockedReason is { } blocked) return run.Unavailable(blocked);
            // Starting a fight releases movement too. Keep this station and its timeout
            // active until the battle actually ends.
            if (_game.Discontinuity != before && !_game.InStationBattle && _camp == null && !_borrowed)
            {
                _travel.Reobserve();
                _game.EndStation();
                _target = false;
                _continuous = false;
                _until = 0;
                return StepResult.Continue;
            }
            if (scene is not { Page: "ap.world", Overlay: null } || frame == null) return StepResult.Continue;
            // Keep the special-target and party checks above active between stationary position samples.
            if (_camp is { Waiting: true } idle && !_game.BossInView && run.NowMs < idle.NextProbe &&
                !idle.Expired(run.NowMs)) return StepResult.Continue;
            if (_camp != null || soft > 0 || hard > 0 || anchor.Station?.Inner != null || anchor.Station?.Outer != null ||
                _route.Boundary != null || anchor.Station != null && _route.Fences?.Length > 0)
            {
                var distance = _game.MeasureFence(frame, scene, anchor.Position, run, cancel);
                if (distance != null && run.Live.Pose is { } pos)
                {
                    if (RouteMovement.StopOutsideBoundary(_route, pos, run)) return StepResult.Review;
                    var limit = area.Limit(anchor.Position, pos, _route.Fences);
                    if (limit != StationLimit.Inside) return Outside(run, anchor, limit);
                }
                if (_camp is { } camp && camp.Expired(run.NowMs) && !_game.BossInView)
                {
                    run.Log.Add("farm.noRespawn", camp.Subject);
                    return FinishCamp(run);
                }
                if (_camp is { } visit)
                {
                    if (_borrowed && visit.Waiting && visit.FreshKill && !_game.BossInView &&
                        run.NowMs < visit.Due - 10000 && _game.Settings.HealBetweenBosses &&
                        _game.CheckBossRest(frame, scene, run))
                        return StepResult.Continue;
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
            if (run.NowMs < _until)
            {
                if (_scan.Tick(run.NowMs, run)) return StepResult.Continue;
                if (_camp == null && _game.ProbeOrdinary(frame, scene, run, cancel))
                    return StepResult.Continue;
                if (_camp == null && anchor.Station != null && _travel.RefreshGround(frame, scene, run, cancel))
                    return StepResult.Continue;
                if (anchor.Station?.Search == "rotate" && _camp == null)
                    Rotate(run, scene.CameraDeg ?? scene.HeadingDeg);
                return StepResult.Continue;
            }
            arrival = Arrival.Confirmed;
            _until = 0;
        }
        else
        {
            bool locating = Sweeping && (_sweep!.NeedsJoin || _sweep.Expired(run.NowMs));
            arrival = await _travel.AdvanceAsync(frame, run, cancel, locateOnly: locating,
                checkParty: _borrowed && returning).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (BattleResult(run) is { } result) return result;
            if (arrival == Arrival.Review) return StepResult.Review;
            if (_borrowed && _next == 0 && arrival is Arrival.Skip or Arrival.Unavailable)
                return StepResult.Unavailable;
            if (returning && _travel.Measured is { } back &&
                area.Limit(anchor.Position, back, _route.Fences) == StationLimit.Hard)
                return Outside(run, anchor, StationLimit.Hard);
            if (_returnUntil is { } resume && arrival == Arrival.Confirmed)
            {
                _returnUntil = null;
                _hint = run.Live.Pose;
                _until = resume;
                _target = resume != 0;
                if (anchor.Station != null) _game.WatchStation(anchor, _camp?.Site, _camp?.ObserveAfter ?? 0);
                run.Status(resume == 0 ? "farm.travel" : "farm.waiting");
                return StepResult.Continue;
            }
            if (returning && arrival is Arrival.Skip or Arrival.Unavailable)
            {
                _returnUntil = null;
                return run.Unavailable("nav.gap");
            }
            if (_game.WatchingStation && (arrival == Arrival.Approaching || Sweeping) && _travel.Measured is {} location)
            {
                var limit = area.Limit(anchor.Position, location, _route.Fences);
                if (limit != StationLimit.Inside) return Outside(run, anchor, limit);
            }
            if (Sweeping && _sweep is { } sweep)
            {
                if (arrival == Arrival.Unavailable) return StepResult.Unavailable;
                if (arrival == Arrival.Skip)
                {
                    if (!sweep.Extra) return StepResult.Unavailable;
                    run.Log.Add("farm.sweepSkipped");
                    sweep.Returning = true;
                }
                else if (!_game.InStationBattle && _travel.Measured.HasValue && sweep.Expired(run.NowMs))
                {
                    run.Release();
                    _travel.Reobserve();
                    sweep.Returning = true;
                    run.Log.Add(sweep.VisitElapsed(run.NowMs) ? "farm.visitElapsed" : "farm.sweepElapsed");
                }
                else if (sweep.NeedsJoin && !_game.InStationBattle && _travel.Measured is { } fix)
                {
                    sweep.Rejoin(fix);
                    run.Log.Add("farm.sweepJoin", $"({fix.X:F1}, {fix.Y:F1}) → ({sweep.Target.X:F1}, {sweep.Target.Y:F1})");
                }
                else if (arrival == Arrival.Confirmed)
                {
                    sweep.Reached();
                    sweep.Returning = sweep.Complete;
                }
                else
                {
                    if (_travel.Measured is { } measured) sweep.Observe(measured);
                    return StepResult.Continue;
                }
                if (sweep.Returning && arrival != Arrival.Skip && sweep.CanFinishAt(_travel.Measured, run.NowMs))
                {
                    run.Log.Add("farm.sweepFinish");
                    return AdvancePoint(run, Arrival.Confirmed);
                }
                if (sweep.Returning) _game.EndStation(returning: true);
                _hint = run.Live.Pose;
                _continuous = !sweep.Returning && arrival == Arrival.Confirmed;
                _target = false;
                return StepResult.Continue;
            }
            if (_sweep?.Returning == true && arrival == Arrival.Confirmed)
            {
                _sweep.Returning = false;
                _sweep = null;
                if (dwell == 0) return AdvancePoint(run, arrival);
            }
            if (arrival == Arrival.Confirmed && anchor.Station != null &&
                (point.Kind == WaypointKind.Stop || _camp is { Reached: true, Waiting: true }))
            {
                if (_camp is { } visit)
                {
                    visit.Reached = true;
                    if (visit.Done(Today(run, visit))) return FinishCamp(run);
                    _game.WatchStation(anchor, visit.Site, visit.ObserveAfter);
                    if (visit.Waiting) return WaitForBoss(run, visit);
                }
                else _game.WatchStation(anchor, null);
            }
            if (arrival == Arrival.Confirmed && (!_circuits.ContainsKey(index) || point.Station != null) && dwell > 0 && point.Kind == WaypointKind.Stop && point.Travel == Travel.Ground)
            {
                run.Release();
                _scan.Clear();
                _yaw = null;
                _turns = 0;
                _turned = 0;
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
        if (!finishCamp && !_borrowed) run.Log.Add(_continuous ? "farm.point" : "patrol.skipped", (_next+1).ToString());
        _hint = arrival == Arrival.Confirmed ? run.Live.Pose : null;
        if (arrival == Arrival.Skip) _missed++;
        if (_camp != null && _next >= _camp.End) _camp = null;
        // Keep combat enabled only across vertices of this station's own circuit.
        if (finishCamp || !_circuits.TryGetValue(_next, out var anchor) ||
            !ReferenceEquals(anchor, _circuits.GetValueOrDefault(_next + 1)))
            _game.EndStation();
        _target = false;
        _next++;
        run.Update(run.Live with { GoalIndex = _borrowed ? run.Live.GoalIndex : _next, Target = null, Prediction = null, Rejoin = null, WaitUntilMs = 0 });
        if (_next < Count) return StepResult.Continue;
        if (_missed == Count) return StepResult.Unavailable;
        return _missed > 0 ? StepResult.Partial : StepResult.Done;
    }

    private StepResult Outside(RunContext run, Waypoint anchor, StationLimit limit)
    {
        if (_game.BattleLimit == StationLimit.Inside) run.Release();
        string offset = run.Live.Pose?.DistanceTo(anchor.Position).ToString("F1") ?? "";
        if (limit == StationLimit.Hard)
        {
            run.Status("farm.boundary");
            run.Log.Add("farm.boundary", offset);
            return StepResult.Review;
        }
        run.Log.Add("farm.back", offset);
        if (Sweeping) _sweep!.Interrupted();
        _game.EndStation(returning: true);
        _scan.Clear();
        _yaw = null;
        _hint = run.Live.Pose;
        _returnUntil = _until;
        _until = 0;
        _target = _continuous = false;
        _travel.Reobserve();
        return StepResult.Continue;
    }

    private StepResult? BattleResult(RunContext run)
    {
        if (_game.SpecialSeen) return StepResult.Review;
        if (_game.BattleError is { } failure) return run.Unavailable(failure);
        _sweep?.Combat(run.NowMs, _game.InStationBattle);
        if (_game.InStationBattle)
        {
            if (Sweeping && _game.EngagedOrdinary) _sweep!.Interrupted();
            _travel.ResetGroundScan();
            _scan.Clear();
            _yaw = null;
        }
        if (_game.BattleLimit != StationLimit.Inside)
        {
            int index = _next % _route.Points.Length;
            return Outside(run, _circuits.GetValueOrDefault(index) ?? _route.Points[index], _game.BattleLimit);
        }
        if (_game.Revivals == _revivals)
        {
            if (!_borrowed && _game.FallenParty != 0 && _healing == null && _route.HealingPin(run.Live.Pose ?? _hint) is { } pin)
            {
                if (_revivals + _heals >= 3) return run.Unavailable("farm.deathLimit");
                _healing = new(_game);
                _game.StartHealing(_healing, pin, _game.FallenParty, run);
                return StepResult.Continue;
            }
            if (_game.TakeDefeat() is { } site && _camp is { } camp && camp.Site == site)
                return RecordKill(run, camp);
            return null;
        }
        _revivals = _game.Revivals;
        if (_revivals + _heals > 3) return run.Unavailable("farm.deathLimit");
        // The borrowed route is a single point without the real departure.
        // Its owner chooses between teleporting and re-entering this station.
        return _borrowed ? StepResult.Continue : RetryRoute(run);
    }

    private async ValueTask<StepResult> HealAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        var step = await _game.HealAsync(_healing!, frame, run, cancel).ConfigureAwait(false);
        if (_game.Revivals != _revivals) return BattleResult(run) ?? step;
        if (step != StepResult.Done) return step;
        _heals++;
        return RetryRoute(run);
    }

    private StepResult RetryRoute(RunContext run)
    {
        _game.EndStation();
        _returnUntil = null;
        _healing = null;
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
        run.Update(run.Live with { GoalIndex = _borrowed ? run.Live.GoalIndex : _next, Target = null, Prediction = null, Rejoin = null });
        run.Log.Add(restart ? "farm.retryStart" : "farm.retryPoint", $"{_revivals + _heals}/3 · #{_next + 1}");
        return StepResult.Continue;
    }

    private static int Today(RunContext run, BossCamp camp) =>
        run.Journal.Completions(camp.Subject, GameDay.Today).Count;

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
                _camp = new(anchor, site, FarmStation.BossSubject(MapId, entry.Id), _next == index ? end : _next);
                if (_borrowed) _camp.Kills = run.CompletedHere(run.Live.GoalIndex, _camp.Subject);
                var now = DateTimeOffset.Now;
                var prior = run.Journal.Completions(_camp.Subject, GameDay.Of(now.LocalDateTime));
                _camp.ResumeWait(run.NowMs, now.ToUnixTimeMilliseconds() - prior.LastMs);
                run.Log.Add("farm.boundBoss", $"#{index + 1} · {entry.Label} · {site.DistanceTo(anchor.Position):F1} m · {prior.Count}");
            }
            else run.Log.Add(area.Mode == "boss" ? "farm.noBoss" : "farm.ordinary", $"#{index + 1}");
        }
    }

    private StepResult RecordKill(RunContext run, BossCamp camp)
    {
        var now = DateTimeOffset.Now;
        int today = run.CompleteAction(_borrowed ? run.Live.GoalIndex : _next, camp.Subject, now);
        camp.FreshKill = true;
        camp.Kills++;
        run.Log.Add("farm.bossKill", $"{camp.Subject} · {camp.Kills}/{camp.Area.BossCampKills} · {today}");
        camp.ResumeWait(run.NowMs, 0);
        _game.WatchStation(camp.Anchor, camp.Done(today) ? null : camp.Site, camp.ObserveAfter);
        if (!camp.Reached) return StepResult.Continue;
        if (camp.Done(today)) return FinishCamp(run);
        if (run.Live.Pose is { } here && (here.DistanceTo(camp.Site) > 8 || camp.OutsideSoft(here)))
        {
            _game.EndStation();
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

    private void Rotate(RunContext run, double? yaw)
    {
        if (_yaw is { } before && yaw is { } after)
        {
            double delta = Geometry.Turn(before, after);
            if (delta is > 0 and <= 135) _turned += delta;
        }
        _yaw = yaw;
        if (_turned >= 360 || _turns >= 11) return;
        _turns++;
        _game.QueueSearchTurn(_scan);
    }

    public void Dispose()
    {
        if (_borrowed) _game.EndStation();
        else _game.Dispose();
    }
}
