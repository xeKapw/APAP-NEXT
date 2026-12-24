using Apap.Core;
using Apap.Games.AzurPromilia.Minigames;

namespace Apap.Plugins.AutoMinigame;

public sealed partial class AutoMinigameTask
{
    // 与原 TreasureUnlockGameplayMixin.default_config 完全一致的默认参数。
    private const int TreasureCalibrationStableFrames = 5;
    private const int TreasureCalibrationTolerance = 3;
    private const long TreasureCalibrationTimeoutMs = 8000;
    private const long TreasureDisappearConfirmMs = 350;
    private const long TreasureDisappearTimeoutMs = 3000;
    private const double TreasureBandPresentThreshold = 0.15;
    private const long TreasureCompletionConfirmMs = 2500;
    private const int TreasureClickRetryLimit = 3;
    private const long TreasureKeyMissingTimeoutMs = 3000;
    private const long TreasureAttemptTimeoutMs = 25000;
    private const long TreasureDetectIntervalMs = 80;
    private const long TreasureClickRetryIntervalMs = 350; // max(0.15, settle=0.35)
    // 原触发任务没有这个值：APAP 是单次活动，界面在 WAIT 状态消失时用它结束本轮。
    private const long TreasureWaitMissingMs = 1800;

    private enum TreasurePhase
    {
        WaitTreasure, CalibratingBands, Unlocking, ClickingBand, CompletionCheck, Finished
    }

    private TreasurePhase _treasurePhase = TreasurePhase.WaitTreasure;
    private List<MinigameBand> _treasureCalibrated = [], _treasureActive = [], _treasureCalibPrev = [];
    private int _treasureCalibStreak;
    private long _treasureCalibStartedAt, _treasureAttemptStartedAt, _treasureLastStepAt;
    private long? _treasureCompletionCleanSince, _treasureKeyMissingSince;
    private Dictionary<int, int> _treasureClickFailures = [];
    private long _treasureWaitMissingSince;

    // _click_band 内层循环的逐帧状态（外层 APAP 循环每次调用 AdvanceAsync 视为一次取帧）。
    private MinigameBand? _treasureClickBand;
    private long? _treasureClickHiddenSince;
    private long _treasureClickRetryAt, _treasureClickStartedAt;

    private async ValueTask<StepResult> PlayTreasureAsync(Frame frame, RunContext run, CancellationToken cancel)
    {
        await Task.CompletedTask;
        cancel.ThrowIfCancellationRequested();
        long now = run.NowMs;

        if (_treasurePhase == TreasurePhase.Finished) return StepResult.Done;

        // 原 _unlock_chest 每次 _step 后 sleep(0.08)；_click_band 的内层循环是 sleep(0.04)，
        // 所以只在非点击确认阶段套用 80ms 的节奏，点击确认阶段跟随 APAP 的每帧循环。
        if (_treasurePhase != TreasurePhase.ClickingBand)
        {
            if (_treasureLastStepAt != 0 && now - _treasureLastStepAt < TreasureDetectIntervalMs)
                return StepResult.Continue;
            _treasureLastStepAt = now;
            if (_treasurePhase != TreasurePhase.WaitTreasure && _treasureAttemptStartedAt != 0 &&
                now - _treasureAttemptStartedAt > TreasureAttemptTimeoutMs)
            {
                // _unlock_chest 的 25 秒预算耗尽：原任务结束本次尝试并重置，触发任务稍后再来。
                ResetTreasureAttempt();
                run.Status("minigame.treasure");
                return StepResult.Continue;
            }
        }

        var read = game.Minigames.Treasure.Read(frame);
        return _treasurePhase switch
        {
            TreasurePhase.WaitTreasure => StepTreasureWait(read, run, now),
            TreasurePhase.CalibratingBands => StepTreasureCalibrate(read, frame.Width, frame.Height, run, now),
            TreasurePhase.Unlocking => StepTreasureUnlock(frame, read, run, now),
            TreasurePhase.ClickingBand => StepTreasureClick(frame, read, run, now),
            TreasurePhase.CompletionCheck => StepTreasureCompletion(frame, read, run, now),
            _ => StepResult.Done
        };
    }

    // ── WAIT_TREASURE ───────────────────────────────────────

    private StepResult StepTreasureWait(TreasureVision.TreasureRead read, RunContext run, long now)
    {
        if (!read.Visible)
        {
            // 原触发任务会留在 WAIT 等下一次触发；APAP 活动只有一次识别，
            // 因此界面持续不在时结束本轮（保留旧 Play 的 1.8 秒退出确认）。
            if (_treasureWaitMissingSince == 0) _treasureWaitMissingSince = now;
            return now - _treasureWaitMissingSince >= TreasureWaitMissingMs
                ? StepResult.Done : StepResult.Continue;
        }
        _treasureWaitMissingSince = 0;
        _treasurePhase = TreasurePhase.CalibratingBands;
        _treasureCalibPrev = [];
        _treasureCalibStreak = 0;
        _treasureCalibStartedAt = now;
        _treasureAttemptStartedAt = now;
        run.Status("minigame.treasure.calibrate");
        return StepResult.Continue;
    }

    // ── CALIBRATING_BANDS ───────────────────────────────────

    private StepResult StepTreasureCalibrate(TreasureVision.TreasureRead read, int frameWidth, int frameHeight,
        RunContext run, long now)
    {
        if (now - _treasureCalibStartedAt > TreasureCalibrationTimeoutMs)
        {
            ResetTreasureAttempt();
            run.Status("minigame.treasure");
            return StepResult.Continue;
        }

        var bands = read.Bands;
        if (bands.Count == 0)
        {
            _treasureCalibStreak = 0;
            _treasureCalibPrev = [];
            return StepResult.Continue;
        }

        int tolerance = TreasureVision.ScaleDistance(TreasureCalibrationTolerance, frameWidth, frameHeight);
        if (SameTreasureLayout(_treasureCalibPrev, bands, tolerance))
        {
            _treasureCalibStreak += 1;
        }
        else
        {
            _treasureCalibStreak = 1;
            _treasureCalibPrev = [.. bands];
        }

        if (_treasureCalibStreak >= TreasureCalibrationStableFrames)
        {
            // 校准结果就是后续唯一的位置基准；开锁阶段不再重建这些 bbox。
            _treasureCalibrated = [.. bands];
            _treasureActive = [.. bands];
            _treasureClickFailures.Clear();
            _treasurePhase = TreasurePhase.Unlocking;
            run.Status("minigame.treasure.unlock");
        }
        return StepResult.Continue;
    }

    /// <summary>连续两帧的条带布局是否一致（数量 + 逐条 Y/高度/X，原实现不比较宽度）。</summary>
    private static bool SameTreasureLayout(List<MinigameBand> previous, List<MinigameBand> current, int tolerance)
    {
        if (previous.Count == 0 || previous.Count != current.Count) return false;
        for (int i = 0; i < previous.Count; i++)
        {
            var before = previous[i];
            var after = current[i];
            if (Math.Abs(before.Y - after.Y) > tolerance) return false;
            if (Math.Abs(before.Height - after.Height) > tolerance) return false;
            if (Math.Abs(before.X - after.X) > tolerance) return false;
        }
        return true;
    }

    // ── UNLOCKING ───────────────────────────────────────────

    private StepResult StepTreasureUnlock(Frame frame, TreasureVision.TreasureRead read, RunContext run, long now)
    {
        if (_treasureActive.Count == 0)
        {
            EnterTreasureCompletion(run);
            return StepResult.Continue;
        }

        var key = read.Key;
        if (key is null)
        {
            if (_treasureKeyMissingSince is null)
            {
                _treasureKeyMissingSince = now;
            }
            else if (now - _treasureKeyMissingSince.Value > TreasureKeyMissingTimeoutMs)
            {
                // 钥匙长时间不见：可能是已完成，也可能是界面关了。
                if (read.Icon is null)
                {
                    ResetTreasureAttempt();
                    run.Status("minigame.treasure");
                }
                else
                {
                    EnterTreasureCompletion(run);
                }
                return StepResult.Continue;
            }
            return StepResult.Continue;
        }

        _treasureKeyMissingSince = null;
        var band = TreasureVision.HitByCenterY(_treasureActive, TreasureVision.CenterOf(key.Value).Y);
        // 钥匙停在两条带之间，等它继续移动
        if (band is null) return StepResult.Continue;

        // 与 Python 一样在同一个 _step 内立刻进入 _click_band 的第一次迭代。
        _treasurePhase = TreasurePhase.ClickingBand;
        _treasureClickBand = band.Value;
        _treasureClickHiddenSince = null;
        _treasureClickRetryAt = 0;
        _treasureClickStartedAt = now;
        return StepTreasureClick(frame, read, run, now);
    }

    private void EnterTreasureCompletion(RunContext run)
    {
        _treasurePhase = TreasurePhase.CompletionCheck;
        _treasureCompletionCleanSince = null;
        _treasureKeyMissingSince = null;
        run.Status("minigame.treasure.complete");
    }

    // ── _click_band：逐帧确认消失 / 重试 / 失败轮转 ────────────

    private StepResult StepTreasureClick(Frame frame, TreasureVision.TreasureRead read, RunContext run, long now)
    {
        var band = _treasureClickBand!.Value;

        if (now - _treasureClickStartedAt >= TreasureDisappearTimeoutMs)
        {
            // 3 秒内没有确认消失：计入失败并回到 _step_unlock。
            OnTreasureClickFailed(band);
            EndTreasureClick(now);
            return StepResult.Continue;
        }

        bool present = game.Minigames.Treasure.Presence(frame, band) >= TreasureBandPresentThreshold;
        if (!present)
        {
            // 连续稳定消失才移出 active（动画 / 闪烁不能单帧判定）。
            if (_treasureClickHiddenSince is null)
            {
                _treasureClickHiddenSince = now;
            }
            else if (now - _treasureClickHiddenSince.Value >= TreasureDisappearConfirmMs)
            {
                _treasureActive.Remove(band);
                EndTreasureClick(now);
            }
            return StepResult.Continue;
        }

        _treasureClickHiddenSince = null;
        if (read.Icon is null || read.Key is null ||
            TreasureVision.HitByCenterY(new[] { band }, TreasureVision.CenterOf(read.Key.Value).Y) is null)
        {
            // 图标不在、钥匙丢了或钥匙已滑过本条带：直接返回 _step_unlock，不计失败。
            EndTreasureClick(now);
            return StepResult.Continue;
        }

        if (now >= _treasureClickRetryAt)
        {
            // 原 _click_band 用 band 的中心点击；Send 回执不参与业务判定。
            run.Send(new InputAction(InputKind.Click, From: TreasureVision.CenterOf(band)));
            _treasureClickRetryAt = now + TreasureClickRetryIntervalMs;
        }
        return StepResult.Continue;
    }

    private void EndTreasureClick(long now)
    {
        _treasurePhase = TreasurePhase.Unlocking;
        _treasureClickBand = null;
        _treasureClickHiddenSince = null;
        _treasureClickRetryAt = 0;
        _treasureClickStartedAt = 0;
        // 内层循环返回到外层后，原实现还要 sleep(0.08) 才做下一次 _step_unlock。
        _treasureLastStepAt = now;
    }

    private void OnTreasureClickFailed(MinigameBand band)
    {
        // 条带在校准结果中的序号作为稳定的失败计数 key（原 Box 的列表相等）。
        int index = _treasureCalibrated.IndexOf(band);
        int count = (_treasureClickFailures.TryGetValue(index, out int known) ? known : 0) + 1;
        _treasureClickFailures[index] = count;
        if (count < TreasureClickRetryLimit) return;

        _treasureClickFailures[index] = 0;
        int activeIndex = _treasureActive.IndexOf(band);
        if (activeIndex >= 0)
        {
            // 连续点到上限：移到队尾稍后再试，避免死磕一条带。
            _treasureActive.RemoveAt(activeIndex);
            _treasureActive.Add(band);
        }
    }

    // ── COMPLETION_CHECK ────────────────────────────────────

    private StepResult StepTreasureCompletion(Frame frame, TreasureVision.TreasureRead read, RunContext run, long now)
    {
        var remaining = new List<MinigameBand>();
        foreach (var band in _treasureCalibrated)
        {
            if (game.Minigames.Treasure.Presence(frame, band) >= TreasureBandPresentThreshold)
                remaining.Add(band);
        }

        if (remaining.Count > 0)
        {
            // 完成确认期间条带重现：恢复开锁，不能直接结束。
            _treasureActive = remaining;
            _treasureClickFailures.Clear();
            _treasurePhase = TreasurePhase.Unlocking;
            run.Status("minigame.treasure.unlock");
            return StepResult.Continue;
        }

        if (_treasureCompletionCleanSince is null)
        {
            _treasureCompletionCleanSince = now;
            return StepResult.Continue;
        }

        long clean = now - _treasureCompletionCleanSince.Value;
        if (clean < TreasureCompletionConfirmMs) return StepResult.Continue;

        // 条带是主判据；宝箱 UI 只作为“已退出开锁界面”的辅助信号，
        // 不能让常驻图标反过来阻塞完成（2 倍时长兜底）。
        bool iconGone = read.Icon is null;
        if (iconGone || clean >= TreasureCompletionConfirmMs * 2)
        {
            _treasurePhase = TreasurePhase.Finished;
            return StepResult.Done;
        }
        return StepResult.Continue;
    }

    // ── 重置 ────────────────────────────────────────────────

    private void ResetTreasure()
    {
        ResetTreasureAttempt();
        _treasureWaitMissingSince = 0;
        _treasureLastStepAt = 0;
    }

    /// <summary>回到 WAIT_TREASURE（原 _reset）。</summary>
    private void ResetTreasureAttempt()
    {
        _treasurePhase = TreasurePhase.WaitTreasure;
        _treasureCalibrated.Clear();
        _treasureActive.Clear();
        _treasureCalibPrev.Clear();
        _treasureCalibStreak = 0;
        _treasureCalibStartedAt = 0;
        _treasureCompletionCleanSince = null;
        _treasureKeyMissingSince = null;
        _treasureClickFailures.Clear();
        _treasureClickBand = null;
        _treasureClickHiddenSince = null;
        _treasureClickRetryAt = 0;
        _treasureClickStartedAt = 0;
        _treasureAttemptStartedAt = 0;
    }
}
