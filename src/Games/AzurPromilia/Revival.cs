using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class GameSession
{
    private PartyEvidence _party;
    private long _wipeUntil, _reviveUntil, _reviveAfter;
    private int _reviveClicks;
    private long _reviveFrame = -1;
    public int Revivals { get; private set; }
    private int _retryAfter, _missingSlots;
    private long _partialAt, _partialFrame;
    public int FallenParty { get; private set; }

    public bool Healed(Frame frame, Scene scene)
    {
        if (scene.Mounted || scene.MiniMap == null || !BossBar.SkillHudVisible(frame)) return false;
        var (a, b, c) = PartyHealth.Read(frame);
        if (!PartyEvidence.RecoveredSlots(FallenParty, a, b, c)) return false;
        FallenParty = 0;
        _party = default;
        return true;
    }

    private bool WatchParty(Frame frame, Scene scene, RunContext run, CancellationToken cancel,
        bool visible, bool bossBar)
    {
        long now = run.NowMs;
        if (!visible) _missingSlots = 0;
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
            var (a, b, c) = PartyHealth.Read(frame);
            bool wipe = _party.SuspectWipe(a, b, c);
            if (FallenParty == 0 && _party.Partial(_retryAfter))
            {
                if (_missingSlots != _party.Fallen)
                {
                    _missingSlots = _party.Fallen;
                    _partialAt = frame.CapturedMs;
                    _partialFrame = frame.Sequence;
                }
                else if (frame.Sequence != _partialFrame && frame.CapturedMs - _partialAt >= 320)
                {
                    FallenParty = _missingSlots;
                    _missingSlots = 0;
                    Interrupt(run, "farm.partialDeath");
                    _recovering = true;
                    _battleStart = _wipeUntil = 0;
                    return true;
                }
            }
            else _missingSlots = 0;
            if (!wipe) _wipeUntil = 0;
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
