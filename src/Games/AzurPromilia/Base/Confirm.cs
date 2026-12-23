using Apap.Core;

namespace Apap.Games.AzurPromilia.Base;

/// <summary>Sliding window: a signal counts once it is seen in enough of the last frames.</summary>
public sealed class ConfirmTracker(int window = 4, int required = 3)
{
    private readonly Queue<bool> _history = new();
    private readonly int _window = Math.Max(1, window);
    private readonly int _required = Math.Clamp(required, 1, Math.Max(1, window));
    private int _hits;
    private long? _lastSample;

    public bool Push(bool detected)
    {
        _history.Enqueue(detected);
        if (detected) _hits++;
        if (_history.Count > _window && _history.Dequeue()) _hits--;
        return _hits >= _required;
    }

    public bool ConfirmCurrent(bool detected) => Push(detected) && detected;

    // Sample on the capture clock. Frames between samples neither vote nor
    // displace older evidence on high frame rate devices.
    public bool ConfirmCurrent(bool detected, long capturedMs, int spacingMs)
    {
        if (_lastSample is long last && capturedMs - last < spacingMs) return false;
        if (_hits != 0 || detected) _lastSample = capturedMs;
        return ConfirmCurrent(detected);
    }

    public void Reset()
    {
        _lastSample = null;
        _history.Clear();
        _hits = 0;
    }
}
