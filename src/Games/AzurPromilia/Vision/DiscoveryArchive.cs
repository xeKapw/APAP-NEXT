using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Original-size minimap crops for one patrol. A PNG never carries a world vote by itself.</summary>
public sealed class DiscoveryArchive(AtlasInfo atlas, double miniMetersPerPixel, double sampleMeters,
    long runId, RunJournal journal, RecentLog log, bool exploring = false)
{
    private const int MaxFrames = 512;
    private const long MaxBytes = 96 * 1024 * 1024;
    private readonly List<Snapshot> _entries = [];
    private readonly Dictionary<string, long> _verified = [];
    private readonly Dictionary<string, DiscoveryProof> _proofs = [];
    private readonly HashSet<string> _photographed = [];
    private long _bytes;
    private long _last;
    private WorldPoint? _previous;
    private double _traveled;
    // The worker owns all files and the list of successfully persisted entries.
    private readonly Channel<(Mat Crop, Snapshot Shot)> _queue = Channel.CreateBounded<(Mat, Snapshot)>(
        new BoundedChannelOptions(12) { SingleWriter = true, SingleReader = true });
    private Task? _writer;
    private int _queued, _dropped;
    private volatile bool _limited;
    public string? Folder { get; private set; }
    public int Count => _entries.Count;
    public int Rechecked { get; private set; }

    private sealed record Snapshot(string File, string MapId, long Run, long CapturedMs,
        DateTimeOffset Time, WorldPoint Position, double MiniMetersPerPixel, string Reason, string Sha256,
        TrackedIcon[] Hits, string[] Approved, long? ApprovedAfter);

    public void Discontinuity()
    {
        _previous = null;
        _traveled = 0;
    }

    private bool Due(long at, WorldPoint here)
    {
        if (_previous is not { } prev)
        {
            _previous = here;
            return true;
        }
        double step = prev.DistanceTo(here);
        if (at - _last > 3500 || step > 7 + Math.Max(0, at - _last) * .030)
        {
            _traveled = 0;
            _previous = here;
            return true;
        }
        if (step >= 1.25)
        {
            _traveled += step;
            _previous = here;
        }
        return _traveled >= sampleMeters;
    }

    private static bool IsFailure(Exception ex) => ex is OpenCVException or IOException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException;

    public void Capture(Frame frame, PixelRect region, WorldPoint here, DiscoverySurvey survey,
        IReadOnlyList<IconLocation> fixes, DateTimeOffset now)
    {
        foreach (var fix in fixes)
            if (fix.Proof is { } proof) _proofs[proof.Track] = proof;
        // During manual exploration only a published, multi-frame dual fix can qualify a
        // special for later refinement. Patrol retains the post-brake review requirement.
        string[] approved = exploring
            ? fixes.Where(f => f.Kind == DiscoveryVision.Special && f.Proof != null && !_verified.ContainsKey(f.Proof.Track))
                .Select(f => f.Proof!.Track).ToArray()
            : survey.Approved;
        foreach (string id in approved) _verified[id] = survey.ApprovedAfter ?? frame.CapturedMs;
        if (_limited || sampleMeters <= 0 || !atlas.Contains(here) || survey.ReusedView ||
            frame.CapturedMs <= _last && _previous.HasValue) return;
        bool due = Due(frame.CapturedMs, here);
        _last = frame.CapturedMs;
        bool review = survey.Reviewing || survey.Review != ReviewEvent.None;
        // If the entire encounter falls between two distance samples, retain a single
        // same-frame dual observation. Do not borrow another icon or reset the odometer.
        bool confirmation = survey.Seen.Any(s => s.Hit.InWorld && !_photographed.Contains(s.Track) &&
            _proofs.ContainsKey(s.Track) && (exploring || s.Hit.Kind == DiscoveryVision.Egg || s.Verified));
        if (!due && !review && !confirmation) return;
        try
        {
            if (_queued >= MaxFrames) { Limit(_queued); return; }
            using var pixels = frame.View();
            using var crop = pixels.Crop(region);
            Folder ??= Path.Combine(Path.GetDirectoryName(journal.DirectoryPath)!, "minimap-review",
                now.ToString("yyyy-MM-dd"), $"{runId}-{Guid.NewGuid():N}");
            string name = $"{_queued + 1:D4}-{frame.Sequence}.png";
            var shot = new Snapshot(name, atlas.Id, runId, frame.CapturedMs, now, here, miniMetersPerPixel,
                review ? survey.Review == ReviewEvent.None ? "review" : survey.Review.ToString() :
                    due ? "distance" : "confirmation", "", survey.Seen, approved, survey.ApprovedAfter);
            _writer ??= Task.Run(WriteAsync);
            // Copy only the ROI. The original frame may return to its pool on the next tick.
            var owned = crop.Clone();
            if (!_queue.Writer.TryWrite((owned, shot)))
            {
                owned.Dispose();
                if (due) _previous = null;
                _dropped++;
                return; // Leave the odometer due so the next observation can retry.
            }
            _queued++;
            foreach (var icon in shot.Hits)
                if (icon.Hit.InWorld) _photographed.Add(icon.Track);
            if (due) _traveled = Math.Max(0, _traveled - sampleMeters);
        }
        catch (Exception ex) when (IsFailure(ex)) { Failed(ex); }
    }

    // A battle alert has its own evidence budget. It never enters the triangulation survey.
    public Task EncounterAsync(Frame frame, PixelRect region, IconHit hit, WorldPoint? position, int goal)
    {
        var now = DateTimeOffset.Now;
        string track = Guid.NewGuid().ToString("N");
        if (position is { } p && !atlas.Contains(p)) position = null;
        var proof = new DiscoveryProof(track, [], frame.CapturedMs, frame.CapturedMs, null, null,
            Origin: position, Unlocated: !position.HasValue);
        // Unlocated evidence remains list-only. The legacy coordinates are NOT a measured fix.
        string detail = $"encounter|{goal}|{(position.HasValue ? "pose" : "unknown")}";
        try
        {
            using var pixels = frame.View();
            using var crop = pixels.Crop(region);
            Folder = Path.Combine(Path.GetDirectoryName(journal.DirectoryPath)!, "minimap-review",
                now.ToString("yyyy-MM-dd"), $"{runId}-{track}");
            var shot = new Snapshot($"0001-{frame.Sequence}.png", atlas.Id, runId, frame.CapturedMs,
                now, position ?? default, miniMetersPerPixel, position.HasValue ? "encounter" : "unlocated",
                "", [new(hit, track, false)], [], null);
            var owned = crop.Clone();
            if (!_queue.Writer.TryWrite((owned, shot))) owned.Dispose();
        }
        catch (Exception ex) when (IsFailure(ex)) { Failed(ex); }
        _queue.Writer.TryComplete();
        return Task.Run(async () =>
        {
            try { await WriteAsync().ConfigureAwait(false); }
            finally
            {
                journal.RecordDiscovery(KiboResources.Origin(runId), hit.Kind, position ?? default,
                    atlas.Id, detail, 0, proof, now);
            }
        });
    }

    private async Task WriteAsync()
    {
        bool finished = false;
        await foreach (var (crop, shot) in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            using (crop)
            {
                if (finished) continue;
                try
                {
                    var png = crop.ToBytes(".png", [new ImageEncodingParam(ImwriteFlags.PngCompression, 4)]);
                    if (_bytes + png.LongLength > MaxBytes) { Limit(Count); finished = true; continue; }
                    if (Count == 0) Directory.CreateDirectory(Folder!);
                    var item = shot with { Sha256 = Convert.ToHexString(SHA256.HashData(png)) };
                    using (var file = new FileStream(Path.Combine(Folder!, shot.File), FileMode.CreateNew, FileAccess.Write))
                        file.Write(png);
                    File.AppendAllText(Path.Combine(Folder!, "frames.jsonl"),
                        JsonSerializer.Serialize(item, JsonSerializerOptions.Web) + "\n");
                    _entries.Add(item);
                    _bytes += png.Length;
                }
                catch (Exception ex) when (IsFailure(ex)) { Failed(ex); finished = true; }
            }
        }
    }

    private void Failed(Exception ex)
    {
        _limited = true;
        log.Add("discovery.archiveFailed", ex.GetType().Name);
    }

    private void Limit(int count)
    {
        _limited = true;
        log.Add("discovery.archiveLimit", count.ToString());
    }

    private static Frame? Restore(string folder, Snapshot shot)
    {
        var file = new FileInfo(Path.Combine(folder, shot.File));
        if (!file.Exists || file.Length > MaxBytes) return null;
        var bytes = File.ReadAllBytes(file.FullName);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != shot.Sha256) return null;
        using var source = Cv2.ImDecode(bytes, ImreadModes.Unchanged);
        if (source.Empty() || source.Type() != MatType.CV_8UC4 || !source.GetArray(out Vec4b[] pixels)) return null;
        var bgra = System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
        return new Frame(0, shot.CapturedMs, shot.CapturedMs, source.Width, source.Height, 4 * source.Width,
            bgra, new PixelRect(0, 0, source.Width, source.Height), CaptureMode.Auto, pooled: false);
    }

    private static IconHit? Corroborate(TrackedIcon source, IconHit[] replayed, long capturedMs,
        Dictionary<string, long> verified)
    {
        if (!source.Hit.InWorld || source.Hit.Kind == DiscoveryVision.Special &&
            (!verified.TryGetValue(source.Track, out long eligible) || capturedMs < eligible))
            return null;
        var matches = replayed.Where(h => h.Kind == source.Hit.Kind &&
            double.Hypot(h.Dx - source.Hit.Dx, h.Dy - source.Hit.Dy) <= 2).ToArray();
        return matches.Length == 1 ? matches[0] with { InWorld = true } : null;
    }

    public sealed record Audit(string File, string MapId, WorldPoint Position, bool Valid,
        int Live, int Detected, int Matched);

    /// <summary>Read-only inspection of a single archive. Metadata can never add a discovery to a journal.</summary>
    public static IEnumerable<Audit> Inspect(string folder, DiscoveryVision vision)
    {
        string path = Path.Combine(folder, "frames.jsonl");
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Manifest too large");
        var entries = File.ReadLines(path).Take(MaxFrames).Select(line =>
            JsonSerializer.Deserialize<Snapshot>(line, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Invalid manifest")).ToArray();
        if (entries.Length == 0 || entries.Any(x => string.IsNullOrEmpty(x.File) ||
            Path.GetFileName(x.File) != x.File || x.File.Contains(':') ||
            !x.File.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            x.MapId != entries[0].MapId || x.Run != entries[0].Run || x.Hits == null || x.Approved == null))
            throw new InvalidDataException("Invalid archive");
        var approved = new Dictionary<string, long>();
        foreach (var shot in entries)
            foreach (string id in shot.Approved) approved[id] = shot.ApprovedAfter ?? shot.CapturedMs;
        foreach (var entry in entries)
        {
            using var frame = Restore(folder, entry);
            var detections = frame == null ? [] : vision.Observe(frame, frame.Content, miniOnly: true);
            int matched = entry.Hits.Count(h => Corroborate(h, detections, entry.CapturedMs, approved) != null);
            yield return new(entry.File, entry.MapId, entry.Position, frame != null, entry.Hits.Length,
                detections.Length, matched);
        }
    }

    // Called once after the scanner hands off this day's model and evidence.
    public async Task CompleteAsync(DiscoveryVision vision)
    {
        if (!_queue.Writer.TryComplete()) return;
        if (_writer == null) return;
        await _writer.ConfigureAwait(false);
        if (_dropped > 0) log.Add("discovery.archiveBusy", _dropped.ToString());
        if (Folder == null || Count == 0) return;
        var groups = new Dictionary<(DateTime, string), List<(long At, WorldPoint Origin, IconHit Hit)>>();
        var results = new List<IconLocation>();
        int rejected = 0;
        foreach (var shot in _entries)
        {
            try
            {
                using var frame = Restore(Folder, shot);
                if (frame == null) { rejected++; continue; }
                var icons = vision.Observe(frame, frame.Content, miniOnly: true);
                Rechecked++;
                foreach (var live in shot.Hits)
                {
                    if (Corroborate(live, icons, shot.CapturedMs, _verified) is not { } match) continue;
                    var key = (shot.Time.Date, live.Track);
                    if (!groups.TryGetValue(key, out var points)) groups[key] = points = [];
                    points.Add((shot.CapturedMs, shot.Position, match));
                }
            }
            catch (Exception ex) when (IsFailure(ex)) { rejected++; }
        }
        var survey = new DiscoverySurvey(atlas, miniMetersPerPixel);
        foreach (var ((day, track), points) in groups)
        {
            if (survey.Refine(track, points) is not { } fix) continue;
            // Keep the original track, its co-visible peers and the original local day.
            // A replay cannot turn a previously unverified suspicion into a new sighting.
            if (!_proofs.TryGetValue(track, out var proof)) continue;
            var capture = _entries.Last(s => s.Time.Date == day && s.CapturedMs == points[^1].At);
            journal.RecordDiscovery(KiboResources.Origin(runId, exploring), fix.Kind, fix.Position, atlas.Id, fix.Detail, fix.Quality, proof, capture.Time);
            results.Add(fix with { Proof = proof });
        }
        try
        {
            using var file = new FileStream(Path.Combine(Folder, "review.json"), FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(file, new { runId, atlas.Id, Count, Rechecked, rejected, dropped = _dropped, results },
                JsonSerializerOptions.Web);
            log.Add("discovery.archive", $"{Rechecked}/{Count}");
        }
        catch (Exception ex) when (IsFailure(ex)) { log.Add("discovery.archiveFailed", ex.GetType().Name); }
    }
}
