using Apap.Core;

namespace Apap.Games.AzurPromilia;

internal sealed class PageRecovery
{
    private long? _firstSequence;
    private long _until;

    public void Reset() => (_firstSequence, _until) = (null, 0);

    public void Begin(long now, long sequence)
    {
        _firstSequence = sequence;
        _until = now + 1200;
    }

    public bool Waiting(long now, long sequence)
    {
        if (_firstSequence == null) return false;
        // A static window may not produce a second frame.
        if (now < _until && sequence == _firstSequence) return true;
        Reset();
        return false;
    }

    // Only inspect an unclassified page. Ignore the edge HUD (latency and UID).
    public static bool Black(Frame frame)
    {
        var r = frame.Content.Intersect(new(0, 0, frame.Width, frame.Height));
        return Black(frame.Pixels, frame.Stride, r);
    }

    internal static bool Black(ReadOnlySpan<byte> p, int stride, PixelRect r)
    {
        if (r.Width < 32 || r.Height < 18) return false;
        int bright = 0;
        for (int y = 1; y < 18; y++)
        for (int x = 1; x < 32; x++)
        {
            int i = (r.Y + y * r.Height / 18) * stride + (r.X + x * r.Width / 32) * 4;
            if ((p[i] > 16 || p[i + 1] > 16 || p[i + 2] > 16) && ++bright > 5) return false;
        }
        return true;
    }
}
