using Apap.Games.AzurPromilia;
using Apap.Plugins.JapaneseClient;
using Apap.Plugins.Patrol;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record CleanupPlan(Guid Id, string Scope, DateTimeOffset Cutoff, RunJournal.HistorySize? History,
        HashSet<KiboResources.ReviewFile>? Images, HashSet<StorageFiles.Item>? Files);
    private CleanupPlan? _cleanup;

    // Both clients share this data root. A size estimate never authorizes deletion.
    internal static object StorageUsage(string root, CancellationToken cancel)
    {
        var groups = new Dictionary<string, (long Count, long Bytes)>();
        bool partial = false;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var folder))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) { partial = true; continue; }
                foreach (var item in folder.EnumerateFileSystemInfos())
                {
                    cancel.ThrowIfCancellationRequested();
                    if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) { partial = true; continue; }
                    if (item is DirectoryInfo child)
                    {
                        pending.Push(child);
                        continue;
                    }
                    var file = (FileInfo)item;
                    string path = Path.GetRelativePath(root, file.FullName).Replace(Path.DirectorySeparatorChar, '/').ToLowerInvariant();
                    string category = Category(path, file.Extension.ToLowerInvariant());
                    var total = groups.GetValueOrDefault(category);
                    groups[category] = (total.Count + 1, total.Bytes + file.Length);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { partial = true; }
        }
        return new { partial, groups = groups.ToDictionary(pair => pair.Key, pair => new { pair.Value.Count, pair.Value.Bytes }) };

        static string Category(string path, string extension)
        {
            if (path.StartsWith("calibration/") || path is "turn-calibration.json" or "flight-speed.json" or
                "ja-jp/turn-calibration.json" or "ja-jp/flight-speed.json") return "calibration";
            if (path.StartsWith("records/backups/") || path.StartsWith("data/backups/")) return "backups";
            if (path.StartsWith("webview2/")) return "webview";
            if (path.StartsWith("cache/")) return "cache";
            if (path.StartsWith("records/exports/")) return "exports";
            if (path.StartsWith("records/logs/") || path.StartsWith("diagnostics/events-") || extension == ".log") return "logs";
            if (path is "records/runs.sqlite3" or "records/runs.sqlite3-wal" or "records/runs.sqlite3-shm"
                or "records/runs.sqlite3-journal") return "database";
            if ((path.StartsWith("maps/") || path.StartsWith("data/maps/")) && extension == ".png") return "maps";
            if (path.StartsWith("minimap-review/") && extension is ".jpg" or ".png")
                return extension == ".jpg" ? "review" : "legacy";
            if (extension is ".jpg" or ".png" && (path.StartsWith("screenshots/") || path.StartsWith("found/") ||
                path.StartsWith("diagnostics/") || path.StartsWith("daily-chests/captures/"))) return "shots";
            return "other";
        }
    }

    // Invoked under _changes. Only the last preview can be consumed, exactly once.
    private async Task<object> ManageStorage(string command, JsonElement body, CancellationToken cancel)
    {
        var plan = _cleanup;
        _cleanup = null;
        if (command == "previewStorage")
        {
            int days = body.GetProperty("days").GetInt32();
            string scope = ReadString(body, "scope");
            if (scope == "cache")
                lock (_control) if (_mapDownload != null) throw new DataError("atlas.busy");
            bool review = scope is "images" or "legacy";
            bool files = scope is "logs" or "exports" or "shots" or "cache";
            if (!(review || files || scope == "history") || !(review && days == 0) && days is not (1 or 3 or 7 or 15 or 30))
                throw new DataError("error.json");
            var cutoff = DateTimeOffset.UtcNow.AddDays(-days).ToLocalTime();
            var history = scope == "history" ? await _journal.HistoryAsync(Patrol.Spec.Id, KiboResources.ScanKinds,
                cutoff, JapaneseClient.Locale, cancel).ConfigureAwait(false) : null;
            var images = review ? KiboResources.ReviewFiles(_root, cutoff, cancel, scope == "legacy") : null;
            var items = files ? StorageFiles.Preview(_root, scope, cutoff, _log.SessionId, cancel) : null;
            _cleanup = new(Guid.NewGuid(), scope, cutoff, history, images, items);
            return new
            {
                _cleanup.Id, cutoff, count = images?.Count ?? items?.Count ?? 0,
                bytes = images?.Sum(item => item.Bytes) ?? items?.Sum(item => item.Bytes) ?? 0,
                history = history == null ? null : new
                {
                    history.Batches, history.Runs, history.DefaultRuns, japaneseRuns = history.ProfileRuns,
                    history.Samples, history.Discoveries, history.Reviewed, history.ModuleLogs
                }
            };
        }
        if (command != "cleanStorage" || plan == null || plan.Id != body.GetProperty("id").GetGuid())
            throw new DataError("storage.stale");
        if (plan.History != null)
        {
            await _journal.HistoryAsync(Patrol.Spec.Id, KiboResources.ScanKinds, plan.Cutoff,
                JapaneseClient.Locale, cancel, plan.History).ConfigureAwait(false);
            return new { count = 0, bytes = 0L, skipped = 0 };
        }
        if (plan.Scope == "cache")
            lock (_control) if (_mapDownload != null) throw new DataError("atlas.busy");
        var removed = plan.Files != null
            ? StorageFiles.Remove(_root, plan.Scope, plan.Cutoff, _log.SessionId, plan.Files, cancel)
            : _kiboResources.RemoveReviews(_root, plan.Cutoff, plan.Images!, cancel, plan.Scope == "legacy");
        int total = plan.Files?.Count ?? plan.Images!.Count;
        int skipped = total - removed.Count;
        _log.Add(skipped == 0 ? "storage.filesRemoved" : "storage.filesSkipped",
            $"{plan.Scope} {removed.Count}/{total} bytes={removed.Bytes}");
        return new { removed.Count, removed.Bytes, skipped };
    }
}
