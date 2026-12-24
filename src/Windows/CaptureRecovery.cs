namespace Apap.Windows;

internal static class CaptureRecovery
{
    public const int TimeoutMs = 1800;
    public static long DelayMs(int failures) => 15000L << Math.Clamp(failures, 0, 3);

    // The two capture surfaces run concurrently. Neither a late present nor an older
    // in-flight PrintWindow request should move the published stream back in time.
    public static bool Fresh(long sequence, long captured, long lastSequence, long lastCaptured, long now) =>
        sequence > lastSequence && captured >= lastCaptured && now - captured is >= 0 and < 500;
}
