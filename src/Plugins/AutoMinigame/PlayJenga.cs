using Apap.Core;
using Apap.Games.AzurPromilia.Minigames;

namespace Apap.Plugins.AutoMinigame;

/// <summary>
/// 祖赞卡之梯：观测悬挂图腾，预测着陆时的塔顶，按新帧核实放置结果并重新对准。
/// 对应 ok-ap-main auto_jenga_task._place_totems 的状态机移植；这里的每帧调用替代原 TriggerTask 的循环取帧。
/// 任务内时间统一使用毫秒（run.NowMs / Frame.CapturedMs，同为 Environment.TickCount64 单调时钟），
/// 传给 JengaPlayer 的模型时间显式除以 1000（模型保持原算法秒制）。
/// </summary>
public sealed partial class AutoMinigameTask
{
    // HUD 消失后的完成确认：原常驻 TriggerTask 会立即重入，APAP 的一次性活动必须判定本轮结束。
    private const long JengaAbsentMs = 2500;
    private JengaPlayer? _jengaPlayer;
    private bool _jengaSession;
    private long _jengaCaptureId;
    private int _jengaWidth, _jengaHeight;
    private long _jengaChangedAtMs;
    private long _jengaLastObservedMs = long.MinValue;
    private byte[]? _jengaLastPixels;
    private long _jengaMissingSinceMs;
    private long _jengaInactiveSinceMs;
    private Frame? _jengaPendingFrame;
    private JengaPiece? _jengaPendingPiece;
    private long _jengaPendingReleasedMs;
    private readonly Dictionary<string, int> _jengaVotes = [];
    private double _jengaInputLead = 0.045;

    private static JengaPlayer NewJengaPlayer() =>
        new(maxDelay: 0.4, greedyHighSway: true, greedyRelease: true);

    // 对应原 frame[::8, ::8, :3]：只比较原始分辨率 BGR 的每 8 像素采样。
    private static byte[] JengaSample(Frame frame)
    {
        int rows = (frame.Height + 7) / 8, columns = (frame.Width + 7) / 8;
        var sample = new byte[rows * columns * 3];
        ReadOnlySpan<byte> pixels = frame.Pixels;
        int target = 0;
        for (int y = 0; y < frame.Height; y += 8)
        {
            for (int x = 0; x < frame.Width; x += 8)
            {
                int offset = y * frame.Stride + x * 4;
                sample[target++] = pixels[offset];
                sample[target++] = pixels[offset + 1];
                sample[target++] = pixels[offset + 2];
            }
        }
        return sample;
    }

    private void ClearJengaPending()
    {
        _jengaPendingFrame?.Dispose();
        _jengaPendingFrame = null;
        _jengaPendingPiece = null;
        _jengaPendingReleasedMs = 0;
    }

    private void BeginJenga(Frame frame, RunContext run)
    {
        game.Minigames.Jenga.ResetTracking(clearLearned: true);
        _jengaPlayer = NewJengaPlayer();
        // 原配置 _input_lead_ms 的同一语义：秒制，限制在 [0, 0.15]。
        _jengaInputLead = Math.Clamp(job.InputDelayMs / 1000.0, 0.0, 0.15);
        _jengaCaptureId = frame.CaptureId;
        _jengaWidth = frame.Width;
        _jengaHeight = frame.Height;
        _jengaChangedAtMs = run.NowMs;
        _jengaLastPixels = null;
        _jengaLastObservedMs = long.MinValue;
        _jengaMissingSinceMs = 0;
        _jengaInactiveSinceMs = 0;
        _jengaVotes.Clear();
        ClearJengaPending();
        _jengaSession = true;
    }

    // 对应原 finally / 每次 _place_totems 入口的 reset_tracking(clear_learned=True) 与松键。
    // 按键是 40 ms 的有限 Hold，由输入线程的到期释放负责，不在这里伪造按键状态。
    private void EndJenga()
    {
        game.Minigames.Jenga.ResetTracking(clearLearned: true);
        _jengaSession = false;
        _jengaPlayer = null;
        ClearJengaPending();
        _jengaVotes.Clear();
        _jengaLastPixels = null;
        _jengaLastObservedMs = long.MinValue;
        _jengaChangedAtMs = 0;
        _jengaMissingSinceMs = 0;
    }

    private void ResetJenga()
    {
        game.Minigames.Jenga.ResetTracking(clearLearned: true);
        _jengaSession = false;
        _jengaPlayer = null;
        ClearJengaPending();
        _jengaVotes.Clear();
        _jengaCaptureId = 0;
        _jengaWidth = _jengaHeight = 0;
        _jengaChangedAtMs = 0;
        _jengaLastObservedMs = long.MinValue;
        _jengaLastPixels = null;
        _jengaMissingSinceMs = 0;
        _jengaInactiveSinceMs = 0;
        _jengaInputLead = 0.045;
    }

    private async ValueTask<StepResult> PlayJengaAsync(Frame frame, RunContext run, CancellationToken cancel)
    {
        long capturedMs = run.NowMs;
        var detector = game.Minigames.Jenga;
        if (!detector.IsActive(frame))
        {
            // 原 _place_totems 在 HUD 消失时 break，由常驻 trigger 下一轮重新识别。
            // APAP 一次性活动没有 resident 调度：结束会话，短暂确认后视为本轮完成；期间 HUD 恢复则重新开始。
            if (_jengaSession) EndJenga();
            if (_jengaInactiveSinceMs == 0) _jengaInactiveSinceMs = capturedMs;
            return capturedMs - _jengaInactiveSinceMs >= JengaAbsentMs
                ? StepResult.Done : StepResult.Continue;
        }
        _jengaInactiveSinceMs = 0;
        if (!_jengaSession) BeginJenga(frame, run);
        else if (frame.CaptureId != _jengaCaptureId || frame.Width != _jengaWidth || frame.Height != _jengaHeight)
        {
            // 原 _capture_context 或 frame.shape 变化会结束本次 _place_totems；触发循环下一帧重新识别。
            EndJenga();
            return StepResult.Continue;
        }
        long observedMs = frame.CapturedMs;
        long ageMs = capturedMs - observedMs;
        if (ageMs > 1000)
        {
            EndJenga();
            // captured - started > 1.0 的原门限（采集过旧）
            return StepResult.Continue;
        }
        byte[] pixels = JengaSample(frame);
        if (ageMs is < -10 or > 180 || observedMs <= _jengaLastObservedMs)
        {
            // 绝不能把陈旧帧重新标记为新鲜观测。
            if (capturedMs - _jengaChangedAtMs > 300)
            {
                EndJenga();
                return StepResult.Continue;
            }
            return StepResult.Continue;
        }
        _jengaLastObservedMs = observedMs;
        if (_jengaLastPixels != null && pixels.AsSpan().SequenceEqual(_jengaLastPixels))
        {
            if (capturedMs - _jengaChangedAtMs > 300)
            {
                EndJenga();
                return StepResult.Continue;
            }
            return StepResult.Continue;
        }
        _jengaChangedAtMs = capturedMs;
        _jengaLastPixels = pixels;

        if (_jengaPendingFrame != null && _jengaPendingPiece != null)
        {
            string? result = detector.PlacementResult(frame);
            if (!string.IsNullOrEmpty(result))
                _jengaVotes[result] = _jengaVotes.GetValueOrDefault(result) + 1;
            int votes = string.IsNullOrEmpty(result) ? 0 : _jengaVotes.GetValueOrDefault(result);
            if (votes < 2)
            {
                if (capturedMs - _jengaPendingReleasedMs < 2500) return StepResult.Continue;
                result = null;
            }
            bool confirmed = result is "perfect" or "good";
            detector.Learn(_jengaPendingFrame, _jengaPendingPiece, placementConfirmed: confirmed);
            if (confirmed) _jengaPlayer?.ConfirmPlacement();
            // 丢失 F 时旧图腾仍在运动；从零拟合下一次安全窗口。
            else _jengaPlayer = NewJengaPlayer();
            ClearJengaPending();
            _jengaMissingSinceMs = 0;
            return StepResult.Continue;
        }

        JengaObservation? observation = detector.Detect(frame);
        // 原 now = time.perf_counter()，在 detect 之后取值
        long nowMs = run.NowMs;
        var player = _jengaPlayer!;
        if (observation == null)
        {
            if (_jengaMissingSinceMs == 0) _jengaMissingSinceMs = nowMs;
            else if (nowMs - _jengaMissingSinceMs >= 2 * Math.PI / 1.6 * 1000)
            {
                // 中断或漏放后，旧的类别/高度约束不能永远隐藏真正的承接面。
                detector.ResetTracking();
                _jengaPlayer = NewJengaPlayer();
                _jengaMissingSinceMs = nowMs;
                return StepResult.Continue;
            }
            return StepResult.Continue;
        }
        _jengaMissingSinceMs = 0;
        bool ready = player.Update(observation, observedMs / 1000.0, nowMs / 1000.0, _jengaInputLead);
        if (player.HorizontalGeometry is { } geometry)
            detector.PixelsPerUnit = geometry.Amplitude / 1.25;
        if (!ready) return StepResult.Continue;

        double releaseAtMs = nowMs + player.ReleaseDelay * 1000.0;
        double deadlineMs = releaseAtMs + 15.0;
        // 错过截止的预测绝不能迟按
        if (run.NowMs > deadlineMs) return StepResult.Continue;
        double remainingMs = releaseAtMs - run.NowMs;
        if (remainingMs > 0)
            await Task.Delay(TimeSpan.FromMilliseconds(remainingMs), cancel).ConfigureAwait(false);
        if (run.NowMs > deadlineMs) return StepResult.Continue;
        cancel.ThrowIfCancellationRequested();
        Frame? source = frame.Retain();
        if (source == null) return StepResult.Continue;

        // 原 _drop 是约 40 ms 的物理脉冲并随后释放；Hold 的 DurationMs 由输入线程到期释放。
        run.Send(new InputAction(InputKind.Hold, Key("interact"), 40));
        long releasedMs = run.NowMs + 40;
        player.MarkReleased(releasedMs / 1000.0, observation.Carried);
        _jengaPendingFrame?.Dispose();
        _jengaPendingFrame = source;
        _jengaPendingPiece = observation.Carried;
        _jengaPendingReleasedMs = releasedMs;
        _jengaVotes.Clear();
        return StepResult.Continue;
    }
}
