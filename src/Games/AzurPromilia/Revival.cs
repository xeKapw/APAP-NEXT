using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class GameSession
{
    private PartyEvidence _party;
    private (double First, double Second, double Third) _health;
    private long _wipeUntil, _reviveUntil, _reviveAfter;
    private int _reviveClicks;
    private long _reviveFrame = -1;
    public int Revivals { get; private set; }
    private int _retryAfter;
    internal bool CheckingPartial => _party.CheckingPartial;
    public int FallenParty { get; private set; }
    public WorldPoint? FallenAt { get; private set; }
    private long _healUntil, _lowAt;
    private int _lowSlots;
    private bool _restoring;
    private bool _canRest;
    public int RestSlots { get; private set; }

    public bool CheckBossRest(Frame frame, Scene scene, RunContext run)
    {
        if (!_canRest || scene.InCombat || scene.Mounted || scene.Transition ||
            scene.MiniMap == null || !BossBar.SkillHudVisible(frame) || !IsCurrent(frame)) return false;
        var (a, b, c) = PartyHealth.Read(frame);
        int slots = PartyEvidence.LowSlots(a, b, c);
        long elapsed = frame.CapturedMs - _lowAt;
        if (slots == 0 || elapsed > 1800 || (_lowSlots & slots) == 0)
        {
            _lowSlots = slots;
            _lowAt = frame.CapturedMs;
            return false;
        }
        if (elapsed < 350) return false;
        RestSlots = slots & _lowSlots;
        run.Log.Add("farm.bossHeal", $"slots={RestSlots} hp={a:P0}/{b:P0}/{c:P0}");
        return true;
    }

    public WorldPoint? HealingPin(Route route, WorldPoint? here) =>
        route.HealingPin(here, _teleports, _metersPerPixel);

    public void ConfigureMixedRecovery(Route route, RunContext run)
    {
        RestSlots = _lowSlots = 0;
        _canRest = Settings.HealBetweenBosses && HealingPin(route, null) != null;
        _retryAfter = route.FarmOptions?.DeathRetryCount ?? 0;
        if (_retryAfter == 0 || HealingPin(route, null) != null) return;
        _retryAfter = 0;
        run.Log.Add("farm.noHealingPin");
    }

    // One teleport and one post-landing check for both farm plugins. A fresh line
    // carries just the original fallen slots, never a previous session's HUD state.
    public void StartHealing(Positioning position, WorldPoint pin, int slots, RunContext run, Waypoint? departure = null, bool restoring = false)
    {
        run.Release();
        EndStation();
        _restoring = restoring;
        FallenParty = slots;
        _healUntil = 0;
        position.Reset(pin, departure: departure, requireTeleport: true,
            landingToleranceM: Math.Max(24, departure?.Radius ?? 0));
        run.Update(run.Live with { Status = "farm.healing", Target = pin, Prediction = null, Rejoin = null,
            WaitUntilMs = 0 });
        run.Log.Add(restoring ? "farm.bossHeal" : "farm.partialDeath", $"({pin.X:F1}, {pin.Y:F1})");
    }

    public void ResumeHealing(long releasedAt)
    {
        if (_healUntil != 0) _healUntil += Math.Max(0, Environment.TickCount64 - releasedAt);
    }

    public async ValueTask<StepResult> HealAsync(Positioning position, Frame? frame, RunContext run, CancellationToken cancel)
    {
        var scene = await ObserveAsync(frame, run, cancel, position: position,
            inTransit: position.InTransit(run.NowMs)).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        if (SpecialSeen) return StepResult.Review;
        if ((BattleError ?? BlockedReason) is { } blocked) return run.Unavailable(blocked);
        // A full wipe during the trip supersedes this check. The owner handles
        // the confirmed revival through its normal retry path.
        if (FallenParty == 0 || scene == null || frame == null) return StepResult.Continue;
        var state = position.Observe(frame, scene, run, cancel);
        if (state == LocationState.Unavailable) return run.Unavailable("farm.healFailed");
        if (state != LocationState.Measured || !IsCurrent(frame)) return StepResult.Continue;
        if (Healed(frame, scene))
        {
            run.Log.Add("farm.healed");
            return StepResult.Done;
        }
        run.Status("farm.checkHealing");
        if (_healUntil == 0) _healUntil = run.NowMs + 14000;
        return run.NowMs >= _healUntil ? run.Unavailable("farm.healFailed") : StepResult.Continue;
    }

    private bool Healed(Frame frame, Scene scene)
    {
        if (scene.Mounted || scene.MiniMap == null || !BossBar.SkillHudVisible(frame)) return false;
        var (a, b, c) = PartyHealth.Read(frame);
        if (!IsCurrent(frame) || !(_restoring ? PartyEvidence.Restored(FallenParty, a, b, c)
            : PartyEvidence.RecoveredSlots(FallenParty, a, b, c))) return false;
        FallenParty = 0;
        _party = default;
        return true;
    }

    private bool WatchParty(Frame frame, Scene scene, RunContext run, CancellationToken cancel,
        bool visible, bool bossBar)
    {
        long now = run.NowMs;
        if (!visible) _party.CancelPartial();
        if (scene.Overlay == "ap.revive" || _reviveClicks > 0)
        {
            if (scene.Overlay is "ap.reconnect" or "ap.cost")
            {
                _reviveUntil = 0;
                return false;
            }
            Interrupt(run, "farm.reviving");
            _recovering = true;
            _battleStart = _wipeUntil = 0;
            if (_reviveUntil == 0) _reviveUntil = now + 14000;
            if (visible && frame.Sequence != _reviveFrame && frame.CapturedMs >= _reviveAfter)
            {
                var (a, b, c) = PartyHealth.Read(frame);
                if (PartyEvidence.Recovered(a, b, c))
                {
                    _party = default;
                    FallenParty = 0;
                    _reviveClicks = 0;
                    _reviveFrame = -1;
                    _reviveAfter = 0;
                    _reviveUntil = 0;
                    Revivals++;
                    run.Log.Add("farm.revived");
                    return true;
                }
            }
            if (now >= _reviveUntil)
            {
                BattleError = "farm.reviveFailed";
                return true;
            }
            if (scene.Overlay == "ap.revive" && _reviveClicks < 3 && frame.Sequence != _reviveFrame)
            {
                cancel.ThrowIfCancellationRequested();
                if (IsCurrent(frame) && Click(run, scene, "revive", 1100))
                {
                    _reviveClicks++;
                    _reviveFrame = frame.Sequence;
                    _reviveAfter = run.NowMs;
                    _reviveUntil = now + 14000;
                    run.Log.Add("farm.reviveAction", _reviveClicks.ToString());
                }
            }
            else _waitUntil = now + 450;
            return true;
        }

        if (visible)
        {
            var (a, b, c) = _health = PartyHealth.Read(frame);
            bool wipe = _party.SuspectWipe(a, b, c);
            if (FallenParty == 0 && _party.ConfirmPartial(_retryAfter, frame.Sequence, frame.CapturedMs))
            {
                FallenParty = _party.Fallen;
                FallenAt = run.Live.Pose;
                Interrupt(run, "farm.partialDeath");
                _recovering = true;
                _battleStart = _wipeUntil = 0;
                return true;
            }
            // At critical HP the fill may be narrower than one sampled column.
            // Keep defending while the combat HUD is live, without changing kill evidence.
            if (!wipe || PartyEvidence.LiveCombatHud(scene.InCombat, bossBar, scene.Transition,
                wipe && !scene.Mounted && scene.Overlay == null ? PartyHealth.Active(frame) : 0))
                _wipeUntil = 0;
            else if (_wipeUntil == 0 && (scene.InCombat || bossBar || _battleStart != 0 || _lastBoss != null || FallenParty != 0))
            {
                _wipeUntil = now + 7500;
                run.Log.Add("farm.partyUnclear");
            }
        }
        if (_wipeUntil <= now || scene.Overlay is not (null or "ap.unknown")) return false;
        Interrupt(run, "farm.checkParty");
        _recovering = true;
        _waitUntil = now + 550;
        return true;
    }
}
