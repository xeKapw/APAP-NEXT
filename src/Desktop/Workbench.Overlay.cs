using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed record OverlayOptions(bool Enabled = false, bool Mini = true, bool Large = true,
    bool Locked = true, bool Special = true, bool Egg = true, int Size = 320, int Range = 400,
    int Opacity = 95, int Icon = 32, int Left = 20, int Bottom = 20,
    string[]? MiniLayers = null, string[]? LargeLayers = null, string Species = "", bool HideCollected = true,
    bool Planned = true, bool Trail = true, bool? LargeSpecial = null, bool? LargeEgg = null,
    string[]? SpeciesSlots = null, bool ShowAllSpecies = true, string[]? TrackedLayers = null)
{
    public OverlayOptions Normalize() => this with { Size = Math.Clamp(Size, 160, 640), Range = Math.Clamp(Range, 100, 1200),
        Icon = Math.Clamp(Icon, 16, 48), Opacity = Math.Clamp(Opacity, 30, 100), Species = "", SpeciesSlots = WikiMap.Slots(SpeciesSlots) };
}

internal sealed record OverlayPin(WorldPoint Position, string Layer, Discovery? Scan = null, WikiPoint? Wiki = null, bool Done = false);

// Keep a border around the visible square so movement normally only translates an immutable bitmap.
internal sealed class TerrainCache
{
    private GameAssets? _assets;
    private int _size, _range;
    private System.Windows.Media.Imaging.BitmapSource? _image;
    public WorldPoint Center { get; private set; }

    public System.Windows.Media.Imaging.BitmapSource? Read(AtlasTiles tiles, GameAssets assets, WorldPoint player, int range, int size)
    {
        int margin = size / 8;
        double step = (double)range / size;
        if (_image != null && ReferenceEquals(assets, _assets) && _size == size && _range == range &&
            Math.Max(Math.Abs(player.X - Center.X), Math.Abs(player.Y - Center.Y)) <= (margin - 1) * step)
        {
            tiles.TouchMiniMap(assets);
            return _image;
        }
        int edge = size + 2 * margin;
        _image = tiles.MiniMap(assets, player, step * edge, edge);
        Center = player;
        _size = size;
        _range = range;
        _assets = assets;
        return _image;
    }
}

internal sealed record OverlaySample(long Window, long Capture, int Width, int Height, CaptureMode Source,
    OverlayView View, System.Windows.Media.Imaging.BitmapSource? Terrain, OverlayPin[] Pins, OverlayOptions Options,
    RoutePlan? Plan = null, WorldPoint[]? Trail = null, WorldPoint? Target = null,
    IReadOnlyDictionary<string, System.Windows.Media.Imaging.BitmapSource>? Icons = null, WorldPoint? TerrainCenter = null);

internal sealed partial class Workbench
{
    private readonly CancellationTokenSource _overlayStop = new();
    private Task _overlayTask = Task.CompletedTask;
    private volatile OverlayOptions _overlayOptions = new();
    private volatile OverlaySample? _sample;
    private volatile string _overlayStatus = "";
    private string OverlayFile => Path.Combine(_root, "map-overlay.json");
    internal OverlayOptions DisplayOptions => _overlayOptions;
    internal OverlaySample? Sample => _sample;
    internal long Capture => _device.Status.CaptureId;
    internal bool Automating => _engine.Active;
    internal bool Patrolling => _engine.ActivePlugin == "patrol";
    private string WikiFile => Path.Combine(_root, "cache", "wiki-map.json");
    private string ProgressFile => Path.Combine(_root, "wiki-progress.json");
    private volatile WikiMap? _wiki;
    internal string[] SpeciesNames() => _wiki?.SpeciesNames() ?? [];
    private volatile HashSet<string> _collected = [];
    private int _downloadingWiki;

    internal bool CollectPin(OverlayPin pin)
    {
        if (pin.Scan is { } scan) return _journal.ReviewDiscovery(scan.Id, scan.MapId, "caught");
        if (pin.Wiki == null) return false;
        lock (_control)
        {
            var next = new HashSet<string>(_collected);
            if (pin.Done) next.Remove(pin.Wiki.Id);
            else next.Add(pin.Wiki.Id);
            JsonFile.Save(ProgressFile, next);
            _collected = next;
            return true;
        }
    }

    private async Task UpdateWiki(CancellationToken cancel)
    {
        if (Interlocked.Exchange(ref _downloadingWiki, 1) != 0) throw new DataError("atlas.busy");
        try
        {
            var map = await WikiDownload.Fetch(cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            JsonFile.Save(WikiFile, map);
            _wiki = map;
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            NoteFault(e);
            throw new DataError("hud.downloadError", e);
        }
        finally { Interlocked.Exchange(ref _downloadingWiki, 0); }
    }

    private static Dictionary<string, System.Windows.Media.Imaging.BitmapSource>? DecodeIcons(WikiMap map)
    {
        if (map.Icons == null) return null;
        var icons = new Dictionary<string, System.Windows.Media.Imaging.BitmapSource>();
        foreach (var (key, bytes) in map.Icons)
        {
            using var mat = OpenCvSharp.Cv2.ImDecode(bytes, OpenCvSharp.ImreadModes.Unchanged);
            if (mat.Empty() || mat.Width > 512 || mat.Height > 512 || mat.Channels() is not (3 or 4)) continue;
            int stride = (int)mat.Step();
            var image = System.Windows.Media.Imaging.BitmapSource.Create(mat.Width, mat.Height, 96, 96,
                mat.Channels() == 4 ? System.Windows.Media.PixelFormats.Bgra32 : System.Windows.Media.PixelFormats.Bgr24,
                null, mat.Data, stride * mat.Height, stride);
            image.Freeze();
            icons.Add(key, image);
        }
        return icons;
    }

    private void BindIdle() => _device.Configure(_overlayOptions.Enabled
        ? _settings.Device : new DeviceOptions(StopKey: _settings.Device.StopKey));

    private void LoadOverlay()
    {
        try { if (File.Exists(ProgressFile)) _collected = JsonFile.Read<HashSet<string>>(ProgressFile); }
        catch (Exception e) when (e is IOException or DataError or JsonException or UnauthorizedAccessException) { NoteFault(e); }
        try
        {
            if (File.Exists(WikiFile)) _wiki = JsonFile.Read<WikiMap>(WikiFile);
        }
        catch (Exception e) when (e is IOException or DataError or JsonException or UnauthorizedAccessException or OpenCvSharp.OpenCVException) { NoteFault(e); }
        try
        {
            if (File.Exists(OverlayFile))
            {
                var saved = JsonFile.Read<OverlayOptions>(OverlayFile);
                if (saved.SpeciesSlots == null && !string.IsNullOrWhiteSpace(saved.Species))
                {
                    var names = WikiMap.Suggestions(SpeciesNames(), saved.Species, []).Take(WikiMap.SlotCount).ToArray();
                    saved = saved with { ShowAllSpecies = false, SpeciesSlots = names.Length > 0 ? names : [saved.Species] };
                }
                _overlayOptions = saved.Normalize();
            }
        }
        catch (Exception e) when (e is IOException or DataError or JsonException or UnauthorizedAccessException) { NoteFault(e); }
        BindIdle();
        if (_overlayOptions.Enabled) _overlayTask = Task.Run(ObserveOverlay);
    }

    internal void SaveOverlay(OverlayOptions options, bool reset = false, Pixel? offset = null)
    {
        lock (_control)
        {
            if (_closed) return;
            var old = _overlayOptions;
            if (offset.HasValue) options = old;
            var next = options.Normalize() with { Left = reset ? 20 : offset?.X ?? old.Left,
                Bottom = reset ? 20 : offset?.Y ?? old.Bottom };
            JsonFile.Save(OverlayFile, next);
            _overlayOptions = next;
            if (!_engine.Active) BindIdle();
            if (next.Enabled && _overlayTask.IsCompleted) _overlayTask = Task.Run(ObserveOverlay);
        }
    }

    private static bool SameLayers(OverlayOptions a, OverlayOptions b, bool large) =>
        ReferenceEquals(a, b) || a.TrackedLayers == b.TrackedLayers && a.ShowAllSpecies == b.ShowAllSpecies && a.SpeciesSlots == b.SpeciesSlots && a.HideCollected == b.HideCollected &&
        (large ? (a.LargeEgg ?? a.Egg) == (b.LargeEgg ?? b.Egg) && (a.LargeSpecial ?? a.Special) == (b.LargeSpecial ?? b.Special) &&
            a.LargeLayers == b.LargeLayers : a.Egg == b.Egg && a.Special == b.Special && a.MiniLayers == b.MiniLayers);

    private async Task ObserveOverlay()
    {
        var token = _overlayStop.Token;
        OverlayReader? reader = null;
        GameAssets? assets = null;
        Settings? settings = null;
        long sequence = -1, capture = -1, revision = -1;
        OverlayPin[] pins = [];
        string? pinRegion = null;
        DateTime pinDay = default;
        WikiMap? lastMap = null;
        WikiMap? decoded = null;
        Dictionary<string, System.Windows.Media.Imaging.BitmapSource>? icons = null;
        HashSet<string>? lastDone = null;
        bool wasLarge = false;
        bool wasPatrol = false;
        RunState lastState = default;
        var trail = new PatrolTrail();
        var terrainCache = new TerrainCache();
        Route? planned = null;
        RoutePlan? plan = null;
        long lastRun = -1, lastCount = -1, lastPose = -1;
        OverlayView? view = null;
        OverlayOptions? prior = null;
        int delay = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
                var options = _overlayOptions;
                delay = options.Enabled ? 120 : 500;
                try
                {
                    var state = _device.Status;
                    using var frame = options.Enabled && state.Foreground ? _device.Acquire() : null;
                    if (!options.Enabled || !state.Foreground || frame == null ||
                        frame.CaptureId != state.CaptureId)
                    {
                        _sample = null;
                        if (!options.Enabled) _overlayStatus = "";
                        else if (!(options.Mini || options.Large)) _overlayStatus = "hud.none";
                        else if (!state.Foreground && _overlayStatus is not ("hud.error" or "atlas.required")) _overlayStatus = "hud.wait";
                        sequence = -1;
                        if (!options.Enabled && (reader != null || assets != null))
                        {
                            reader?.Dispose(); reader = null;
                            decoded = null; icons = null; lastCount = -1;
                            terrainCache = new();
                            pins = []; view = null; assets = null; lastMap = null;
                            planned = null; plan = null; trail = new();
                        }
                        continue;
                    }
                    var run = _engine.View(includeQueue: false, includeTrack: options.Trail && Patrolling,
                        knownCount: lastCount, knownRun: lastRun);
                    var library = _library;
                    bool active = run.State is RunState.Running or RunState.Paused;
                    var id = active ? _runMaps.GetValueOrDefault(run.RouteId) : null;
                    bool patrol = active && run.Plugin == "patrol";
                    if (patrol != wasPatrol)
                    {
                        wasPatrol = patrol;
                        _sample = null;
                        sequence = -1;
                    }
                    if (patrol && !options.Mini)
                    {
                        _sample = null;
                        _overlayStatus = "hud.suspended";
                        continue;
                    }
                    var route = patrol ? _patrolRoutes.GetValueOrDefault(run.RouteId) : null;
                    if (string.IsNullOrEmpty(id)) id = library.Atlas.Id;
                    if (reader == null || settings != _settings || capture != frame.CaptureId || assets?.Atlas.Id != id ||
                        (library.Atlas.Id == id && (library.Atlas != assets.Atlas || library.MapPath != assets.MapPath)))
                    {
                        _sample = null;
                        reader?.Dispose(); reader = null;
                        settings = _settings;
                        await _changes.WaitAsync(token).ConfigureAwait(false);
                        GameAssets? other = null;
                        try
                        {
                            assets = library.AssetsFor(id);
                            try { other = library.AssetsFor(id == "felis" ? "sprout-valley" : "felis"); }
                            catch (Exception e) when (e is DataError or IOException or JsonException or UnauthorizedAccessException) { NoteFault(e); }
                        }
                        finally { _changes.Release(); }
                        reader = new(assets, settings, GameDevice.ReadTextAsync, other);
                        reader.RegionChanging += () => _sample = null;
                        capture = frame.CaptureId;
                        sequence = revision = -1;
                    }
                    delay = view?.Map != null ? 32 : route != null ? 65 : view?.Player != null ? 85 : 150;
                    var map = _wiki;
                    if (map != null && !ReferenceEquals(decoded, map))
                    {
                        icons = DecodeIcons(map);
                        decoded = map;
                    }
                    var done = _collected;
                    var scanDay = DiscoverySnapshot.ScanDay(DateTimeOffset.Now);
                    if (sequence != frame.Sequence || prior?.Mini != options.Mini || prior.Large != options.Large ||
                        lastState != run.State || lastRun != run.RunId || lastPose != run.Live.PoseMs || lastCount != run.MeasuredCount)
                    {
                        view = await reader.Read(frame, active ? run.Live : null,
                            options.Mini, options.Large && !patrol, token, patrol).ConfigureAwait(false);
                        sequence = frame.Sequence;
                        lastState = run.State;
                        lastRun = run.RunId;
                        lastPose = run.Live.PoseMs;
                    }
                    else if (pinDay == scanDay && revision == _journal.DiscoveryRevision && prior == options && lastMap == map && lastDone == done) continue;
                    bool large = view?.Large == true;
                    var display = reader.DisplayAssets;
                    if (pinDay != scanDay || pinRegion != display.Atlas.Id || prior == null || !SameLayers(prior, options, large) ||
                        revision != _journal.DiscoveryRevision || lastMap != map || lastDone != done || wasLarge != large)
                    {
                        revision = _journal.DiscoveryRevision;
                        var scans = _kiboResources.Snapshot(_journal).OverlayPins(display.Atlas,
                            large ? options.LargeEgg ?? options.Egg : options.Egg,
                            large ? options.LargeSpecial ?? options.Special : options.Special, scanDay);
                        var layers = (large ? options.LargeLayers : options.MiniLayers) ?? [];
                        var resources = layers.Length == 0 ? [] : map?.Select(display.Atlas, layers, options.ShowAllSpecies ? null : options.SpeciesSlots ?? [], done, options.HideCollected)
                            .Where(p => icons?.ContainsKey(WikiMap.Icon(p.Layer)) == true) ?? [];
                        pins = [.. scans.Select(d => new OverlayPin(d.Position, d.Kind, d)),
                            .. resources.Select(p => new OverlayPin(p.Position(display.Atlas), p.Layer, null, p, done.Contains(p.Id)))];
                        pinRegion = display.Atlas.Id;
                        pinDay = scanDay;
                        lastMap = map;
                        lastDone = done;
                        wasLarge = large;
                    }
                    prior = options;
                    var previous = _sample;
                    var terrain = view?.Player is not { } center ? null :
                        terrainCache.Read(_tiles, display, center, options.Range, options.Size);
                    if (planned != route)
                    {
                        planned = null;
                        plan = null;
                    }
                    bool show = route != null && view?.Player != null;
                    if (show && options.Planned && planned == null)
                    {
                        planned = route;
                        try { plan = new GroundPlanner(assets.Atlas, route!, assets.NavMesh).Plan(route!, token); }
                        catch (DataError error) { NoteFault(error); }
                    }
                    var path = route != null && options.Trail ? trail.Read(run.RunId, run.Round, run.MeasuredCount, run.Measured) : null;
                    lastCount = run.MeasuredCount;
                    if (Environment.TickCount64 - frame.CapturedMs > 500)
                    {
                        using var latest = _device.Acquire();
                        if (latest?.Sequence != frame.Sequence) { _sample = null; delay = 0; continue; }
                    }
                    var next = view == null ? null : new OverlaySample(frame.WindowId, capture, frame.Width, frame.Height,
                        frame.Source, view, terrain, pins, options, show && options.Planned ? plan : null, show ? path : null,
                        show && options.Planned ? run.Live.Target : null, icons, terrain == null ? null : terrainCache.Center);
                    if (previous != next) _sample = next;
                    _overlayStatus = display.MapPath == null ? "atlas.required" : patrol && options.Large ? "hud.suspended" :
                        !options.Mini && !options.Large ? "hud.none" : view == null || view.SettingsOnly ? "hud.wait" :
                        view.Map != null ? "hud.large" : view.Player != null ? "hud.mini" : "nav.searching";
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _sample = null;
                    if (_overlayStatus != "hud.error") NoteFault(e);
                    _overlayStatus = "hud.error";
                    reader?.Dispose(); reader = null;
                    delay = 1500;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { reader?.Dispose(); }
    }
}
