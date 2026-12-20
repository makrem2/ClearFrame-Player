namespace ClearFrame.Domain;

public sealed record CoverageSegment(
    TimeInterval Interval, EvidenceModality Modality, ScanQuality Quality, CoverageState State);

public sealed record FrontierResult(
    MediaTimestamp SafeFrontier, MediaTimestamp ProvisionalFrontier, string? BlockingReason);

public static class SafePlaybackFrontier
{
    /// <summary>
    /// End of the contiguous interval from <paramref name="startPoint"/> where every required
    /// modality has Complete coverage at &gt;= the profile quality. Provisional coverage is
    /// reported separately and never counts as safe (PROJECT_CONTEXT P-07/P-22, SAD section 7).
    /// A Failed/Unavailable required modality blocks the frontier and is named, never
    /// silently treated as clear.
    /// </summary>
    public static FrontierResult Compute(
        IReadOnlyList<CoverageSegment> segments, FilterProfile profile,
        bool hasTextSubtitleTrack, MediaTimestamp startPoint, MediaTimestamp duration)
    {
        var required = profile.RequiredModalities(hasTextSubtitleTrack);
        var safe = Advance(segments, required, profile.Quality, startPoint, duration, provisional: false, out var blocker);
        var provisional = Advance(segments, required, ScanQuality.Fast, startPoint, duration, provisional: true, out _);
        if (provisional < safe) provisional = safe;
        if (safe < duration && blocker is null)
        {
            // Coverage existed from the start point but ends at `safe`: name the
            // modality missing at the stall point, not at the start point.
            Advance(segments, required, profile.Quality, safe, duration, provisional: false, out blocker);
        }
        return new FrontierResult(safe, provisional,
            safe >= duration ? null : blocker ?? "Analysis has not covered beyond this point yet.");
    }

    // Merged-interval intersection: O(n log n) in segment count, no per-iteration
    // LINQ scans. The previous implementation rescanned every segment for every
    // modality on every cursor step (O(n^2) with allocations on the playback path).
    private static MediaTimestamp Advance(
        IReadOnlyList<CoverageSegment> segments, IReadOnlySet<EvidenceModality> required,
        ScanQuality minQuality, MediaTimestamp start, MediaTimestamp duration,
        bool provisional, out string? blocker)
    {
        blocker = null;
        if (start >= duration) return duration;
        List<TimeInterval>? intersection = null;
        foreach (var modality in required.OrderBy(m => (int)m))
        {
            var merged = Merge(segments
                .Where(s => s.Modality == modality && s.Quality >= minQuality
                            && (s.State == CoverageState.Complete
                                || (provisional && s.State == CoverageState.Provisional)))
                .Select(s => s.Interval));
            intersection = intersection is null ? merged : Intersect(intersection, merged);
            if (intersection.Count == 0) break;
        }
        var covering = intersection?.FirstOrDefault(i => i.Contains(start));
        if (covering is not null)
            return covering.End > duration ? duration : covering.End;

        // Name the first required modality that does not cover the stall point.
        foreach (var modality in required.OrderBy(m => (int)m))
        {
            var covered = segments.Any(s => s.Modality == modality && s.Interval.Contains(start)
                && s.Quality >= minQuality
                && (s.State == CoverageState.Complete
                    || (provisional && s.State == CoverageState.Provisional)));
            if (covered) continue;
            var failed = segments.FirstOrDefault(s => s.Modality == modality
                && s.Interval.Contains(start)
                && s.State is CoverageState.Failed or CoverageState.Unavailable);
            blocker = failed is not null
                ? $"{modality} analysis is {failed.State.ToString().ToLowerInvariant()} for this interval; it is not treated as clear."
                : $"{modality} analysis has not completed for this interval yet.";
            break;
        }
        return start;
    }

    private static List<TimeInterval> Merge(IEnumerable<TimeInterval> intervals)
    {
        var merged = new List<TimeInterval>();
        foreach (var interval in intervals.Where(i => i.IsValid).OrderBy(i => i.Start))
        {
            if (merged.Count > 0 && merged[^1].OverlapsOrTouches(interval))
                merged[^1] = new(merged[^1].Start,
                    merged[^1].End > interval.End ? merged[^1].End : interval.End);
            else merged.Add(interval);
        }
        return merged;
    }

    private static List<TimeInterval> Intersect(List<TimeInterval> a, List<TimeInterval> b)
    {
        var result = new List<TimeInterval>();
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            var start = a[i].Start > b[j].Start ? a[i].Start : b[j].Start;
            var end = a[i].End < b[j].End ? a[i].End : b[j].End;
            if (end > start) result.Add(new(start, end));
            if (a[i].End < b[j].End) i++; else j++;
        }
        return result;
    }
}

/// <summary>
/// One-occurrence frontier override (master instruction section 7; PROJECT_CONTEXT P-21).
/// An override authorizes crossing the frontier value it was granted at, once. When analysis
/// later stalls at a further frontier, a new explicit override is required: protection is
/// never silently disabled for the rest of the film, and the interval is never marked clean.
/// NOTE: PROJECT_CONTEXT says "once for the current playback session" while the Phase 0
/// instruction says "for one occurrence". This implements one-occurrence (the stricter,
/// safer reading); see docs/PHASE0_DOCUMENTATION_AUDIT.md item C-01 for the decision needed.
/// </summary>
public sealed class FrontierOverrideGate
{
    // Granted from the UI thread, consulted on backend position threads.
    private readonly object _lock = new();
    private MediaTimestamp? _grantedAtFrontier;
    public bool HasActiveOverride { get { lock (_lock) return _grantedAtFrontier is not null; } }

    public void GrantOverride(MediaTimestamp frontier)
    { lock (_lock) _grantedAtFrontier = frontier; }

    /// <summary>True if playback may be at/past <paramref name="position"/> given the frontier.
    /// Consumes the override when the playhead is past the granted frontier and analysis has
    /// caught up beyond the playhead (override no longer needed) or a new stall is reached.</summary>
    public bool MayPlayAt(MediaTimestamp position, MediaTimestamp frontier)
    {
        lock (_lock)
        {
            if (position < frontier) { _grantedAtFrontier = null; return true; }
            // Still inside the one authorized crossing while the frontier has not
            // advanced past the playhead (that case clears the grant above).
            // Bounded: one crossing authorizes at most 120s past the granted
            // frontier; beyond that a new explicit override is required.
            return _grantedAtFrontier is { } granted && granted <= frontier
                && position >= granted
                && position.TotalSeconds <= granted.TotalSeconds + 120;
        }
    }

    public void Reset() { lock (_lock) _grantedAtFrontier = null; }
}
