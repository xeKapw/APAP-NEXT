using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record TurnProfile(string Process, InputChannel Channel, double Initial);
public sealed record TurnEstimate(TurnProfile Profile, double? Learned);

/// <summary>Only completed measurements survive route changes. The engine is the sole writer.</summary>
public sealed class TurnCalibration
{
    private const double Min = 1.5, Max = 80;
    private readonly List<double> _samples = new(8);
    private volatile TurnEstimate _estimate;
    public TurnEstimate Estimate => _estimate;
    public double PixelsPerDegree { get; private set; }

    public TurnCalibration(TurnProfile profile, TurnEstimate? saved = null)
    {
        double? restored = saved?.Profile == profile && saved.Learned is >= Min and <= Max ? saved.Learned : null;
        _estimate = new(profile, restored);
        PixelsPerDegree = restored ?? Math.Clamp(profile.Initial, Min, Max);
        if (restored.HasValue)
        {
            _samples.Add(restored.Value);
            _samples.Add(restored.Value);
        }
    }

    // Reject noise, reversed motion and unconfirmed outliers before publishing a durable value.
    public bool Observe(int pixels, double degrees)
    {
        if (!double.IsFinite(degrees) || Math.Abs(degrees) < 4 || Math.Abs((double)pixels) < 15 ||
            Math.Sign(degrees) != Math.Sign(pixels)) return false;
        double measured = pixels / degrees;
        if (measured is < Min or > Max) return false;
        bool calibrated = _estimate.Learned.HasValue;
        if (calibrated && measured / PixelsPerDegree is < .45 or > 2.2) return false;
        if (_samples.Count == 8) _samples.RemoveAt(0);
        _samples.Add(measured);

        Span<double> sorted = stackalloc double[_samples.Count];
        _samples.CopyTo(sorted);
        sorted.Sort();
        double median = sorted[sorted.Length / 2];
        int count = 0;
        foreach (double value in sorted)
            if (Math.Abs(value - median) <= median * .25) sorted[count++] = value;

        if (count < 2 && !calibrated)
        {
            // One observation can help the next turn, but must not become a saved calibration.
            PixelsPerDegree += .75 * (measured - PixelsPerDegree);
            return true;
        }
        if (count < 2) return true;
        double target = (sorted[(count - 1) / 2] + sorted[count / 2]) / 2;
        double next = calibrated
            ? Math.Clamp(PixelsPerDegree + .30 * (target - PixelsPerDegree), PixelsPerDegree * .8, PixelsPerDegree * 1.2)
            : target;
        PixelsPerDegree = Math.Clamp(next, Min, Max);
        if (!calibrated || Math.Abs(PixelsPerDegree - _estimate.Learned!.Value) >= .01)
            _estimate = new(_estimate.Profile, PixelsPerDegree);
        return true;
    }
}
