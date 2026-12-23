using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

internal static class MarkerSearch
{
    // Scores are indexed by template top left. Allow for the subsequent full-resolution refinement.
    internal static void Limit(Mat scores, MarkerGeometry view, PixelRect roi, Mat template, int step)
    {
        using var mask = new Mat(scores.Size(), MatType.CV_8UC1, Scalar.All(255));
        var center = new Point((view.X - roi.X - template.Width * .5) / step,
            (view.Y - roi.Y - template.Height * .5) / step);
        var axes = new Size(Math.Ceiling(view.A / step) + 5, Math.Ceiling(view.B / step) + 5);
        Cv2.Ellipse(mask, center, axes, 0, 0, 360, Scalar.All(0), -1);
        scores.SetTo(Scalar.All(-1), mask);
    }
}
