using System.Diagnostics.CodeAnalysis;
using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

/// <summary>Shared farm templates, scaled once for each detector that reads them.</summary>
internal sealed class FarmTemplates : IDisposable
{
    private static readonly double[] NameplateScales = [0.58, 0.68, 0.78, 0.9, 1.02, 1.18];
    private readonly List<Mat> _owned = [];

    private static string Root => Path.Combine(AppContext.BaseDirectory, "content", "games", GameLibrary.GameId);
    public static string Folder => Path.Combine(Root, "farm_shiny");
    private readonly string? _localized;

    /// <summary>The special kibo icon, shared with patrol.</summary>
    public SpecialIcon Special { get; } = new();
    public (Mat Pattern, double Scale)[] Nameplates { get; }
    public Mat? WheelHeader { get; }
    public Mat? WheelBadge { get; }
    public Mat? ComboEdge { get; }
    public Mat? ComboInk { get; }
    public Mat? BreakInk { get; }
    public Mat? BreakEdge { get; }

    /// <param name="locale">
    /// The game client's language. Templates that show words are looked up under it first;
    /// they differ between clients. The other templates are the same for every client.
    /// </param>
    public FarmTemplates(string locale)
    {
        _localized = string.IsNullOrEmpty(locale) || locale.Length > 35 || locale.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')
            ? null : Path.Combine(Root, "visual", GameLibrary.ResourceLocale(locale), "farm_shiny");
        var plates = new List<(Mat, double)>();
        if (Own(Read("enemy-level-badge.png", ImreadModes.Grayscale, localized: true)) is { } level)
        {
            foreach (double scale in NameplateScales)
            {
                int width = Math.Max(10, (int)Math.Round(level.Width * scale, MidpointRounding.AwayFromZero));
                int height = Math.Max(8, (int)Math.Round(level.Height * scale, MidpointRounding.AwayFromZero));
                var pattern = new Mat();
                Cv2.Resize(level, pattern, new Size(width, height), 0, 0, InterpolationFlags.Area);
                plates.Add((Keep(pattern), scale));
            }
        }
        Nameplates = [.. plates];
        WheelHeader = Own(Read("mount-wheel-title.png", ImreadModes.Grayscale, localized: true));
        WheelBadge = Own(Read("flying-mount-badge.png", ImreadModes.Color));
        using var prompt = Read(Path.Combine(Root, "icons", "common", "break-prompt.png"), ImreadModes.Unchanged);
        if (prompt != null)
        {
            // The v92 alpha is the white glyph itself. A normalized correlation on
            // just those white pixels has zero variance, so keep its dark surround.
            if (prompt.Channels() == 4)
            {
                BreakInk = Keep(new Mat());
                Cv2.ExtractChannel(prompt, BreakInk, 3);
            }
            else BreakInk = Keep(BreakPrompt.Ink(prompt));
            BreakEdge = Keep(ComboLabel.Edges(prompt));
        }
        // The frame is already 1920 x 1080, so the label keeps its captured size.
        if (Own(Read("combo-counter.png", ImreadModes.Color, localized: true)) is { } combo)
        {
            ComboEdge = Keep(ComboLabel.Edges(combo));
            ComboInk = Keep(ComboLabel.Ink(combo));
        }
    }

    private Mat Keep(Mat image)
    {
        _owned.Add(image);
        return image;
    }

    /// <summary>Takes ownership of an image and returns it, so callers can keep chaining.</summary>
    [return: NotNullIfNotNull(nameof(image))]
    private Mat? Own(Mat? image)
    {
        if (image is not null) Keep(image);
        return image;
    }

    /// <summary>The caller owns the result.</summary>
    private Mat? Read(string file, ImreadModes mode, bool localized = false)
    {
        string path = Path.Combine(Folder, file);
        if (localized && _localized is { } folder && File.Exists(Path.Combine(folder, file))) path = Path.Combine(folder, file);
        if (!File.Exists(path)) return null;
        using var image = Cv2.ImRead(path, mode);
        return image.Empty() ? null : image.Clone();
    }

    public void Dispose()
    {
        foreach (Mat image in _owned) image.Dispose();
        _owned.Clear();
        Special.Dispose();
    }
}
