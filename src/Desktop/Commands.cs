using Apap.Games.AzurPromilia;
using Apap.Plugins.Patrol;
using Apap.Plugins.Rewards;
using Apap.Plugins.Home;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private string? _chosenExe;
    private CancellationTokenSource? _preview;
    private CancellationTokenSource? _mapDownload;
    private volatile AtlasProgress? _mapProgress;

    private async Task<bool> DownloadMap(string id, string source, CancellationToken cancel)
    {
        using var local = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        lock (_control)
        {
            if (_mapDownload != null) throw new DataError("atlas.busy");
            _mapDownload = local;
        }
        try
        {
            if (_engine.Active) throw new DataError("settings.running");
            if (_library.Workshop.Active("map").Any()) throw new DataError("atlas.workshop");
            var png = await AtlasDownload.FetchAsync(_root, id, source, value => _mapProgress = value, local.Token);
            await _changes.WaitAsync(local.Token);
            try
            {
                local.Token.ThrowIfCancellationRequested();
                if (_engine.Active) throw new DataError("settings.running");
                _library.InstallDownload(id, png);
                return true;
            }
            finally { _changes.Release(); }
        }
        catch (OperationCanceledException) when (local.IsCancellationRequested) { return false; }
        finally
        {
            lock (_control)
            {
                _mapProgress = null;
                _mapDownload = null;
            }
        }
    }

    private static T Body<T>(JsonElement value) => value.Deserialize<T>(JsonFile.Options) ?? throw new DataError("error.json");
    private static string ReadString(JsonElement obj, string field) => obj.GetProperty(field).GetString() ?? "";

    private async Task<RoutePlan> PlanPreviewAsync(Route input, CancellationToken cancel)
    {
        // Capture a consistent atlas and navigation mesh, then let edits proceed during planning.
        GameAssets assets;
        await _changes.WaitAsync(cancel).ConfigureAwait(false);
        try { assets = _library.AssetsFor(input.MapId); }
        finally { _changes.Release(); }
        cancel.ThrowIfCancellationRequested();
        var route = input.Checked(assets.Atlas, editing: true);
        return new GroundPlanner(assets.Atlas, route, assets.NavMesh).Plan(route, cancel);
    }

    public async Task<object?> InvokeAsync(string command, JsonElement body, string? file, int intent, CancellationToken cancel)
    {
        switch (command)
        {
            case "wikiSpecies": return SpeciesNames();
            case "updateWiki":
                await UpdateWiki(cancel).ConfigureAwait(false);
                return Snapshot(false);
            case "downloadMap": return await DownloadMap(ReadString(body, "id"), ReadString(body, "source"), cancel);
            case "mapProgress": return _mapProgress;
            case "cancelMap":
                lock (_control) _mapDownload?.Cancel();
                return true;
            case "pause":
            case "stop":
            case "resume":
            case "ping": return Snapshot(false);
            case "windows": return GameDevice.Windows();
            case "watchPreview": return true;
            case "screenshot": return SaveScreenshot();
            case "copyScreenshot": return await CopyScreenshot(cancel).ConfigureAwait(false);
            case "openScreenshots": GameDevice.OpenDirectory(Directory.CreateDirectory(ShotFolder).FullName); return true;
            case "openData": GameDevice.OpenDirectory(_root); return true;
            case "chooseExe":
                if (file != null) _chosenExe = file;
                return file;
            case "cycles": return _journal.Cycles(DateOnly.FromDateTime(DateTime.Now.AddHours(-4)));
            case "lastPatrol": return _journal.LastFinished(Patrol.Spec.Id);
            case "flowLogs": return _journal.FlowLogs(body.GetProperty("id").GetGuid(), body.GetProperty("page").GetInt32());
            case "batches":
                await _journal.FlushAsync(cancel).ConfigureAwait(false);
                return _journal.Batches(body.GetProperty("page").GetInt32(), body.GetProperty("size").GetInt32(),
                    ReadString(body, "plugin"));
            case "batchPlan":
            {
                var json = _journal.PlanSnapshot(body.GetProperty("id").GetInt64(), body.GetProperty("slot").GetInt32());
                if (json == null) return null;
                var route = JsonSerializer.Deserialize<Route>(json, JsonFile.Options) ?? throw new DataError("error.json");
                return new { route, plan = await PlanPreviewAsync(route, cancel).ConfigureAwait(false) };
            }
            case "history":
            {
                int page = body.GetProperty("page").GetInt32(), size = body.GetProperty("size").GetInt32();
                string? plugin = body.TryGetProperty("plugin", out var filter) ? filter.GetString() : null;
                return plugin == "other"
                    ? _journal.OtherHistory(page, size, Patrol.Spec.Id, Apap.Plugins.Farm.Farm.Spec.Id)
                    : _journal.History(page, size, plugin);
            }
            case "relief":
            {
                string mapId = ReadString(body, "mapId");
                if (!GameLibrary.Supported(mapId)) return null;
                string filePath = Path.Combine(BundledGameContent, "kibo", "v1", $"relief-{mapId}.json");
                if (!File.Exists(filePath)) return null;
                return JsonFile.Read<Dictionary<string, JsonElement>>(filePath);
            }
            case "kiboCatalog": return KiboCatalog(ReadString(body, "mapId"));
            case "cursorCatalog":
                return await _kiboResources.CursorCatalog(_root, BundledGameContent, body.GetProperty("refresh").GetBoolean(), cancel);
            case "kiboDetail": return KiboDetail(ReadString(body, "mapId"), body.GetProperty("id").GetInt64());
            case "discoveries":
                return MappedDiscoveries(body.GetProperty("page").GetInt32(), body.GetProperty("size").GetInt32());
            case "track":
                return _journal.Track(body.GetProperty("id").GetInt64(),
                    body.TryGetProperty("before", out var before) ? before.GetInt64() : null,
                    body.TryGetProperty("through", out var through) ? through.GetInt64() : null);
            case "preview":
                // Saved routes share the planner, but only successive draft edits supersede each other.
                var input = Body<Route>(body.GetProperty("route"));
                if (body.TryGetProperty("background", out var background) && background.GetBoolean())
                    return await PlanPreviewAsync(input, cancel).ConfigureAwait(false);
                using (var local = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    lock (_control)
                    {
                        _preview?.Cancel();
                        _preview = local;
                    }
                    try
                    {
                        return await PlanPreviewAsync(input, local.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (_control) if (_preview == local) _preview = null;
                    }
                }
        }

        if (file != null && command is "exportRoute" or "exportPack" or "exportPlaylist" or "exportWorkflow" or "diagnostics")
        {
            string full = Path.GetFullPath(file);
            if (full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
                throw new DataError("storage.invalidPath");
        }

        await _changes.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            cancel.ThrowIfCancellationRequested();
            string Id() => ReadString(body, "id");
            string Ver() => ReadString(body, "version");
            double Scale() => body.GetProperty("metersPerPixel").GetDouble();
            var workshop = _library.Workshop;
            if (_engine.Active && command is "chooseMap" or "selectMap" or "calibrate" or "install" or "activate" or "rollback"
                or "unsubscribe" or "importPack" or "settings" or "resetTurn") throw new DataError("settings.running");

            switch (command)
            {
                case "init":
                    return new
                    {
                        Settings = _settings, _library.Atlas, Atlases = _library.Atlases(), _library.PreferredRoute, Routes = _library.Routes(),
                        Plugins, Snapshot = Snapshot(false),
                        Version = VersionText, DataRoot = _root,
                        Cycles = _journal.Cycles(DateOnly.FromDateTime(DateTime.Now.AddHours(-4)))
                    };
                case "resetTurn":
                    ResetTurn();
                    return Snapshot(false);
                case "settings":
                    var next = Body<Settings>(body.GetProperty("settings"));
                    if (!string.IsNullOrWhiteSpace(next.GameExe) && next.GameExe != _settings.GameExe && next.GameExe != _chosenExe)
                        throw new DataError("settings.exe");
                    return SaveSettings(next);
                case "selectMap":
                    _library.SelectMap(Id());
                    return new { _library.Atlas, Atlases = _library.Atlases(), _library.PreferredRoute, Routes = _library.Routes() };
                case "chooseMap": return file == null ? null : _library.ImportMap(file, Scale(), Ver());
                case "calibrate": return _library.Calibrate(Scale(), Ver());
                case "routes": return _library.Routes();
                case "route": return _library.Get(Id(), editing: true);
                case "saveRoute":
                    var route = Body<Route>(body.GetProperty("route"));
                    bool asCopy = body.GetProperty("asCopy").GetBoolean();
                    if (!asCopy && _engine.UsesRoute(route.Id)) throw new DataError("route.running");
                    return _library.Save(route, asCopy);
                case "deleteRoute":
                    if (_engine.UsesRoute(Id())) throw new DataError("route.running");
                    _library.Delete(Id(), body.TryGetProperty("baseHash", out var hash) ? hash.GetString() : null);
                    return true;
                case "convertRoutes":
                    return _library.ConvertRoutes(ReadString(body, "source"), ReadString(body, "mapId"), cancel);
                case "importRoute":
                    return file == null ? null : _library.Save(JsonFile.Read<Route>(file), true);
                case "exportWorkflow":
                    if (file == null) return null;
                    if (!string.Equals(Path.GetExtension(file), ".json", StringComparison.OrdinalIgnoreCase))
                        throw new DataError("wf.badFile");
                    JsonFile.Save(file, body);
                    return file;
                case "exportPlaylist":
                    if (file != null) _library.ExportPlaylist(Body<Job[]>(body.GetProperty("jobs")), file);
                    return file;
                case "exportRoute":
                    if (file != null) _library.Export(Id(), file);
                    return file;
                case "mapOverlay":
                    SaveOverlay(Body<OverlayOptions>(body), body.TryGetProperty("reset", out var reset) && reset.GetBoolean());
                    return Snapshot(false);
                case "explore":
                    Explore(ReadString(body, "mapId"), Body<ExploreOptions>(body.GetProperty("mode")), intent);
                    return Snapshot(false);
                case "start":
                    var workflow = body.TryGetProperty("workflow", out var flow) ? Body<Workflow>(flow) : null;
                    if (workflow?.Shutdown > 0 && file != "confirmed") throw new DataError("wf.cancelledPower");
                    Start(Body<Job[]>(body.GetProperty("jobs")), intent, workflow);
                    return Snapshot(false);
                case "mark":
                    var position = Body<WorldPoint>(body.GetProperty("position"));
                    var markAtlas = body.TryGetProperty("mapId", out var map) && map.ValueKind == JsonValueKind.String
                        ? _library.AssetsFor(map.GetString()!).Atlas : _library.Atlas;
                    if (!markAtlas.Contains(position)) throw new DataError("route.bounds");
                    string note = ReadString(body, "detail").Trim();
                    return _journal.Mark("discovery.manual", position, markAtlas.Id, "local",
                        note[..Math.Min(note.Length, 512)]);
                case "reviewDiscovery":
                    return _journal.ReviewDiscovery(body.GetProperty("id").GetInt64(), ReadString(body, "mapId"),
                        ReadString(body, "state"));
                case "deleteMark":
                    return _journal.DeleteMark(body.GetProperty("id").GetInt64());
                case "diagnostics":
                    if (file != null)
                    {
                        var packs = workshop.Items().Where(i => i.Active != "").Select(i => new { i.Id, i.Active });
                        _diagnostics.Export(file, body.GetProperty("images").GetInt32(), _engine.View(),
                            _settings, _library.Atlas, _device.Status, VersionText, packs, _text);
                    }
                    return file;
                case "workshop":
                    if (!body.GetProperty("refresh").GetBoolean()) return workshop.Items();
                    if (_engine.Active) throw new DataError("settings.running");
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(35));
                        await workshop.RefreshAsync(_settings.CatalogUrl, timeout.Token).ConfigureAwait(false);
                    }
                    break;
                case "install":
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(150));
                        await workshop.SubscribeAsync(Id(), timeout.Token).ConfigureAwait(false);
                    }
                    break;
                case "activate": workshop.Activate(Id(), Ver()); break;
                case "unsubscribe": workshop.Unsubscribe(Id()); break;
                case "rollback": workshop.Rollback(Id()); break;
                case "playlist": return _library.Playlist(Id());
                case "importPack":
                    if (file == null) return null;
                    workshop.Import(file);
                    _log.Add("pack.imported");
                    break;
                case "exportPack":
                    if (file != null) workshop.Export(Id(), Ver(), file);
                    return file;
                default: throw new DataError("error.command");
            }
            _library.Reload();
            return workshop.Items();
        }
        finally { _changes.Release(); }
    }
}
