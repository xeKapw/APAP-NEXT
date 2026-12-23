using Apap.Games.AzurPromilia.Vision;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed record CombatSample(long Window, long Capture, int Width, int Height, CaptureMode Source,
    DetectionBox[] Boxes);

internal sealed partial class Workbench
{
    private Task _combatTask = Task.CompletedTask;
    private volatile CombatSample? _combatSample;
    internal CombatSample? CombatView => _combatSample;

    private async Task ObserveCombat()
    {
        var token = _overlayStop.Token;
        CombatOverlayReader? reader = null;
        (long, long, bool, bool) last = default;
        bool faulted = false;
        (string, string) profile = default;
        int delay = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
                if (_overlayOptions.Combat is not { Enabled: true } options)
                {
                    _combatSample = null;
                    reader?.Dispose();
                    reader = null;
                    last = default;
                    delay = 350;
                    continue;
                }
                // Keep one retained frame at most. A slow probe drops intervening frames.
                delay = options.Names ? 180 : 90;
                try
                {
                    var state = _device.Status;
                    using var frame = state.Foreground ? _device.Acquire() : null;
                    if (frame == null || frame.CaptureId != state.CaptureId)
                    {
                        last = default;
                        _combatSample = null;
                        continue;
                    }
                    var library = _library;
                    var config = (library.VisualRoot, _settings.GameLocale);
                    if (reader == null || config != profile)
                    {
                        reader?.Dispose();
                        reader = new(config.VisualRoot, config.GameLocale, library.ModelsPath, GameDevice.ReadTextAsync);
                        profile = config;
                        last = default;
                    }
                    var sample = (frame.CaptureId, frame.Sequence, options.Names, options.Unpaired);
                    if (last == sample) continue;
                    last = sample;
                    var boxes = reader.Read(frame, options.Names, options.Unpaired);
                    faulted = false;
                    _combatSample = boxes.Length == 0 ? null : new(frame.WindowId, frame.CaptureId,
                        frame.Width, frame.Height, frame.Source, boxes);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    _combatSample = null;
                    if (!faulted) NoteFault(error);
                    faulted = true;
                    reader?.Dispose();
                    reader = null;
                    delay = 1800;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { reader?.Dispose(); }
    }
}
