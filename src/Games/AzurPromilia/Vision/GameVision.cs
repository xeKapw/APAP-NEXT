using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public sealed partial class GameVision : IDisposable
{
    private readonly ScreenRules rules;
    internal bool Fury(Frame frame) => rules.Areas.TryGetValue("bossFury", out var zone) &&
        BossBar.Fury(frame, zone.Bounds(frame.Content), out _, out _, out _);
    private readonly ReadText readText;
    private readonly string? modelRoot;
    private readonly PageGraph? graph;
    private readonly string ocrEngine;
    private LineReader? model;
    private bool modelLoaded;
    private readonly MillLabels millLabels = new();
    private readonly ArrowTemplates? arrows;

    internal bool MillReady(Frame frame)
    {
        using var analysis = new ScreenAnalysis(frame, rules, readText, Model, ocrEngine, graph);
        return analysis.MillBasket() != null;
    }

    public GameVision(string visualRoot, string locale, ReadText readText, string? modelRoot = null,
        PageGraph? graph = null, string ocrEngine = "windows")
    {
        rules = ScreenRules.Load(visualRoot, locale);
        string arrowFile = Path.Combine(visualRoot, "..", "icons", "common", "player-arrow.png");
        if (!File.Exists(arrowFile))
            arrowFile = Path.Combine(AppContext.BaseDirectory, "content", "games", GameLibrary.GameId, "icons", "common", "player-arrow.png");
        // The bundled crop points south.
        arrows = ArrowTemplates.Open(arrowFile, 180);
        this.readText = readText;
        this.modelRoot = modelRoot;
        this.graph = graph;
        // The shared model has Traditional glyphs, but its accuracy on this client is unverified.
        this.ocrEngine = ocrEngine switch
        {
            "onnx" when locale == "zh-TW" => "hybrid",
            "onnx" or "hybrid" => ocrEngine,
            _ => "windows"
        };
    }

    private LineReader? Model()
    {
        if (ocrEngine == "windows") return null;
        if (!modelLoaded)
        {
            modelLoaded = true;
            model = LineReader.Open(modelRoot, rules);
        }
        return model;
    }

    internal ValueTask<IReadOnlyList<TextHit>> ReadHudText(Frame frame, PixelRect area, string locale, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ocrEngine == "onnx" && Model() is { } reader)
        {
            using var image = frame.View();
            if (reader.Read(image, area, token) is { Count: > 0 } hits) return ValueTask.FromResult(hits);
        }
        return readText(frame, area, locale, token);
    }

    public async ValueTask<Scene> ObserveAsync(Frame frame, string? previousPage, string? targetPage,
        CancellationToken token, TeleportRead detail = TeleportRead.None, bool probeRevive = false, bool millLocal = false,
        bool pendingCard = false)
    {
        token.ThrowIfCancellationRequested();
        bool local = millLocal && previousPage == "ap.mill" && targetPage == "ap.mill" && !probeRevive;
        if (!local) millLabels.Clear();
        using var analysis = new ScreenAnalysis(frame, rules, readText, Model, ocrEngine, graph, local ? millLabels : null, arrows);
        return await analysis.RecognizeAsync(previousPage, targetPage, token, detail, probeRevive, pendingCard).ConfigureAwait(false);
    }

    public (bool Locked, bool Combo)? ReadCombat(Frame frame) => CombatMarks.Read(frame, rules);
    public bool? ReadLockCrop(Frame frame) => CombatMarks.ReadLockCrop(frame, rules);
    internal OpenCvSharp.Point? Star1080(Frame frame) => CombatMarks.Star1080(frame, rules);

    public void Dispose()
    {
        model?.Dispose();
        arrows?.Dispose();
        rules.Dispose();
    }
}
