using Apap.Games.AzurPromilia;
using Apap.Plugins.Patrol;
using Apap.Plugins.Farm;
using Apap.Plugins.Rewards;
using Apap.Plugins.Home;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Workbench : IAsyncDisposable
{
    private static readonly Version Build = typeof(Workbench).Assembly.GetName().Version!;
    private static readonly string VersionText = Build.ToString(3);
    private readonly string _root;
    private readonly HomeSchedule _homeSchedule = new();
    private readonly HatchAlarm _hatchAlarm = new();
    private HomeIndex? _savedIndex;
    private string IndexFile => Path.Combine(_root, "home-index.json");
    private readonly string _settingsFile;
    private string TurnFile => Path.Combine(_root, "turn-calibration.json");
    private string FlightFile => Path.Combine(_root, "flight-speed.json");
    private readonly FlightSpeed _flightSpeed;
    private FlightEstimate? _savedFlight;
    private volatile TurnCalibration _turn;
    private TurnEstimate? _savedTurn;
    private long _nextTurnSave;
    private readonly Lock _turnSave = new();
    private readonly string _content;
    private readonly RecentLog _log;
    private readonly Diagnostics _diagnostics;
    private readonly AtlasTiles _tiles = new();
    private readonly RunJournal _journal;
    private readonly GameDevice _device;
    private readonly GameProcessTuning _processTuning;
    private readonly Engine _engine;
    private volatile Exploration? _exploration;
    private readonly SemaphoreSlim _changes = new(1, 1);
    private readonly Lock _control = new();
    private readonly Func<string, string> _text;
    private volatile Settings _settings;
    private volatile GameLibrary _library;
    private int _intent;
    private bool _deviceBound;
    private bool _closed;

    public string? AtlasPath(string? id) => AtlasAsset(id)?.Path;

    private (string Path, AtlasInfo Atlas)? AtlasAsset(string? id)
    {
        try
        {
            var assets = string.IsNullOrEmpty(id) ? _library.Assets()
                : GameLibrary.Supported(id) ? _library.AssetsFor(id) : null;
            return assets?.MapPath != null ? (assets.MapPath, assets.Atlas) : null;
        }
        catch (Exception e) when (e is JsonException or DataError or IOException) { return null; }
    }

    public (byte[] Bytes, string ContentType)? AtlasTile(string? id, int z, int x, int y)
    {
        var asset = AtlasAsset(id);
        return asset == null ? null : _tiles.RenderTile(asset.Value.Path, asset.Value.Atlas, z, x, y);
    }

    public (byte[] Bytes, string ContentType)? AtlasOverview(string? id)
    {
        var asset = AtlasAsset(id);
        return asset == null ? null : _tiles.RenderOverview(asset.Value.Path, asset.Value.Atlas);
    }
    private volatile Dictionary<string, string> _runMaps = [];
    private volatile Dictionary<string, Route> _patrolRoutes = [];
    public string Root => _root;

    public string? IconPath(string name)
    {
        string local = Path.Combine(_root, "icons", name);
        if (File.Exists(local)) return local;
        string bundled = Path.Combine(_content, "games", GameLibrary.GameId, "icons", name);
        return File.Exists(bundled) ? bundled : null;
    }

    public Workbench(string root, string content, Func<string, string> text)
    {
        _root = Directory.CreateDirectory(root).FullName;
        _log = new RecentLog(Path.Combine(_root, "records", "logs"));
        if (File.Exists(IndexFile))
        {
            try
            {
                var index = JsonFile.Read<HomeIndex>(IndexFile);
                var nests = index.Nests ?? [];
                if (index.Mill is >= 0 and <= 400 && index.MillScroll is >= 0 and < 36 && nests.Length <= 3 &&
                    nests.All(p => p != null && p.Number is > 0 and <= 400 && p.Scroll is >= 0 and < 36 &&
                        p.Seconds is { Length: <= 4 } && p.Seconds.All(s => s is >= 0 and <= 86400)) &&
                    nests.Select(p => p.Number).Distinct().Count() == nests.Length)
                    _homeSchedule.Index = index;
            }
            catch (Exception ex) when (ex is IOException or JsonException or DataError or UnauthorizedAccessException)
            {
                NoteFault(ex);
            }
        }
        _savedIndex = _homeSchedule.Index;
        _settingsFile = Path.Combine(root, "settings.json");
        _content = content;
        _text = text;
        _settings = Settings.Defaults();
        if (File.Exists(_settingsFile))
        {
            try { _settings = ReadSettings(JsonFile.Read<Settings>(_settingsFile)); }
            catch (Exception ex) when (ex is JsonException or DataError or IOException or ArgumentException)
            {
                _log.Add("storage.settings");
            }
        }
        if (File.Exists(TurnFile))
        {
            try { _savedTurn = JsonFile.Read<TurnEstimate>(TurnFile); }
            catch (Exception ex) when (ex is IOException or JsonException or DataError or UnauthorizedAccessException)
            {
                NoteFault(ex);
            }
        }
        _turn = new(_settings.TurnProfile(), _savedTurn);
        _savedTurn = _turn.Estimate;
        if (File.Exists(FlightFile))
        {
            try { _savedFlight = JsonFile.Read<FlightEstimate>(FlightFile); }
            catch (Exception ex) when (ex is IOException or JsonException or DataError or UnauthorizedAccessException)
            {
                NoteFault(ex);
            }
        }
        _flightSpeed = new(_savedFlight);
        _library = new GameLibrary(_root, _content, Build, _settings.GameLocale, _log, ValidateJob);
        _diagnostics = new(root, _log);
        _journal = new(Path.Combine(_root, "records"), _log) { IsNewDiscovery = IsNewDiscovery };
        _device = new GameDevice(Emergency, ScreenshotShortcut);
        _processTuning = new(_log);
        _engine = new(_journal, _log, _device.Acquire, _device.Claim, _device.Revoke, _device.Send);
        _processTuning.Configure(_settings.Device, _settings.ExcludeFirstCore, _settings.GamePriority);
        LoadOverlay();
    }

    private void Emergency()
    {
        lock (_control)
        {
            _intent++;
            _hatchAlarm.Cancel();
            _engine?.Stop();
            UnbindIdle();
        }
        _log.Add("task.emergency");
    }

    public void Stop()
    {
        lock (_control)
        {
            _intent++;
            _hatchAlarm.Cancel();
            _engine.Stop();
            UnbindIdle();
        }
    }

    public void Pause()
    {
        lock (_control)
        {
            _intent++;
            _engine.Pause();
        }
    }

    // Capture manual ordering at receipt, before any native dialog or thread-pool scheduling.
    public int ReceiveControl(string command)
    {
        bool shouldFocus = false;
        int current;
        lock (_control)
        {
            if (command == "stop") Stop();
            else if (command == "pause") Pause();
            else if (command == "resume")
            {
                _engine.Resume();
                shouldFocus = _engine.View().Plugin != Exploration.Spec.Id;
            }
            else if (command is "start" or "explore") _intent++;
            current = _intent;
        }
        if (shouldFocus && _device.FocusWindow()) _log.Add("device.focused");
        return current;
    }

    private void UnbindIdle()
    {
        if (!_deviceBound || _engine.Active) return;
        _exploration = null;
        BindIdle();
        _deviceBound = false;
    }

    public object Snapshot(bool withPreview)
    {
        DateTimeOffset? hatchVisit;
        lock (_control) hatchVisit = _hatchAlarm.Due;
        var state = _engine.View();
        var exploration = state.Plugin == Exploration.Spec.Id && state.State is RunState.Running or RunState.Paused
            ? _exploration : null;
        var live = state.Live;
        var settings = _settings;
        using var frame = _device.Acquire();
        bool include = withPreview && settings.ShowPreview;
        var device = _device.Status;
        string? preview = withPreview ? _diagnostics.Preview(frame, state.RunId, include, device.Fps) : null;
        return new
        {
            Screenshot = _shot, ScreenshotKeyReady = _device.ScreenshotKeyReady,
            LearnedTurn = _turn.Estimate.Learned,
            FlightSpeed = _flightSpeed.Estimate == null ? (double?)null : _flightSpeed.Effective(Environment.TickCount64),
            Nests = _homeSchedule.Index.Nests ?? [],
            HatchVisit = hatchVisit,
            OverlayOptions = _overlayOptions, OverlayStatus = _overlayStatus,
            Wiki = _wiki is { } wiki ? new { wiki.Version, wiki.Updated, Count = wiki.Points.Length, Done = _collected.Count } : null,
            state.RunId, state.State, state.Workflow, state.Plugin, state.RouteId, MapId = _runMaps.GetValueOrDefault(state.RouteId, ""),
            Explore = exploration?.Options, Coverage = exploration?.Options.Scan == true ? exploration.Coverage() : null,
            RouteName = state.Plugin is "rewards" or "mill" or "hatch" or "harvest" or "smelt" or "explore" ? _text(state.RouteName) : state.RouteName,
            state.GoalCount, state.Round, state.Rounds, state.Queue, live.Status, live.Page, live.CompletedActions,
            RemainingSeconds = Math.Max(0, live.WaitUntilMs - Environment.TickCount64 + 999) / 1000,
            live.Overlay, live.GoalIndex, live.Target, live.Pose, live.PoseMs, live.Mounted, live.Flying, live.HeadingDeg, live.CameraDeg,
            live.Confidence, state.Measured, state.MeasuredCount, Prediction = live.Prediction ?? [], Rejoin = live.Rejoin ?? [],
            Device = device, FrameAgeMs = frame == null ? -1 : Math.Max(0, Environment.TickCount64 - frame.CapturedMs),
            Logs = _log.Lines(), Preview = settings.ShowPreview && frame != null ? preview : ""
        };
    }

    public string NoteFault(Exception error)
    {
        string key = error switch
        {
            DataError issue => issue.Key,
            InvalidDataException when error.Message.StartsWith("vision.", StringComparison.Ordinal) => error.Message,
            InvalidDataException => "pack.manifest",
            HttpRequestException => "error.network",
            UnauthorizedAccessException => "storage.access",
            IOException => "storage.io",
            JsonException or FormatException or KeyNotFoundException => "error.json",
            OperationCanceledException => "error.cancelled",
            ArgumentException when error.Message.StartsWith("device.", StringComparison.Ordinal) => error.Message,
            _ => "app.error"
        };
        if (error is not OperationCanceledException) _log.Add(key, error.GetType().Name);
        return key;
    }

    public void Maintain(bool preview)
    {
        lock (_control)
        {
            if (preview && !_closed && _settings.ShowPreview && !_engine.Active)
            {
                _device.Configure(_settings.Device, previewOnly: !_overlayOptions.Enabled);
                _deviceBound = true;
                _exploration = null;
            }
            else UnbindIdle();
        }
        TryHatchVisit();
        SaveHomeIndex();
        SaveTurn();
        _diagnostics.TraceIfEnabled(_settings.Developer);
        _tiles.TrimIdle();
    }

    private void TryHatchVisit()
    {
        int intent;
        lock (_control)
        {
            if (_closed || _hatchAlarm.Due == null || !_changes.Wait(0)) return;
            intent = _intent;
        }
        try
        {
            lock (_control)
            {
                if (_closed || intent != _intent || !_hatchAlarm.Take(DateTimeOffset.UtcNow, _engine.Active)) return;
            }
            Start([new Job("hatch", AutoVisit: true)], intent, null, revisit: true);
            _log.Add("hatch.waking");
        }
        catch (Exception error) when (error is DataError or IOException or UnauthorizedAccessException)
        {
            _log.Add("hatch.wakeFailed", error.Message);
        }
        finally { _changes.Release(); }
    }

    private void SaveTurn(bool flush = false)
    {
        lock (_turnSave)
        {
            if (_flightSpeed.Estimate is { } flight && flight != _savedFlight)
            {
                try { JsonFile.Save(FlightFile, flight); _savedFlight = flight; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DataError) { NoteFault(ex); }
            }
            var current = _turn.Estimate;
            if (current == _savedTurn || (!flush && Environment.TickCount64 < _nextTurnSave)) return;
            _nextTurnSave = Environment.TickCount64 + 10_000;
            try { JsonFile.Save(TurnFile, current); _savedTurn = current; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DataError) { NoteFault(ex); }
        }
    }

    private void ResetTurn()
    {
        _turn = new(_settings.TurnProfile());
        SaveTurn(flush: true);
    }

    private void SaveHomeIndex()
    {
        var current = _homeSchedule.Index;
        if (ReferenceEquals(current, _savedIndex)) return;
        try { JsonFile.Save(IndexFile, current); _savedIndex = current; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DataError) { NoteFault(ex); }
    }

    private static readonly PluginSpec[] Plugins = [Patrol.Spec, Farm.Spec, Rewards.Spec, Harvest.Spec, Smelt.Spec, HomeTask.Mill, HomeTask.Hatch];

    private static void ValidateJob(Job job)
    {
        if (job == null || job.Rounds is < 1 or > 999) throw new DataError("error.job");
        if (job.AutoVisit && (job.Plugin != "hatch" || job.Loop)) throw new DataError("error.job");
        bool valid = job.Plugin == Farm.Spec.Id ? Farm.Accepts(job) :
            job.Plugin == Patrol.Spec.Id ? Patrol.Accepts(job) :
            job.Plugin == Rewards.Spec.Id ? Rewards.Accepts(job) :
            job.Plugin == Harvest.Spec.Id ? Harvest.Accepts(job) :
            job.Plugin == Smelt.Spec.Id ? Smelt.Accepts(job) :
            job.Plugin is "mill" or "hatch" ? HomeTask.Accepts(job) : throw new DataError("error.plugin");
        if (!valid) throw new DataError("error.job");
    }

    private void Explore(string mapId, ExploreOptions mode, int intent)
    {
        var assets = _library.Assets();
        var settings = _settings;
        if (mapId != assets.Atlas.Id) throw new DataError("error.cancelled");
        if ((mode.Locate || mode.Scan) && assets.MapPath == null) throw new DataError("atlas.required");
        if (mode.Rotate)
        {
            var keys = settings.PartyKeys.Split(',');
            GameDevice.CheckBindings(settings.Device.StopKey, keys);
            if (keys.Intersect(settings.Bindings.Values).Any()) throw new DataError("settings.partyConflict");
            if (GameDevice.RequiresElevation(settings.Device)) throw new DataError("device.elevation");
        }
        lock (_control)
        {
            if (_closed || intent != _intent) throw new DataError("error.cancelled");
            if (_engine.Active && _exploration == null) throw new DataError("settings.running");
            if (!mode.Locate && !mode.Scan && !mode.Rotate)
            {
                if (_exploration != null) Stop();
                return;
            }
            if (_engine.Active && _exploration is { } current)
            {
                current.Options = mode;
                _engine.RefreshControls();
                return;
            }
            var activity = new Exploration(settings, assets, GameDevice.ReadTextAsync, () => _device.Status, mode);
            _exploration = activity;
            _device.Configure(settings.Device);
            _deviceBound = true;
            _runMaps = new() { [""] = mapId };
            _engine.Start([new Job(Exploration.Spec.Id)], _ => activity);
        }
    }

    private void Start(Job[] jobs, int intent, Workflow? workflow, bool revisit = false)
    {
        var settings = _settings;
        if (jobs.Length > 0 && GameDevice.RequiresElevation(settings.Device)) throw new DataError("device.elevation");
        var assets = _library.Assets();
        var routes = new Dictionary<string, Route>();
        var byMap = new Dictionary<string, GameAssets>();
        var blocked = new Dictionary<string, DataError>();
        if (jobs.Length > 256 || jobs.Length == 0 && workflow == null) throw new DataError("error.queue");
        workflow?.Validate(jobs.Length);
        foreach (var job in jobs)
        {
            ValidateJob(job);
            if (workflow != null && job.Loop) throw new DataError("error.job");
            if (job.Plugin != Patrol.Spec.Id && job.Plugin != Farm.Spec.Id) continue;
            try
            {
                var stored = _library.Get(job.RouteId);
                if (!byMap.TryGetValue(stored.MapId, out var atlas))
                    byMap[stored.MapId] = atlas = _library.AssetsFor(stored.MapId);
                if (atlas.MapPath == null) throw new DataError("atlas.required");
                var route = stored.Checked(atlas.Atlas);
                if (route.PreviewOnly) throw new DataError("route.previewOnly");
                routes[route.Id] = route;
            }
            catch (DataError error) { blocked[job.RouteId] = error; }
        }
        workflow?.ValidateRules(jobs, Plugins);
        if (workflow == null && jobs.All(j => (j.Plugin == Patrol.Spec.Id || j.Plugin == Farm.Spec.Id) && blocked.ContainsKey(j.RouteId))) throw blocked.Values.First();
        var calibration = _turn;
        var buildings = new HomeBuildings();
        buildings.Restore(_homeSchedule.Index, DateTimeOffset.UtcNow);
        long generation = 0;
        void ArmVisit(DateTimeOffset visit)
        {
            lock (_control)
            {
                if (!_closed && _hatchAlarm.Set(generation, visit))
                    _log.Add("hatch.armed", visit.ToLocalTime().ToString("MM-dd HH:mm:ss"));
            }
        }
        IActivity Create(Job job)
        {
            bool patrol = job.Plugin == Patrol.Spec.Id || job.Plugin == Farm.Spec.Id;
            if (patrol && blocked.TryGetValue(job.RouteId, out var error)) throw error;
            var target = patrol ? byMap[routes[job.RouteId].MapId] : assets;
            var session = new GameSession(settings, target, GameDevice.ReadTextAsync,
                () => _device.Status, path => GameDevice.StartClient(path, settings.Device.ProcessName), patrol,
                calibration: calibration, speed: _flightSpeed, sprint: GameDevice.ShiftDown);
            try
            {
                if (job.Plugin == "hatch")
                    lock (_control) _hatchAlarm.Set(generation, null);
                if (job.Plugin == Farm.Spec.Id) return new Farm(session, target.Atlas, routes[job.RouteId], job,
                    KiboCatalog(target.Atlas.Id).Sites.Where(s => s.Kind == "boss").ToArray());
                return patrol ? new Patrol(session, target.Atlas, routes[job.RouteId], _journal, job.Resume,
                                  levelFlight: routes[job.RouteId].Flight)
                              : job.Plugin == Rewards.Spec.Id ? new Rewards(session, job.Category)
                              : job.Plugin == Harvest.Spec.Id ? new Harvest(session, buildings, _homeSchedule)
                              : job.Plugin == Smelt.Spec.Id ? new Smelt(session, job.Orders!, buildings, _homeSchedule)
                              : new HomeTask(session, job, _homeSchedule, buildings, ArmVisit);
            }
            catch { session.Dispose(); throw; }
        }
        lock (_control)
        {
            if (intent != _intent || _closed) throw new DataError("error.cancelled");
            if (revisit && _engine.Active) throw new DataError("settings.running");
            if (_engine.Active && _exploration == null && (workflow != null || _engine.View().Workflow != null))
                throw new DataError("settings.running");
            _engine.Stop();
            _exploration = null;
            if (jobs.Length > 0)
            {
                _device.Configure(settings.Device);
                _deviceBound = true;
            }
            else UnbindIdle();
            _runMaps = routes.ToDictionary(p => p.Key, p => p.Value.MapId);
            _patrolRoutes = routes;
            var queue = jobs.Select(job => (job.Plugin == Patrol.Spec.Id || job.Plugin == Farm.Spec.Id)
                && routes.TryGetValue(job.RouteId, out var route)
                ? job with { Plan = new(route.Name, route.MapId, () => JsonSerializer.Serialize(route, JsonFile.Options)) }
                : job).ToArray();
            generation = _hatchAlarm.NewRun();
            _engine.Start(queue, Create, workflow, GameDevice.RequestShutdown);
        }
        if (jobs.Length > 0 && _device.FocusWindow()) _log.Add("device.focused");
    }

    private static Settings ReadSettings(Settings candidate)
    {
        var normalized = candidate.Normalize();
        GameDevice.CheckBindings(normalized.Device.StopKey, normalized.Bindings.Values
            .Concat(normalized.SwitchParty ? normalized.PartyKeys.Split(',') : Array.Empty<string>()));
        return normalized;
    }

    private Settings SaveSettings(Settings candidate)
    {
        if (_engine.Active) throw new DataError("settings.running");
        var next = ReadSettings(candidate);
        if (next.AutoRestart && (string.IsNullOrEmpty(next.GameExe) || !File.Exists(next.GameExe)))
            throw new DataError("settings.exe");
        if (next.GameLocale != _settings.GameLocale)
        {
            string localeDir = Path.Combine(_content, "games", GameLibrary.GameId, "visual", next.GameLocale);
            if (!File.Exists(Path.Combine(localeDir, "screens.json"))) throw new DataError("settings.locale");
            _library = new(_root, _content, Build, next.GameLocale, _log, ValidateJob);
        }
        JsonFile.Save(_settingsFile, next);
        _settings = next;
        _processTuning.Configure(next.Device, next.ExcludeFirstCore, next.GamePriority);
        if (_turn.Estimate.Profile != next.TurnProfile()) ResetTurn();
        BindIdle();
        _log.Add("settings.saved");
        return next;
    }

    public async ValueTask DisposeAsync()
    {
        lock (_control)
        {
            if (_closed) return;
            _closed = true;
            _shotStop.Cancel();
            _intent++;
            _engine.Stop();
        }
        _overlayStop.Cancel();
        await _overlayTask.ConfigureAwait(false);
        _overlayStop.Dispose();
        try { await _engine.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            _tiles.Dispose();
            _device.Dispose();
            _processTuning.Dispose();
            SaveHomeIndex();
            SaveTurn(flush: true);
            await _journal.DisposeAsync().ConfigureAwait(false);
            _log.Dispose();
        }
    }
}
