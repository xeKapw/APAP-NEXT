namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>
/// One detected rhythm note in the detector's fixed 1920x1080 coordinate space.
/// The shared <see cref="RhythmNote"/> has no clipped flag, so the detector exposes this
/// richer record; <see cref="RhythmVision.Read"/> maps it back for legacy callers.
/// </summary>
public sealed record RhythmMark(string Color, double Head, double Tail, double Y, bool Long, bool Clipped = false)
{
    private static readonly string[] BlueKeys = ["a"];
    private static readonly string[] RedKeys = ["d"];
    private static readonly string[] PurpleKeys = ["a", "d"];
    private static readonly string[] NoKeys = [];

    public bool Blue => Color == "blue";
    public bool Red => Color == "red";
    public bool Purple => Color == "purple";

    /// <summary>The original task's logical keys: blue=a, red=d, purple=a+d.</summary>
    public IReadOnlyList<string> Keys => Color switch
    {
        "blue" => BlueKeys,
        "red" => RedKeys,
        "purple" => PurpleKeys,
        _ => NoKeys
    };

    public RhythmNote ToNote() => new(Color, Head, Tail, Y, Long);
}

/// <summary>
/// Timing/state-machine port of ok-ap's <c>RhythmPlayer</c>. Times are seconds on one
/// monotonic clock; <c>observedAt</c> is the capture timestamp on that same clock.
/// Head/tail positions are detector-normalized x coordinates (1920-wide space).
/// </summary>
public sealed class RhythmPlayer
{
    public const double MinHitInterval = 0.06; // the game merges A/D presses within 40 ms into purple
    public const double MaxHitLateness = 0.10;
    private const double JudgeX = RhythmVision.JudgeX;
    private const double DefaultSpeed = 720.0;

    private static readonly string[] KeyA = ["a"];
    private static readonly string[] KeyD = ["d"];
    private static readonly string[] KeyAD = ["a", "d"];
    private static readonly string[] KeyNone = [];

    private readonly List<Track> _tracks = [];
    private readonly List<HeldNote> _holds = [];
    private double _lastHitAt = double.NegativeInfinity;

    /// <summary>Rolling note speed in normalized pixels per second.</summary>
    public double Speed { get; private set; } = DefaultSpeed;

    /// <summary>Earliest held-note release time (seconds); 0 when no note is held.</summary>
    public double ReleaseAt => _holds.Count == 0 ? 0.0 : _holds.Min(hold => hold.ReleaseAt);

    /// <summary>Currently required logical keys in the original "a", "d" order.</summary>
    public IReadOnlyList<string> Held => HeldKeys();

    public int HitCount => _tracks.Count(track => track.Hit);

    /// <summary>
    /// Feed one frame of notes and the current time. <paramref name="leadSeconds"/> is the
    /// input delay (seconds). Pass <paramref name="observedAt"/> only for real observations;
    /// timer-only updates omit it so the observation time defaults to <paramref name="now"/>.
    /// </summary>
    public (IReadOnlyList<string> Keys, RhythmMark? Hit) Update(
        IReadOnlyList<RhythmMark> notes, double now, double leadSeconds, double? observedAt = null)
    {
        double observed = observedAt ?? now;
        _tracks.RemoveAll(track => now - track.Seen >= 0.8);
        var available = new List<Track>(_tracks);
        var predictions = new Dictionary<Track, double>(ReferenceEqualityComparer.Instance);
        foreach (var track in _tracks) predictions[track] = track.Predict(observed);
        var residuals = new List<double>();
        var observedTracks = new HashSet<Track>(ReferenceEqualityComparer.Instance);
        var hits = new List<(double Deadline, Track Track, RhythmMark Hit)>();

        foreach (var note in notes)
        {
            if (note.Head < JudgeX + 220) continue;
            Track? chosen = null;
            double best = double.PositiveInfinity;
            foreach (var candidate in available)
            {
                if (candidate.Note.Color != note.Color) continue;
                double allowed = Math.Max(38, Math.Max(candidate.Speed * 0.1,
                    candidate.Speed * Math.Max(0, observed - candidate.Seen) * (candidate.Fitted ? 0.35 : 2)));
                double error = Math.Abs(note.Head - candidate.Predict(observed));
                if (error < allowed && error < best)
                {
                    chosen = candidate;
                    best = error;
                }
            }
            if (chosen is null)
            {
                // Only residual effects/consumed notes sit at the judge circle; real notes
                // enter through the clear region on the right first.
                if (note.Head < 1000 || note.Head > 1400) continue;
                chosen = new Track(note, observed, Speed, note.Head);
                chosen.Observe(note, observed);
                _tracks.Add(chosen);
            }
            else
            {
                available.Remove(chosen);
                if (chosen.Fitted) residuals.Add(note.Head - predictions[chosen]);
                chosen.Observe(note, observed);
            }
            observedTracks.Add(chosen);
        }

        var speeds = new List<double>();
        foreach (var track in _tracks)
            if (track.Fitted) speeds.Add(track.MeasuredSpeed);
        // A timer callback has no new observation; an expired old track must not move a
        // plain deadline that has already been scheduled.
        if (speeds.Count > 0 && _tracks.Any(track => track.Fitted && observedTracks.Contains(track)))
            Speed = Median(speeds);

        // Every track uses the same rolling speed and this frame's displacement, preserving
        // spacing and order for notes that are temporarily covered.
        double correction = residuals.Count > 0 ? Median(residuals) : 0.0;
        foreach (var track in _tracks)
        {
            track.Speed = Speed;
            track.FittedHead = observedTracks.Contains(track)
                ? track.Note.Head
                : predictions[track] + correction;
            track.ModelAt = observed;
        }

        // Releases also compensate for input delay. No extra lag is added so the next short
        // note has room to be pressed.
        foreach (var hold in _holds)
        {
            if (hold.Color is null) continue;
            hold.Speed = Speed;
            RhythmMark? body = null;
            foreach (var note in notes)
            {
                if (note.Color != hold.Color || !note.Long || note.Clipped ||
                    note.Head > JudgeX + 220 || note.Tail <= JudgeX) continue;
                if (body is null || note.Tail > body.Tail) body = note;
            }
            if (body is null) continue;
            double releaseAt = observed + (body.Tail - JudgeX) / hold.Speed - leadSeconds;
            if ((hold.Uncertain && releaseAt >= hold.EstimatedRelease - 0.1) ||
                Math.Abs(releaseAt - hold.EstimatedRelease) <= 0.2)
            {
                if (hold.TailSamples.Count == 0 || observed > hold.TailSamples[^1].At)
                {
                    hold.TailSamples.Add((observed, releaseAt));
                    hold.TailSamples.RemoveAll(sample => observed - sample.At > 1.2);
                }
                double low = double.PositiveInfinity, high = double.NegativeInfinity;
                foreach (var sample in hold.TailSamples)
                {
                    low = Math.Min(low, sample.End);
                    high = Math.Max(high, sample.End);
                }
                if (hold.TailSamples.Count >= 3 && observed - hold.TailSamples[0].At >= 0.12 && high - low < 0.08)
                {
                    hold.ReleaseAt = Median(hold.TailSamples.Select(sample => sample.End));
                    hold.EstimatedRelease = hold.ReleaseAt;
                    hold.Uncertain = false;
                }
            }
        }
        ClampRelease(leadSeconds);
        _holds.RemoveAll(hold => !(now < hold.ReleaseAt));

        foreach (var track in _tracks)
        {
            var note = track.Note;
            double predicted = track.Predict(now);
            double oldestHead = JudgeX - track.Speed * MaxHitLateness;
            if (predicted < oldestHead) track.Hit = true; // a missed cutoff must not block later input
            if (!track.Hit && track.Fitted && now >= _lastHitAt + MinHitInterval &&
                now - track.Seen < 0.65 &&
                oldestHead <= predicted && predicted <= JudgeX + leadSeconds * track.Speed &&
                !_holds.Any(hold => hold.Color is not null || SharesKey(hold.Keys, note.Keys)))
            {
                double displacement = note.Head - predicted;
                var hit = note with { Head = predicted, Tail = note.Tail - displacement };
                hits.Add((track.JudgeAt, track, hit));
            }
        }

        (double Deadline, Track Track, RhythmMark Hit)? selected = null;
        foreach (var hit in hits)
            if (selected is null || hit.Deadline < selected.Value.Deadline) selected = hit;
        if (selected is { } due)
        {
            due.Track.Hit = true;
            _lastHitAt = now;
            double releaseAt = now + (due.Hit.Long
                ? Math.Max(0, due.Hit.Tail - JudgeX) / due.Track.Speed - leadSeconds
                : 0.045);
            var hold = new HeldNote(due.Hit.Keys, due.Hit.Long ? due.Hit.Color : null,
                due.Hit.Long && due.Hit.Clipped ? double.PositiveInfinity : releaseAt,
                due.Track.Speed, releaseAt, due.Hit.Clipped);
            _holds.Add(hold);
            ClampRelease(leadSeconds);
            return (Held, due.Hit);
        }
        return (Held, null);
    }

    /// <summary>Next time (seconds) the caller should feed an empty update; +infinity when idle.</summary>
    public double NextDeadline(double leadSeconds)
    {
        double next = double.PositiveInfinity;
        foreach (var track in _tracks)
        {
            if (track.Hit || !track.Fitted) continue;
            double deadline = Math.Max(track.JudgeAt - leadSeconds, _lastHitAt + MinHitInterval);
            double conflicts = double.NegativeInfinity;
            bool blocked = false;
            foreach (var hold in _holds)
            {
                if (hold.Color is null && !SharesKey(hold.Keys, track.Note.Keys)) continue;
                conflicts = blocked ? Math.Max(conflicts, hold.ReleaseAt) : hold.ReleaseAt;
                blocked = true;
            }
            if (blocked) deadline = Math.Max(deadline, conflicts);
            if (deadline < next) next = deadline;
        }
        foreach (var hold in _holds)
            if (hold.ReleaseAt < next) next = hold.ReleaseAt;
        return next;
    }

    private void ClampRelease(double leadSeconds)
    {
        foreach (var hold in _holds)
        {
            if (hold.Color is null) continue;
            double? nearest = null;
            foreach (var track in _tracks)
            {
                if (track.Hit || !track.Fitted) continue;
                double at = track.JudgeAt - leadSeconds;
                if (nearest is null || at < nearest) nearest = at;
            }
            if (nearest is { } conflict)
                hold.ReleaseAt = Math.Min(hold.ReleaseAt, conflict - 0.045);
        }
    }

    private IReadOnlyList<string> HeldKeys()
    {
        bool a = false, d = false;
        foreach (var hold in _holds)
            foreach (string key in hold.Keys)
            {
                if (key == "a") a = true;
                else if (key == "d") d = true;
            }
        return a && d ? KeyAD : a ? KeyA : d ? KeyD : KeyNone;
    }

    private static bool SharesKey(IReadOnlyList<string> first, IReadOnlyList<string> second)
    {
        foreach (string left in first)
            foreach (string right in second)
                if (left == right) return true;
        return false;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.ToArray();
        if (sorted.Length == 0) return 0;
        Array.Sort(sorted);
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2.0;
    }

    private sealed class HeldNote(IReadOnlyList<string> keys, string? color, double releaseAt,
        double speed, double estimatedRelease, bool uncertain)
    {
        public IReadOnlyList<string> Keys { get; } = keys;
        public string? Color { get; } = color;
        public double ReleaseAt { get; set; } = releaseAt;
        public double Speed { get; set; } = speed;
        public double EstimatedRelease { get; set; } = estimatedRelease;
        public List<(double At, double End)> TailSamples { get; } = [];
        public bool Uncertain { get; set; } = uncertain;
    }

    private sealed class Track
    {
        private readonly List<(double At, double Head)> _history = [];
        private readonly List<bool> _longVotes = [];
        private readonly List<(double At, double Size)> _lengthSamples = [];
        private bool? _long;
        private double? _length;

        public Track(RhythmMark note, double seen, double speed, double fittedHead)
        {
            Note = note;
            Seen = seen;
            Speed = speed;
            FittedHead = fittedHead;
        }

        public RhythmMark Note { get; private set; }
        public double Seen { get; private set; }
        public bool Hit { get; set; }
        public double Speed { get; set; }
        public double FittedHead { get; set; }
        public bool Fitted { get; private set; }
        public double MeasuredSpeed { get; private set; } = DefaultSpeed;
        public double? ModelAt { get; set; }

        public double ModelTime => ModelAt ?? Seen;
        public double JudgeAt => ModelTime + (FittedHead - JudgeX) / Speed;
        public double Predict(double at) => FittedHead - Speed * (at - ModelTime);

        public void Observe(RhythmMark note, double at)
        {
            if (_history.Count > 0 && at <= Seen) return;
            if (note.Head >= 1000)
            {
                _longVotes.Add(note.Long);
                if (_longVotes.Count > 3) _longVotes.RemoveAt(0);
                if (_longVotes.Count >= 3)
                {
                    if (_long is null) _long = _longVotes.Count(vote => vote) >= 2;
                    else if (_long is false && _longVotes.All(vote => vote)) _long = true;
                }
            }
            if (note.Long && (!note.Clipped || note.Tail < 1600))
            {
                _lengthSamples.Add((at, note.Tail - note.Head));
                _lengthSamples.RemoveAll(sample => at - sample.At > 0.6);
                double tolerance = Math.Max(8, Speed * 0.02);
                List<(double At, double Size)>? stable = null;
                for (int index = 0; index < _lengthSamples.Count; index++)
                {
                    double center = _lengthSamples[index].Size;
                    var group = _lengthSamples.Where(sample => Math.Abs(sample.Size - center) < tolerance).ToList();
                    if (stable is null || group.Count > stable.Count ||
                        (group.Count == stable.Count && group[^1].At - group[0].At > stable[^1].At - stable[0].At))
                        stable = group;
                }
                if (stable is { Count: >= 3 } && stable[^1].At - stable[0].At >= 0.12)
                {
                    double length = Median(stable.Select(sample => sample.Size));
                    if (_length is null || length > _length || !note.Clipped) _length = length;
                }
            }
            if (_long is not null)
            {
                if (_long.Value && !note.Long)
                    note = note with { Tail = note.Head + Note.Tail - Note.Head, Clipped = Note.Clipped };
                note = note with { Long = _long.Value };
            }
            if (note.Long && _length is not null) note = note with { Tail = note.Head + _length.Value, Clipped = false };
            Note = note;
            Seen = at;
            ModelAt = at;
            _history.Add((at, note.Head));
            _history.RemoveAll(point => at - point.At > 0.7);
            FittedHead = note.Head;
            if (_history.Count >= 3 && at - _history[0].At >= 0.08)
            {
                double meanTime = 0, meanHead = 0;
                foreach (var point in _history)
                {
                    meanTime += point.At - at;
                    meanHead += point.Head;
                }
                meanTime /= _history.Count;
                meanHead /= _history.Count;
                double covariance = 0, variance = 0;
                foreach (var point in _history)
                {
                    double time = point.At - at;
                    covariance += (time - meanTime) * (point.Head - meanHead);
                    variance += (time - meanTime) * (time - meanTime);
                }
                double velocity = -covariance / variance;
                if (velocity > 75 && velocity < 4000)
                {
                    Speed = velocity;
                    MeasuredSpeed = velocity;
                    FittedHead = meanHead + velocity * meanTime;
                    Fitted = true;
                }
            }
        }
    }
}
