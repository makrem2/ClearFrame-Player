namespace ClearFrame.Domain;

public enum PlaybackActionKind { Continue, SkipTo, HoldForReview, PauseAtFrontier }
public sealed record PlaybackAction(PlaybackActionKind Kind, MediaTimestamp? Target, string Reason);

public static class SkipPlanner
{
    /// <summary>Merges overlapping/adjacent actionable intervals (with padding) so adjacent
    /// scenes produce one seek, never a skip loop (PRD FR-012).</summary>
    public static IReadOnlyList<TimeInterval> MergeActionable(
        IEnumerable<DetectedEvent> events, FilterProfile profile, MediaTimestamp duration)
    {
        profile.Validate();
        foreach (var e in events) e.Validate();
        var intervals = events
            .Where(e => profile.EnabledCategories.Contains(e.Category))
            .Where(e => e.ReviewState is ReviewState.Confirmed or ReviewState.UserSkipped)
            .Select(e => new TimeInterval(
                e.Interval.Start - TimeSpan.FromMilliseconds(profile.PrePaddingMs),
                Min(e.Interval.End + TimeSpan.FromMilliseconds(profile.PostPaddingMs), duration)))
            .Where(i => i.IsValid)
            .OrderBy(i => i.Start).ToList();

        var merged = new List<TimeInterval>();
        foreach (var interval in intervals)
        {
            if (merged.Count > 0 && merged[^1].OverlapsOrTouches(interval))
                merged[^1] = new TimeInterval(merged[^1].Start, Max(merged[^1].End, interval.End));
            else merged.Add(interval);
        }
        return merged;
    }

    public static PlaybackAction Decide(
        MediaTimestamp position, IReadOnlyList<DetectedEvent> events,
        FilterProfile profile, MediaTimestamp duration,
        MediaTimestamp safeFrontier, FrontierOverrideGate overrideGate) =>
        Decide(position, ReviewCandidates(events, profile),
               MergeActionable(events, profile, duration), profile, safeFrontier, overrideGate);

    public static IReadOnlyList<DetectedEvent> ReviewCandidates(
        IEnumerable<DetectedEvent> events, FilterProfile profile) =>
        events.Where(e => profile.EnabledCategories.Contains(e.Category))
              .Where(e => e.ReviewState is ReviewState.ReviewRequired or ReviewState.Deferred)
              .OrderBy(e => e.Interval.Start).ToList();

    /// <summary>Hot-path overload with pre-merged intervals. Position callbacks fire
    /// several times per second; re-merging and re-sorting every event on each tick
    /// was O(n log n) allocation churn for an unchanged timeline.</summary>
    public static PlaybackAction Decide(
        MediaTimestamp position, IReadOnlyList<DetectedEvent> reviewCandidates,
        IReadOnlyList<TimeInterval> mergedActionable,
        FilterProfile profile, MediaTimestamp safeFrontier, FrontierOverrideGate overrideGate)
    {
        // Review-required events hold playback at their start (proposed safe default,
        // PROJECT_CONTEXT section 9) and take precedence over the frontier pause so the
        // user is told why. Deferred is treated as still-unresolved: it must not become
        // a silent allow (audit item C-02).
        var review = reviewCandidates
            .FirstOrDefault(e => position >= e.Interval.Start - TimeSpan.FromMilliseconds(profile.PrePaddingMs)
                                 && position < e.Interval.End);
        if (review is not null)
            return new(PlaybackActionKind.HoldForReview, review.Interval.Start,
                $"Uncertain {review.Category} detection needs review (Skip / Allow / Defer).");

        foreach (var interval in mergedActionable)
            if (interval.Contains(position))
                return new(PlaybackActionKind.SkipTo, interval.End,
                    "Filtered interval; seeking to its end plus post-padding.");

        if (!overrideGate.MayPlayAt(position, safeFrontier))
            return new(PlaybackActionKind.PauseAtFrontier, safeFrontier,
                "Analysis has not covered beyond this point yet.");

        return new(PlaybackActionKind.Continue, null, "Covered and no filtered interval here.");
    }

    private static MediaTimestamp Min(MediaTimestamp a, MediaTimestamp b) => a < b ? a : b;
    private static MediaTimestamp Max(MediaTimestamp a, MediaTimestamp b) => a > b ? a : b;
}
