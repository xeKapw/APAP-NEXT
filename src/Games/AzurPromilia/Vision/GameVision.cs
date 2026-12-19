using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public sealed class GameVision : IDisposable
{
    private readonly ScreenRules rules;
    private readonly ReadText readText;
    private readonly string? modelRoot;
    private readonly PageGraph? graph;
    private readonly string ocrEngine;
    private LineReader? model;
    private bool modelLoaded;

    public GameVision(string visualRoot, string locale, ReadText readText, string? modelRoot = null,
        PageGraph? graph = null, string ocrEngine = "windows")
    {
        rules = ScreenRules.Load(visualRoot, locale);
        this.readText = readText;
        this.modelRoot = modelRoot;
        this.graph = graph;
        this.ocrEngine = ocrEngine is "windows" or "hybrid" or "onnx" ? ocrEngine : "windows";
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

    public async ValueTask<Scene> ObserveAsync(Frame frame, string? previousPage, string? targetPage,
        CancellationToken token, TeleportRead detail = TeleportRead.None, bool probeRevive = false)
    {
        token.ThrowIfCancellationRequested();
        using var analysis = new ScreenAnalysis(frame, rules, readText, Model, ocrEngine, graph);
        return await analysis.RecognizeAsync(previousPage, targetPage, token, detail, probeRevive).ConfigureAwait(false);
    }

    public (bool Locked, bool Combo)? ReadCombat(Frame frame) => CombatMarks.Read(frame, rules);
    public bool? ReadLockCrop(Frame frame) => CombatMarks.ReadLockCrop(frame, rules);

    public void Dispose()
    {
        model?.Dispose();
        rules.Dispose();
    }
}
