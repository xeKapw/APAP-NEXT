using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Farm;

namespace Apap.Plugins.ShinyFarm;

// One session, one positioning history, one current input owner. A vertex on a search
// circuit is local to the station and never changes the authored line's goal counter.
internal sealed class MixedLine(GameSession game, Route route, AtlasInfo atlas, Positioning position,
    FarmEngine engine, Func<GameSession, Route, int, GroundTravel, SweepCircuit?, IActivity> station,
    StationCooldowns cooldowns, Action<WorldPoint, long> onCleared, (WorldPoint Pin, int Slots, bool Restoring)? healing,
    bool lastLine) : IDisposable
{
    private readonly GroundTravel _ground = GroundTravel.ForMixed(game, atlas, route, position, air: false);
    private readonly GroundTravel _flight = GroundTravel.ForMixed(game, atlas, route, position, air: true);
    private (FarmAction Action, Waypoint Target)[] _commands = [];
    private GroundTravel? _moving;
    private SweepCircuit? _sweep;
    private (Waypoint Target, bool Scan)[] _stops = [];
    private int _nextStop;
    private IActivity? _normal;
    private int _cursor;
    private enum HomeLeg { None, Retry, Finish }
    private HomeLeg _home;
    private bool _started, _landing;
    private bool _returningToStart;
    private int _retriedIndex = -1;
    public int Skipped { get; private set; }
    private bool _hadReady;
    private long? _refreshAt;
    private long? _resumeAt;
    private KiboSite? _boss;
    private long _bossDue, _probeAt;
    private int _faceTurns;
    private bool _freshKill;
    private bool _begun, _healing;
    private long _waitLeft, _waitFrom, _finishedFrame = -1;
    public int Reached { get; private set; }
    public bool Departed { get; private set; }

    private bool SkipBoss(RunContext run, Waypoint point)
    {
        _freshKill = false;
        _boss = cooldowns.ShinyBoss(point);
        if (_boss == null)
        {
            if (point.Station is { Mode: "boss", Combat: "s" }) run.Stage("farm.noBoss", $"#{Reached + 1}");
            return false;
        }
        string subject = FarmStation.BossSubject(route.MapId, _boss.Id);
        var now = DateTimeOffset.Now;
        var prior = run.Journal.Completions(subject, GameDay.Of(now.LocalDateTime));
        int today = prior.Count;
        run.Stage("farm.boundBoss", $"#{Reached + 1} · {_boss.Label} · {today}");
        bool full = point.Station!.DailyFull(today);
        if (!full && run.CompletedHere(run.Live.GoalIndex, subject) < point.Station.BossCampKills)
        {
            long left = prior.LastMs + (long)(point.Station.BossRespawnS * 1000) - now.ToUnixTimeMilliseconds();
            if (left > 0) _bossDue = run.NowMs + left;
            return false;
        }
        run.Stage(full ? "farm.dailyFull" : "farm.campDone", $"{subject} · {today}");
        return true;
    }

    private bool RecordBoss(RunContext run)
    {
        if (_boss == null || engine.BossFinish is not { } fix) return false;
        var point = route.Points[Reached];
        if (!cooldowns.AtBoss(point, _boss, fix.Hit) || !cooldowns.AtBoss(point, _boss, fix.End))
        {
            run.Stage("farm.bossPending");
            return false;
        }
        string subject = FarmStation.BossSubject(route.MapId, _boss.Id);
        if (run.CompletedHere(run.Live.GoalIndex, subject) >= point.Station!.BossCampKills) return true;
        int today = run.CompleteAction(run.Live.GoalIndex, subject, DateTimeOffset.Now);
        run.Journal.NoteCleared(FarmBatch.Id, route.Id, point.Position);
        if (!point.Station.DailyFull(today) && run.CompletedHere(run.Live.GoalIndex, subject) < point.Station.BossCampKills)
            _bossDue = run.NowMs + (long)(point.Station.BossRespawnS * 1000);
        _freshKill = true;
        run.Stage("farmShiny.bossKill", $"#{Reached + 1} · {_boss.Label} · {today}");
        return true;
    }

    private void RecordRefresh(RunContext run, long at)
    {
        var anchor = route.Points[Reached];
        long now = run.NowMs;
        long until = cooldowns.Start(route, anchor, run.Id, at, now);
        if (until == 0) return;
        if (anchor.Station!.Combat == "s") run.Journal.NoteCleared(FarmBatch.Id, route.Id, anchor.Position);
        var key = anchor.Station.Combat == "normal" ? "farm.normalCooldown" : "farm.sCooldown";
        run.Stage(key, $"#{Reached + 1} {anchor.PointId} · {(until - now + 999) / 1000}s");
        run.Journal.NoteCooldown(FarmBatch.Id, route.Id, anchor.Position, key);
        onCleared(anchor.Position, until);
    }

    public async ValueTask<FarmStep> Step(Frame? frame, RunContext run, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (frame != null && frame.Sequence == _finishedFrame) return FarmStep.Running;
        if (!_begun)
        {
            _begun = true;
            game.ConfigureMixedRecovery(route, run);
            if (healing is { } trip)
            {
                _healing = true;
                var start = route.Points[0];
                game.StartHealing(position, trip.Pin, trip.Slots, run,
                    trip.Pin == start.Teleport && string.IsNullOrWhiteSpace(start.BossName) ? start : null, trip.Restoring);
            }
        }
        if (_healing)
        {
            int revivals = game.Revivals;
            var step = await game.HealAsync(position, frame, run, cancel).ConfigureAwait(false);
            if (engine.Shiny != null) return FarmStep.Shiny;
            if (game.Revivals != revivals) return FarmStep.RestartLine;
            if (step == StepResult.Review) return FarmStep.Review;
            if (step == StepResult.Continue) return FarmStep.Running;
            if (step != StepResult.Done) return FarmStep.Failed;
            _healing = false;
            _finishedFrame = frame?.Sequence ?? -1;
            return FarmStep.Running;
        }
        if (_commands.Length == 0)
        {
            if (Reached == 0) _hadReady = cooldowns.HasReady(route, run.NowMs);
            _sweep = NewCircuit();
            _commands = [.. MixedRoute.Commands(route, Reached, healedAt: healing?.Pin, circuit: _sweep)];
            _cursor = 0;
        }
        var (action, point) = _commands[_cursor];
        if (!_started && action.Kind == "s" && _bossDue != 0)
        {
            long now = run.NowMs;
            if (run.Live.WaitUntilMs != _bossDue)
            {
                run.Release();
                _faceTurns = 0;
                _probeAt = 0;
                run.Update(run.Live with { Status = "farm.respawn", WaitUntilMs = _bossDue });
            }
            if (now < _probeAt || frame == null || _boss == null) return FarmStep.Running;
            _probeAt = now + (now < _bossDue - 2000 ? 650 : 300);
            var scene = await game.ObserveAsync(frame, run, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (engine.Shiny != null) return FarmStep.Shiny;
            if (game.BlockedReason is { } blocked) { run.Fail(blocked); return FarmStep.Failed; }
            if (scene is not { Page: "ap.world", Overlay: null, Mounted: false, Transition: false } ||
                scene.MiniMap == null || !game.IsCurrent(frame)) return FarmStep.Running;
            bool seen = game.CheckSpawn(frame, scene, run, new(_boss.X, _boss.Y), ref _faceTurns, cancel);
            if (!seen && _freshKill && now < _bossDue - 10000 && game.CheckBossRest(frame, scene, run))
                return FarmStep.RestartLine;
            if (!seen && !scene.InCombat)
            {
                if (now >= _bossDue) run.Status("farm.probe");
                if (now < _bossDue + 10000) return FarmStep.Running;
                run.Stage("farm.noRespawn", _boss.Label);
                run.Update(run.Live with { WaitUntilMs = 0 });
                _bossDue = 0;
                return FinishCommand(frame, run, cancel);
            }
            run.Stage("farm.respawned", _boss.Label);
            _bossDue = 0;
        }
        if (!_started)
        {
            _started = true;
            run.Stage("farmShiny.mixedStep", $"#{Reached + 1} {route.Points[Reached].PointId} {action.Kind}");
            run.Update(run.Live with { Target = point.Position, WaitUntilMs = 0 });
            switch (action.Kind)
            {
                case "ground" or "air" or "takeoff" or "ascend" or "descend":
                    // The first walk after landing can be a local station leg.
                    if (action.Kind is "takeoff" or "air") _ground.ForgetGroundLayer();
                    _moving = action.Kind == "ground" ? _ground : _flight;
                    bool main = _cursor == 0;
                    _moving.Target(Reached, run.Live.Pose, main && Reached > 0, Reached + 1 == route.Points.Length,
                        main && ReferenceEquals(point, route.Points[Reached]) ? null : point);
                    if (_resumeAt is long releasedAt && point.Travel == Travel.Air)
                        _moving.Resume(releasedAt, run.Live.Pose);
                    break;
                case "normal":
                    _normal = station(game, route, Reached, _ground, _sweep);
                    break;
                case "s" or "land" or "dismount":
                    if (action.Kind == "s")
                    {
                        _stops = [.. MixedRoute.ShinyStops(route.Points[Reached])];
                        _nextStop = 0;
                    }
                    engine.BeginStation(run, Reached, action.Kind == "s", _flight.Rotation);
                    break;
                case "wait":
                    run.Release();
                    _waitLeft = (long)Math.Round(action.Seconds!.Value * 1000);
                    break;
                default:
                    run.Fail("route.mixedPreview");
                    return FarmStep.Failed;
            }
            _resumeAt = null;
        }

        if (_moving != null)
        {
            bool onRing = action.Kind == "s" && _home == HomeLeg.None && _nextStop < _stops.Length;
            int revivals = game.Revivals;
            var arrival = await _moving.AdvanceAsync(frame, run, cancel,
                checkParty: action.Kind == "s", guardWalk: !_returningToStart && action.GuardWalk(point)).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (engine.Shiny != null) return FarmStep.Shiny;
            if (arrival == Arrival.Review) return FarmStep.Review;
            if (action.Kind == "s" && engine.PartyResult(run, revivals) is { } recovery)
            {
                if (recovery != FarmStep.ReenterStation) return recovery;
                Reenter(run);
                return FarmStep.Running;
            }
            if (action.Kind == "s" && _ground.Measured is { } measured)
            {
                var anchor = route.Points[Reached];
                var limit = anchor.Station!.Limit(anchor.Position, measured, route.Fences);
                if (onRing && limit != StationLimit.Inside)
                {
                    _refreshAt = null;
                    _stops = [];
                    run.Stage(limit == StationLimit.Excluded ? "farm.exitZone" : "farm.back", measured.DistanceTo(anchor.Position).ToString("F1"));
                    ReturnToCenter(run);
                    return FarmStep.Running;
                }
            }
            if (!Departed && Reached > 0 && run.Live.Pose is { } here && here.DistanceTo(route.Points[0].Position) > route.Points[0].Radius)
                Departed = true;
            if (arrival == Arrival.Approaching) return FarmStep.Running;
            if (arrival == Arrival.Skip && _moving.GroundGap && _cursor == 0 && action.Kind == "ground")
                return RecoverGround(frame, run, cancel);
            if (arrival != Arrival.Confirmed) return FarmStep.Failed;
            _moving = null;
            if (_returningToStart)
            {
                _landing = true;
                engine.BeginStation(run, 0, false, _flight.Rotation);
                return FarmStep.Running;
            }
            if (_home != HomeLeg.None)
            {
                bool finished = _home == HomeLeg.Finish;
                _home = HomeLeg.None;
                if (finished) return FinishCommand(frame, run, cancel);
                engine.BeginStation(run, Reached, action.Kind == "s", _flight.Rotation);
                return FarmStep.Running;
            }
            if (onRing)
            {
                if (_stops[_nextStop++].Scan)
                {
                    engine.BeginStation(run, Reached, true, _flight.Rotation);
                    return FarmStep.Running;
                }
                if (NextStop(run, _ground.Measured)) return FarmStep.Running;
            }
            // Decide only at the measured centre, before dismounting. Never skip
            // the ongoing visit midway through a circuit after its first fight.
            if (_cursor == 0 && point.Station != null)
            {
                long remaining = cooldowns.SkipMs(route, point, run.Id, run.NowMs, _hadReady);
                if (SkipBoss(run, point) || remaining > 0)
                {
                    run.Release();
                    _sweep = null;
                    if (remaining > 0)
                        run.Stage("farm.skipCooldown", $"#{Reached + 1} {point.PointId} · {(remaining + 999) / 1000}s");
                    _commands = [.. MixedRoute.Commands(route, Reached, skipStation: true, healedAt: healing?.Pin)];
                }
            }
            // A mounted TP needs one dismount before a walking leg or ordinary station.
            // A launch directly from hover retains the existing mount and its speed.
            if (_cursor == 0 && Reached == 0 && (run.Live.Flying || run.Live.Mounted) &&
                (_commands.Length == 1 || _commands[1].Action.Kind is "normal" or "wait"))
            {
                _landing = true;
                engine.BeginStation(run, Reached, false, _flight.Rotation);
                return FarmStep.Running;
            }
        }
        else if (_normal != null)
        {
            Departed = true;
            int revivals = game.Revivals;
            var result = await _normal.AdvanceAsync(frame, run, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (engine.Shiny != null) return FarmStep.Shiny;
            if (game.FallenParty != 0 || game.RestSlots != 0) return FarmStep.RestartLine;
            if (game.Revivals != revivals && result == StepResult.Continue)
            {
                run.Release();
                _refreshAt = null;
                if (route.Points[0].Teleport.HasValue) return FarmStep.RestartLine;
                position.Reset(null);
                _started = false;
                _normal.Dispose();
                _normal = null;
                _sweep = NewCircuit();
                run.Stage("farm.retryPoint", $"#{Reached + 1}");
                return FarmStep.Running;
            }
            if (result == StepResult.Review) return FarmStep.Review;
            var clear = game.TakeMobClear();
            if (result == StepResult.Continue && !game.WatchingStation && _sweep?.Returning != true) _refreshAt = null;
            else if (clear is long at) _refreshAt = cooldowns.FirstInWindow(_refreshAt, at);
            if (result == StepResult.Continue) return FarmStep.Running;
            _normal.Dispose();
            _normal = null;
            _sweep = null;
            if (result != StepResult.Done) return FarmStep.Failed;
            run.Release();
        }
        else if (_landing || action.Kind is "s" or "land" or "dismount")
        {
            var result = await engine.Step(frame, run, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (action.Kind == "s") Departed = true;
            if (result == FarmStep.ReenterStation)
            {
                Reenter(run);
                return FarmStep.Running;
            }
            if (result == FarmStep.ReturnToStation)
            {
                _refreshAt = null;
                _stops = [];
                ReturnToCenter(run);
                return FarmStep.Running;
            }
            if (result != FarmStep.Done) return result;
            if (action.Kind == "s" && game.TakeMobClear() is long at) _refreshAt = cooldowns.FirstInWindow(_refreshAt, at);
            _ground.ResetGroundScan();
            _landing = false;
            if (_returningToStart)
            {
                _returningToStart = _started = false;
                _finishedFrame = frame?.Sequence ?? -1;
                return FarmStep.Running;
            }
            if (action.Kind == "s" && RecordBoss(run))
            {
                _nextStop = _stops.Length;
                if (_bossDue != 0)
                {
                    _started = false;
                    _finishedFrame = frame?.Sequence ?? -1;
                    run.Release();
                    return FarmStep.Running;
                }
            }
            if (action.Kind == "s" && _stops.Length > 0)
            {
                WorldPoint? measured = frame != null && game.IsCurrent(frame) && run.Live.PoseMs == frame.CapturedMs &&
                    run.Live.PoseCapture == frame.CaptureId ? run.Live.Pose : null;
                if (NextStop(run, measured)) return FarmStep.Running;
            }
        }
        else
        {
            var scene = await game.ObserveAsync(frame, run, cancel, position: position).ConfigureAwait(false);
            if (game.BlockedReason is { } reason)
            {
                run.Fail(reason);
                return FarmStep.Failed;
            }
            if (scene == null || frame == null) { _waitFrom = 0; return FarmStep.Running; }
            var state = position.Observe(frame, scene, run, cancel);
            if (state == LocationState.Unavailable)
            {
                run.Fail("nav.locationFailed");
                return FarmStep.Failed;
            }
            if (state != LocationState.Measured) { _waitFrom = 0; return FarmStep.Running; }
            if (_waitFrom != 0) _waitLeft -= Math.Max(0, run.NowMs - _waitFrom);
            _waitFrom = run.NowMs;
            run.Status("farm.waiting");
            if (_waitLeft > 0) return FarmStep.Running;
            _waitFrom = 0;
        }
        return FinishCommand(frame, run, cancel);
    }

    private FarmStep RecoverGround(Frame? frame, RunContext run, CancellationToken cancel)
    {
        run.Release();
        if (_retriedIndex != Reached && _ground.CanWalkFromStart(cancel))
        {
            _retriedIndex = Reached;
            _returningToStart = true;
            var start = route.Points[0];
            _ground.Target(0, null, false, false, start with { Kind = WaypointKind.Stop, Station = null });
            run.Stage(run.Live with { Status = "farmShiny.rejoinStart", Target = start.Position, Rejoin = null },
                $"#{Reached + 1}");
            return FarmStep.Running;
        }
        int next = Reached;
        while (next - Reached < 3 && MixedRoute.CanBypassGround(route, next))
        {
            if (!_ground.CanWalkTo(route.Points[++next], cancel)) continue;
            Skipped += next - Reached;
            run.Stage("farmShiny.skipGround", $"#{Reached + 1}..{next}");
            Reached = next;
            _moving = null;
            _commands = [];
            _started = false;
            _finishedFrame = frame?.Sequence ?? -1;
            run.Update(run.Live with { GoalIndex = engine.GoalOffset + Reached, Target = null, Rejoin = null, Prediction = null });
            return FarmStep.Running;
        }
        run.Fail("nav.gap");
        return FarmStep.Failed;
    }

    private FarmStep FinishCommand(Frame? frame, RunContext run, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        _finishedFrame = frame?.Sequence ?? -1;
        _started = false;
        if (++_cursor < _commands.Length) return FarmStep.Running;
        // Keep the first eligible time, but publish only after the whole station
        // succeeds. A later special sighting or failed sweep must win.
        if (_refreshAt is long observed) RecordRefresh(run, observed);
        _refreshAt = null;
        _commands = [];
        Reached++;
        Departed |= Reached > 1;
        run.Stage("farm.point", Reached.ToString());
        run.Update(run.Live with { GoalIndex = engine.GoalOffset + Reached, Target = null, Prediction = null,
            Rejoin = null, WaitUntilMs = 0 });
        if (Reached < route.Points.Length) return FarmStep.Running;
        run.Release();
        return FarmStep.Done;
    }

    private SweepCircuit? NewCircuit() =>
        route.Points[Reached].Station is { Combat: "normal", Search: "sweep", ClosedSweep: true }
            ? SweepCircuit.Create(route, Reached, lastLine, cooldowns.Ordinary(route.Points[Reached])) : null;

    private void Reenter(RunContext run)
    {
        _refreshAt = null;
        // Recovery on the way out must not reopen a completed or abandoned search.
        if (_home == HomeLeg.Finish)
        {
            ReturnToCenter(run);
            return;
        }
        _nextStop = 0;
        run.Stage("farm.retryPoint", $"#{Reached + 1}");
        ReturnToCenter(run, HomeLeg.Retry);
    }

    private void ReturnToCenter(RunContext run, HomeLeg leg = HomeLeg.Finish)
    {
        _home = leg;
        var center = route.Points[Reached];
        run.Release();
        _moving = _ground;
        _moving.Target(Reached, run.Live.Pose, false, false, center.CenterStop());
        run.Update(run.Live with { Target = center.Position, Status = "farm.returnCenter", Rejoin = null });
    }

    // S always advances to the next authored stop. A fight cannot create a new leg.
    private bool NextStop(RunContext run, WorldPoint? measured)
    {
        if (_nextStop == _stops.Length)
        {
            var anchor = route.Points[Reached];
            _stops = [];
            if (measured is { } fix && anchor.Station!.Limit(anchor.Position, fix, route.Fences) == StationLimit.Inside &&
                MixedRoute.EndsAtStation(route, Reached, lastLine))
            {
                run.Release();
                run.Stage("farm.sweepFinish");
                return false;
            }
            ReturnToCenter(run);
            return true;
        }
        var target = _stops[_nextStop].Target;
        _moving = _ground;
        _moving.Target(Reached, run.Live.Pose, false, false, target);
        run.Update(run.Live with { Target = target.Position, Status = "farm.travel" });
        return true;
    }

    public void Reset(long releasedAt, bool resume)
    {
        _refreshAt = null;
        if (_healing) game.ResumeHealing(releasedAt);
        if (_normal != null) _normal.Reset(releasedAt);
        else
        {
            _sweep?.Delay(Environment.TickCount64 - releasedAt);
            game.Reset();
        }
        if (resume) _moving?.Resume(releasedAt);
        else _moving?.Reobserve(releasedAt);
        if (resume && !_started && !_healing && game.Settings.RejoinFlight) _resumeAt ??= releasedAt;
        _waitFrom = 0;
        _finishedFrame = -1;
    }

    public void Dispose() => _normal?.Dispose();
}
