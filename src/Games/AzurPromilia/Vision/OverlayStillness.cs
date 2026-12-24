namespace Apap.Games.AzurPromilia.Vision;

// Compare against the last stable sample, not the preceding frame: slow pans accumulate.
public sealed class OverlayStillness
{
    private const int Columns = 128, Rows = 72;
    private readonly byte[] _reference = new byte[Columns * Rows];
    private readonly byte[] _sample = new byte[Columns * Rows];
    private long? _changedAt;
    private bool _initialized;

    public bool Waiting => _changedAt != null;
    public const int DebounceMs = 150;
    public static bool FreshAfterGesture(long captured, long until) => until == 0 ||
        until != long.MaxValue && captured >= until - DebounceMs;
    public bool Due(long now) => _changedAt is { } at && now - at >= 50;

    public void Reset()
    {
        _initialized = false;
        _changedAt = null;
    }

    public bool Ready(ReadOnlySpan<byte> pixels, int width, int height, int stride, long now)
    {
        int changed = 0;
        for (int row = 0; row < Rows; row++)
        {
            int offset = ((2 * row + 1) * height / (2 * Rows)) * stride;
            for (int col = 0; col < Columns; col++)
            {
                int p = offset + ((2 * col + 1) * width / (2 * Columns)) * 4;
                int index = row * Columns + col;
                byte value = (byte)((pixels[p] + 2 * pixels[p + 1] + pixels[p + 2]) / 4);
                _sample[index] = value;
                if (Math.Abs(_reference[index] - value) >= 8) changed++;
            }
        }
        // Ignore small animated markers and the cursor. A new map must also settle before locating.
        if (!_initialized || changed >= _sample.Length / 50)
        {
            _initialized = true;
            _sample.CopyTo(_reference, 0);
            _changedAt = now;
            return false;
        }
        if (Waiting && !Due(now)) return false;
        _changedAt = null;
        return true;
    }
}
