using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public readonly record struct IconLocation(string Kind, WorldPoint Position, int Quality, string Detail,
    DiscoveryProof? Proof = null);
public readonly record struct TrackedIcon(IconHit Hit, string Track, bool Verified);
public enum ReviewEvent { None, Started, Passed, Rejected }

/// <summary>North-up HUD. Interior markers are metric. Markers at the rim only provide bearings.</summary>
public sealed class DiscoverySurvey(AtlasInfo atlas, double miniMetersPerPixel, bool reviewSpecial = false)
{
    private readonly record struct Sample(long At, WorldPoint Origin, WorldPoint Apparent, bool Pinned,
        double X, double Y, bool World, string? Image, int? Range = null);

    internal void AttachRange(string key, long at, int meters)
    {
        var track = _tracks.Find(t => t.Key == key);
        if (track == null) return;
        int i = track.Samples.FindIndex(s => s.At == at && s.World && s.Pinned);
        if (i >= 0) track.Samples[i] = track.Samples[i] with { Range = meters };
    }

    private sealed class Track(string kind)
    {
        public readonly string Kind = kind;
        public readonly string Key = Guid.NewGuid().ToString("N");
        public readonly List<Sample> Samples = [];
        public readonly HashSet<string> Peers = [];
        public int Published, PeerCount;
        public bool Verified;
        public long RetryAt;
        public WorldPoint? Fix;
        public Sample? First;
        public Sample? Last;
        public DiscoveryProof Proof() => new(Key, [.. Peers], First?.At ?? Samples[0].At,
            Last?.At ?? Samples[^1].At, First?.Apparent, Last?.Apparent,
            First?.Image ?? Samples[0].Image, (First ?? Samples[0]).Origin);
    }

    private readonly List<Track> _tracks = [];
    private readonly HashSet<Track> _checking = [];
    private readonly Dictionary<string, WorldPoint> _views = [];
    public string[] Approved { get; private set; } = [];
    public long? ApprovedAfter { get; private set; }
    public bool ReusedView { get; private set; }
    private long _last = long.MinValue;
    private long? _started;
    private WorldPoint? _stationary;
    private bool _moved;
    public bool Reviewing => _started.HasValue;
    public ReviewEvent Review { get; private set; }
    public TrackedIcon[] Seen { get; private set; } = [];

    public void Reset(bool keepConfirmed = false)
    {
        if (!keepConfirmed) { _tracks.Clear(); _views.Clear(); }
        else _tracks.RemoveAll(t => !t.Verified || !t.Fix.HasValue);
        _last = long.MinValue;
        CancelReview();
        Seen = [];
    }

    public void CancelReview()
    {
        _checking.Clear();
        _started = null;
        _stationary = null;
        _moved = false;
        Review = ReviewEvent.None;
    }

    public IReadOnlyList<IconLocation> Add(long capturedMs, WorldPoint origin, IReadOnlyList<IconHit> hits,
        string? image = null)
    {
        Review = ReviewEvent.None;
        Seen = [];
        Approved = [];
        ApprovedAfter = null;
        ReusedView = false;
        if (capturedMs <= _last || !atlas.Contains(origin)) return [];
        if (image != null)
        {
            if (_views.TryGetValue(image, out var actual) && actual.DistanceTo(origin) > 4)
            {
                ReusedView = true;
                CancelReview();
                return [];
            }
            if (_views.Count < 8192) _views.TryAdd(image, origin);
        }
        if (Reviewing && capturedMs - _last > 1100) CancelReview();
        _last = capturedMs;
        // Confirmed metric anchors last for this patrol and local day. A bearing alone
        // expires quickly so it cannot silence a later target in the same direction.
        _tracks.RemoveAll(t => !_checking.Contains(t) && !(t.Verified && t.Fix.HasValue) &&
            capturedMs - t.Samples[^1].At > (t.Verified ? 8000 : t.RetryAt > capturedMs ? 12000 : 2500));
        var samples = new List<(IconHit Hit, Sample Sample)>();
        foreach (var hit in hits)
        {
            double radius = double.Hypot(hit.Dx, hit.Dy);
            if (!double.IsFinite(radius) || radius < 1 || radius > 74 || !double.IsFinite(hit.Score)) continue;
            samples.Add((hit, new(capturedMs, origin, new(origin.X + hit.Dx * miniMetersPerPixel,
                origin.Y + hit.Dy * miniMetersPerPixel), radius >= 64, hit.Dx / radius, hit.Dy / radius, hit.InWorld, image)));
        }
        // Resolve the closest pairs first, independent of score order. A peer that was visible
        // at the same time remains distinct even if later position estimates converge.
        var pairs = from t in _tracks from i in Enumerable.Range(0, samples.Count)
                    where t.Kind == samples[i].Hit.Kind
                    let cost = Distance(t, samples[i].Sample)
                    where double.IsFinite(cost)
                    orderby cost
                    select (t, i);
        var bound = new Track?[samples.Count];
        var used = new HashSet<Track>();
        foreach (var (t, i) in pairs)
            if (bound[i] == null && used.Add(t)) bound[i] = t;
        var active = new List<(Track Track, IconHit Hit)>();
        for (int i = 0; i < samples.Count; i++)
        {
            var (hit, sample) = samples[i];
            var t = bound[i];
            if (t == null)
            {
                t = new(hit.Kind);
                _tracks.Add(t);
            }
            if (t.Verified && t.Fix.HasValue && capturedMs - t.Samples[^1].At > 2500)
                t.Samples.Clear();
            t.Samples.Add(sample);
            if (t.Samples.Count > 48) t.Samples.RemoveAt(0);
            if (!sample.Pinned && sample.World)
            {
                t.First ??= sample;
                t.Last = sample;
            }
            active.Add((t, hit));
        }
        foreach (var (t, _) in active)
            foreach (var (peer, _) in active)
                if (peer != t && peer.Kind == t.Kind) t.Peers.Add(peer.Key);

        var candidates = active.Select(a => a.Track).ToHashSet();
        if (reviewSpecial)
        {
            foreach (var (t, hit) in active)
                if (t.Kind == DiscoveryVision.Special && !t.Verified && t.RetryAt <= capturedMs &&
                    (hit.InWorld || hit.Score >= .65)) _checking.Add(t);
            if (_checking.Count != 0) Examine(capturedMs, origin, candidates);
        }
        Seen = active.Select(a => new TrackedIcon(a.Hit, a.Track.Key, a.Track.Verified)).ToArray();
        List<IconLocation> results = [];
        foreach (var t in candidates)
        {
            if (reviewSpecial && t.Kind == DiscoveryVision.Special && !t.Verified) continue;
            if (Locate(t) is not { } result || !atlas.Contains(result.Position)) continue;
            t.Fix = result.Position;
            if (result.Quality <= t.Published && t.PeerCount == t.Peers.Count) continue;
            t.Published = Math.Max(t.Published, result.Quality);
            t.PeerCount = t.Peers.Count;
            results.Add(result with { Proof = t.Proof() });
        }
        return results;
    }

    // Only fresh stationary frames after the brake count. A single source frame must
    // independently contain both markers. Neither pre-stop nor replay votes qualify.
    private void Examine(long now, WorldPoint origin, HashSet<Track> candidates)
    {
        if (_started == null)
        {
            _started = now;
            Review = ReviewEvent.Started;
            return;
        }
        long start = _started.Value;
        if (now - start < 400) return;
        _stationary ??= origin;
        if (_stationary.Value.DistanceTo(origin) > 3) _moved = true;
        if (now - start < 3000) return;
        bool passed = false;
        foreach (var t in _checking)
        {
            var proof = t.Samples.Where(s => s.At >= start + 400 && s.At <= start + 3000 && s.World).ToArray();
            if (!_moved && proof.Length >= 2 && proof[^1].At - proof[0].At >= 150)
            {
                t.Samples.RemoveAll(s => s.At < start + 400);
                t.First = t.Samples.Where(s => !s.Pinned && s.World).Cast<Sample?>().FirstOrDefault();
                t.Last = t.Samples.Where(s => !s.Pinned && s.World).Cast<Sample?>().LastOrDefault();
                t.Verified = true;
                passed = true;
                candidates.Add(t);
            }
            else t.RetryAt = now + 12000;
        }
        Approved = _checking.Where(t => t.Verified).Select(t => t.Key).ToArray();
        if (passed) ApprovedAfter = start + 400;
        CancelReview();
        Review = passed ? ReviewEvent.Passed : ReviewEvent.Rejected;
    }

    private double Distance(Track track, Sample b)
    {
        var a = track.Samples[^1];
        if (!b.Pinned && (track.Fix.HasValue || !a.Pinned))
        {
            var anchor = track.Fix ?? a.Apparent;
            double delta = anchor.DistanceTo(b.Apparent);
            if (delta <= (track.Verified ? 4.0 : 3.2)) return delta;
            if (track.Kind != DiscoveryVision.Special || track.Last is not { } last || !b.World ||
                b.At - last.At > 2500 || delta > 8) return double.PositiveInfinity;
            double motion = last.Apparent.DistanceTo(b.Apparent);
            return motion <= 2.0 + (b.At - last.At) * .0018 ? 3.2 + motion : double.PositiveInfinity;
        }
        // Near and clipped targets can share a bearing. When one is metric, it must have
        // been far enough from the observer in the clipped frame to reach the rim.
        if (!b.Pinned)
        {
            double dx = b.Apparent.X - a.Origin.X, dy = b.Apparent.Y - a.Origin.Y;
            double residual = Math.Abs(dx * a.Y - dy * a.X);
            return dx * a.X + dy * a.Y >= 58 * miniMetersPerPixel && residual <= 2.8
                ? residual : double.PositiveInfinity;
        }
        // Compare directions at the new observer position without treating the rim as a distance.
        var p = track.Fix ?? a.Apparent;
        double ux = p.X - b.Origin.X, uy = p.Y - b.Origin.Y;
        double cross = Math.Abs(ux * b.Y - uy * b.X);
        double minimum = !a.Pinned || track.Fix.HasValue ? 58 * miniMetersPerPixel : 0;
        double along = ux * b.X + uy * b.Y;
        double allowance = track.Fix.HasValue ? 2.8 : 2.8 + Math.Min(6, a.Origin.DistanceTo(b.Origin) * .65);
        if (along <= minimum || along > 175 * miniMetersPerPixel || cross > allowance)
            return double.PositiveInfinity;
        return cross;
    }

    private IconLocation? Locate(Track track)
    {
        var obs = track.Samples;
        if (obs.Count < 2 || obs[^1].At - obs[0].At < 150) return null;
        int dual = obs.Count(s => s.World);
        if (dual < 2 || obs.Last(s => s.World).At - obs.First(s => s.World).At < 150) return null;
        var direct = obs.Where(s => !s.Pinned && s.World).ToArray();
        WorldPoint pos;
        bool measured = direct.Length >= 2;
        if (measured)
        {
            var centre = new WorldPoint(Median(direct.Select(s => s.Apparent.X)), Median(direct.Select(s => s.Apparent.Y)));
            var clean = direct.Where(s => centre.DistanceTo(s.Apparent) < 2.0).ToArray();
            if (clean.Length < 2 || clean[^1].At - clean[0].At < 150) return null;
            pos = new(clean.Average(s => s.Apparent.X), clean.Average(s => s.Apparent.Y));
        }
        else
        {
            var rays = new List<Sample>();
            foreach (var s in obs)
                if (s.World && s.Pinned && !rays.Any(prev => prev.Origin.DistanceTo(s.Origin) < 2)) rays.Add(s);
            if (rays.Count < 5 || !Triangulate(rays, out pos)) return null;
            // A 3D marker distance can only bound planar distance. Keep the normal
            // five-view path when OCR is absent, ambiguous or an isolated outlier.
            int agree = 0, disagree = 0;
            var origins = new List<WorldPoint>();
            foreach (var sample in obs)
            {
                if (sample.Range is not { } range || origins.Any(o => o.DistanceTo(sample.Origin) < 2)) continue;
                origins.Add(sample.Origin);
                if (sample.Origin.DistanceTo(pos) <= range + Math.Max(3, range * .05)) agree++;
                else disagree++;
            }
            if (disagree >= 2 && disagree > agree) return null;
        }
        int observations = measured ? direct.Length : obs.Count;
        int rank = (measured ? 200 : 100) + Math.Min(16, observations) / 2;
        string method = measured ? "discovery.near" : "discovery.bearings";
        return new(track.Kind, pos, rank, $"{method}|{obs.Count}|{dual}");
    }

    // Replay cannot invent a world match or approve a special. Samples must already be
    // attributed to one observed track and bound to their original, verified live capture.
    internal IconLocation? Refine(string trackId, IReadOnlyList<(long At, WorldPoint Origin, IconHit Hit)> observations)
    {
        if (observations.Count < 2) return null;
        var track = new Track(observations[0].Hit.Kind);
        foreach (var (at, origin, hit) in observations)
        {
            double radius = double.Hypot(hit.Dx, hit.Dy);
            if (!hit.InWorld || hit.Kind != track.Kind || radius is < 1 or > 74 ||
                !atlas.Contains(origin) || track.Samples.Count != 0 && at <= track.Samples[^1].At) continue;
            track.Samples.Add(new(at, origin, new(origin.X + hit.Dx * miniMetersPerPixel,
                origin.Y + hit.Dy * miniMetersPerPixel), radius >= 64, hit.Dx / radius, hit.Dy / radius, true, null));
        }
        if (Locate(track) is not { } result || !atlas.Contains(result.Position)) return null;
        return result with { Detail = result.Detail + "|review",
            Proof = track.Proof() with { Track = trackId } };
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[sorted.Length / 2] + sorted[(sorted.Length - 1) / 2]) / 2;
    }

    // Least squares intersection of half-lines, rejecting near-parallel rays and backward solutions.
    private bool Triangulate(List<Sample> obs, out WorldPoint pos)
    {
        pos = default;
        double aa = 0, ab = 0, bb = 0, ax = 0, bx = 0;
        foreach (var s in obs)
        {
            double a = -s.Y, b = s.X, d = a * s.Origin.X + b * s.Origin.Y;
            aa += a * a; ab += a * b; bb += b * b; ax += a * d; bx += b * d;
        }
        double det = aa * bb - ab * ab;
        if (det < .028 * obs.Count * obs.Count) return false;
        pos = new((bb * ax - ab * bx) / det, (aa * bx - ab * ax) / det);
        double error = 0;
        foreach (var s in obs)
        {
            double dx = pos.X - s.Origin.X, dy = pos.Y - s.Origin.Y;
            double dist = dx * s.X + dy * s.Y;
            double residual = Math.Abs(dx * s.Y - dy * s.X);
            if (dist > 175 * miniMetersPerPixel || dist < 58 * miniMetersPerPixel || residual > 3.0) return false;
            error += residual * residual;
        }
        return error / obs.Count < 1.5;
    }
}

public sealed class PatrolScanner(AtlasInfo atlas, double miniMetersPerPixel, string? modelRoot,
    double sampleMeters = 50, bool exploring = false, ReadText? read = null, string? locale = null) : IDisposable
{
    private readonly WorldRange? _range = read != null && locale != null ? new(read, locale) : null;
    private readonly DiscoverySurvey _survey = new(atlas, miniMetersPerPixel, reviewSpecial: !exploring);
    private DiscoveryVision? _vision;
    private long _frame = -1;
    private long _next;
    public bool Disabled { get; private set; }
    public long? ScannedFrame { get; private set; }
    private DiscoveryArchive? _archive;
    private DateTime _day;
    private Task _review = Task.CompletedTask;
    public IconHit[] LastHits { get; private set; } = [];

    public void Reset()
    {
        _survey.Reset(keepConfirmed: true);
        _range?.Reset();
        ScannedFrame = null;
        _archive?.Discontinuity();
        _frame = -1;
        _next = 0;
        LastHits = [];
    }

    public bool Scan(Frame frame, Scene scene, WorldPoint position, RunContext run)
    {
        if (Disabled || scene.Page != "ap.world" || scene.Overlay != null || scene.InCombat ||
            scene.MiniMap is not { } region || frame.Sequence != scene.FrameId ||
            run.Live.Confidence < .43 || !atlas.Contains(position))
        {
            _survey.CancelReview();
            return false;
        }
        if (frame.Sequence == _frame || frame.CapturedMs < _next) return _survey.Reviewing;
        _frame = frame.Sequence;
        _next = frame.CapturedMs + 220;
        try
        {
            var now = DateTimeOffset.Now;
            if (_day != now.Date)
            {
                _day = now.Date;
                _survey.Reset();
                FinishDay();
            }
            _vision ??= DiscoveryVision.Open(modelRoot);
            if (_vision == null)
            {
                Disabled = true;
                run.Log.Add("discovery.disabled");
                return false;
            }
            LastHits = _vision.Observe(frame, region);
            _range?.Collect(_survey, frame);
            var fixes = _survey.Add(frame.CapturedMs, position, LastHits, _vision.Fingerprint);
            if (!_survey.ReusedView && _vision.RangeBox is { } box && _survey.Seen is [{ Hit.InWorld: true } hit])
                _range?.Schedule(frame, box, hit.Track);
            if (!_survey.ReusedView) ScannedFrame = frame.Sequence;
            if (_survey.Review != ReviewEvent.None)
                run.Log.Add(_survey.Review switch {
                    ReviewEvent.Started => "discovery.review", ReviewEvent.Passed => "discovery.verified",
                    _ => "discovery.unverified" });
            foreach (var fix in fixes)
                run.Journal.RecordDiscovery(KiboResources.Origin(run.Id, exploring), fix.Kind, fix.Position, atlas.Id, fix.Detail, fix.Quality, fix.Proof, now);
            _archive ??= new DiscoveryArchive(atlas, miniMetersPerPixel, sampleMeters, run.Id, run.Journal, run.Log, exploring);
            _archive.Capture(frame, region, position, _survey, fixes, now);
            return _survey.Reviewing;
        }
        catch (Exception ex) when (ex is OpenCvSharp.OpenCVException or ArgumentException or IOException)
        {
            run.Log.Add("discovery.failed", ex.GetType().Name);
            _survey.CancelReview();
            _next = frame.CapturedMs + 1800;
            return false;
        }
    }

    public void Encounter(Frame frame, PixelRect mini, IconHit hit, WorldPoint? position, RunContext run)
    {
        var archive = new DiscoveryArchive(atlas, miniMetersPerPixel, sampleMeters, run.Id, run.Journal, run.Log);
        _review = Task.WhenAll(_review, archive.EncounterAsync(frame, mini, hit, position, run.Live.GoalIndex));
    }

    private void FinishDay()
    {
        if (_vision is not { } model) return;
        var archive = _archive;
        _archive = null;
        _vision = null;
        var review = Task.Run(async () =>
        {
            using (model)
            {
                if (archive != null) await archive.CompleteAsync(model).ConfigureAwait(false);
            }
        });
        _review = Task.WhenAll(_review, review);
    }

    public void Dispose()
    {
        FinishDay();
        _review.GetAwaiter().GetResult();
    }
}
