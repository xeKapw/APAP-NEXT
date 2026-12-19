using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record Settings(
    DeviceOptions Device, Dictionary<string, string> Bindings, string GameLocale = "zh-CN",
    string UiLocale = "zh-CN", bool Developer = false, bool AutoRestart = false, string GameExe = "",
    string CatalogUrl = "", double TurnPixelsPerDegree = 3.2, double MiniPixelsPerMeter = 1 / Vision.MiniSearch.DefaultScale,
    double MoveMetersPerSecond = 6.5, bool ShowPreview = true,
    bool SwitchParty = true, double SwitchSeconds = 3, string PartyKeys = "1,2,3",
    bool AutoElevate = true, int RouteRetries = 2, int ReviewMeters = 50,
    string OcrEngine = "windows", bool ExcludeFirstCore = false, string GamePriority = "original")
{
    public TurnProfile TurnProfile() => new(Device.ProcessName.Trim().ToUpperInvariant(),
        Device.Input?.Turn ?? InputChannel.SendInput, TurnPixelsPerDegree);

    public static Settings Defaults() => new(
        new(ProcessName: "AzurPromilia", Input: new()),
        new()
        {
            ["forward"] = "W", ["backward"] = "S", ["left"] = "A", ["right"] = "D",
            ["interact"] = "F", ["map"] = "M", ["menu"] = "Escape", ["rewards"] = "F5", ["jump"] = "Space",
            ["descend"] = "Ctrl"
        });

    public Settings Normalize()
    {
        var defaults = Defaults();
        var bindings = defaults.Bindings;
        foreach (string semantic in bindings.Keys.ToArray())
        {
            string? key = Bindings?.GetValueOrDefault(semantic);
            if (!string.IsNullOrWhiteSpace(key)) bindings[semantic] = key.Trim();
        }
        var options = Device ?? defaults.Device;
        string stop = string.IsNullOrWhiteSpace(options.StopKey) ? defaults.Device.StopKey : options.StopKey.Trim();
        if (string.Equals(bindings["forward"], bindings["backward"], StringComparison.OrdinalIgnoreCase))
            throw new DataError("settings.directionConflict");
        string partyKeys = PatrolRotation.NormalizeKeys(PartyKeys);
        // Keep older custom bindings intact when a preset party slot is already in use.
        bool conflict = partyKeys.Split(',').Intersect(bindings.Values.Append(stop)).Any();
        return this with
        {
            Device = options with
            {
                Input = options.Input ?? new(),
                ProcessName = string.IsNullOrWhiteSpace(options.ProcessName) ? defaults.Device.ProcessName : options.ProcessName.Trim(),
                StopKey = stop
            },
            Bindings = bindings, CatalogUrl = CatalogUrl?.Trim() ?? "", GameExe = GameExe?.Trim() ?? "",
            GameLocale = System.Globalization.CultureInfo.GetCultureInfo(GameLocale ?? "zh-CN").Name,
            UiLocale = "zh-CN", TurnPixelsPerDegree = Math.Clamp(TurnPixelsPerDegree, .1, 100),
            MiniPixelsPerMeter = Math.Clamp(MiniPixelsPerMeter, .01, 100),
            MoveMetersPerSecond = Math.Clamp(MoveMetersPerSecond, .5, 100),
            SwitchParty = SwitchParty && !conflict, PartyKeys = partyKeys,
            SwitchSeconds = PatrolRotation.NormalizeSeconds(SwitchSeconds),
            RouteRetries = Math.Clamp(RouteRetries, 0, 5), ReviewMeters = Math.Clamp(ReviewMeters, 10, 1000),
            OcrEngine = OcrEngine is "windows" or "hybrid" or "onnx" ? OcrEngine : "windows",
            GamePriority = ProcessTuning.Priority(GamePriority) != 0 ? GamePriority : "original"
        };
    }
}

public sealed record GameAssets(string VisualRoot, string? ModelRoot, PageGraph Pages,
    AtlasInfo Atlas, string? MapPath, NavMeshPack? NavMesh = null)
{
    internal KiboSite[] Teleports { get; init; } = [];
    internal string? TerrainCache { get; init; }

    public Vision.MapLocator OpenLocator(Settings settings) =>
        new(MapPath ?? throw new DataError("atlas.required"), Atlas.MetersPerPixel,
            1 / settings.MiniPixelsPerMeter, TerrainCache);
}
