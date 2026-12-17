using ClearFrame.Domain;
using ClearFrame.Media.Abstractions;

namespace ClearFrame.Application;

/// <summary>
/// Applies the filtering policy to a playback engine. UI-independent and unit-testable
/// against a fake engine; the same coordinator serves Desktop, SDK and CLI preview.
/// Position callbacks arrive on backend threads: state transitions are serialized
/// through one semaphore, seeks are de-duplicated against stale position echoes,
/// and subscriber notifications are raised outside the gate so a handler that
/// calls back into the coordinator cannot deadlock it.
/// The events list is treated as an immutable snapshot; pass a new list when
/// analysis or review state changes (merged intervals are cached per snapshot).
/// </summary>
public sealed class PlaybackCoordinator : IAsyncDisposable
{
    private readonly IPlaybackEngine _engine;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MediaTimestamp? _seekInFlightTo;
    private MediaTimestamp? _seekInFlightFrom;
    private MediaTimestamp? _lastPosition;
    private TimeInterval? _undoSuppression;
    private bool _disposed;

    // Merged-interval cache keyed by snapshot identity.
    private IReadOnlyList<DetectedEvent>? _cachedEvents;
    private FilterProfile? _cachedProfile;
    private MediaTimestamp _cachedDuration;
    private IReadOnlyList<TimeInterval> _cachedMerged = [];
    private IReadOnlyList<DetectedEvent> _cachedReview = [];

    public PlaybackCoordinator(IPlaybackEngine engine) => _engine = engine;
    public FrontierOverrideGate OverrideGate { get; } = new();
    public MediaTimestamp? LastSkipFrom { get; private set; }
    private MediaTimestamp? _lastSkipTo;
    public event EventHandler<PlaybackAction>? ActionTaken;

    public async Task<PlaybackAction> OnPositionAsync(
        MediaTimestamp position, IReadOnlyList<DetectedEvent> events,
        FilterProfile profile, MediaTimestamp duration, MediaTimestamp safeFrontier,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PlaybackAction action;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // A large forward jump past the frontier is a seek, not the authorized
            // crossing: an override granted at an earlier stall must not become a
            // seek-anywhere pass for the rest of the film.
            if (_lastPosition is { } last && position > last + TimeSpan.FromSeconds(10)
                && position >= safeFrontier && _seekInFlightTo is null)
                OverrideGate.Reset();
            _lastPosition = position;

            if (_seekInFlightTo is { } target)
            {
                if (position >= target - TimeSpan.FromMilliseconds(500))
                { _seekInFlightTo = null; _seekInFlightFrom = null; }
                else if (_seekInFlightFrom is { } from && position < from - TimeSpan.FromSeconds(1))
                { _seekInFlightTo = null; _seekInFlightFrom = null; } // user rewound; process normally
                else return new(PlaybackActionKind.Continue, null, "Seek in flight; ignoring stale position.");
            }

            if (_undoSuppression is { } suppressed
                && (position >= suppressed.End || position < suppressed.Start - TimeSpan.FromSeconds(2)))
                _undoSuppression = null;

            var merged = MergedFor(events, profile, duration);
            action = SkipPlanner.Decide(position, _cachedReview, merged, profile, safeFrontier, OverrideGate);
            if (action.Kind == PlaybackActionKind.SkipTo && _undoSuppression is { } undo
                && undo.Contains(position) && action.Target == undo.End)
                action = new(PlaybackActionKind.Continue, null, "Undo-skip suppression for this interval only.");

            switch (action.Kind)
            {
                case PlaybackActionKind.SkipTo when action.Target is { } to:
                    LastSkipFrom = position; _lastSkipTo = to;
                    _seekInFlightTo = to; _seekInFlightFrom = position;
                    try { await _engine.SeekAsync(to, ct).ConfigureAwait(false); }
                    catch
                    {
                        // A failed seek must not leave the coordinator ignoring all
                        // later positions as "stale" while playback continues unfiltered.
                        _seekInFlightTo = null; _seekInFlightFrom = null;
                        throw;
                    }
                    break;
                case PlaybackActionKind.HoldForReview:
                case PlaybackActionKind.PauseAtFrontier:
                    await _engine.PauseAsync(ct).ConfigureAwait(false);
                    break;
            }
        }
        finally { _gate.Release(); }

        if (action.Kind != PlaybackActionKind.Continue) ActionTaken?.Invoke(this, action);
        return action;
    }

    private IReadOnlyList<TimeInterval> MergedFor(
        IReadOnlyList<DetectedEvent> events, FilterProfile profile, MediaTimestamp duration)
    {
        if (ReferenceEquals(_cachedEvents, events) && _cachedProfile == profile
            && _cachedDuration == duration && _cachedEvents!.Count == events.Count)
            return _cachedMerged;
        _cachedEvents = events; _cachedProfile = profile; _cachedDuration = duration;
        _cachedMerged = SkipPlanner.MergeActionable(events, profile, duration);
        _cachedReview = SkipPlanner.ReviewCandidates(events, profile);
        return _cachedMerged;
    }

    /// <summary>Undo last skip (PRD section 7). The skipped interval is suppressed
    /// once, until the playhead leaves it, so undo is not instantly re-skipped;
    /// frontier and review holds still apply inside it.</summary>
    public async Task<bool> UndoLastSkipAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (LastSkipFrom is not { } from || _lastSkipTo is not { } to) return false;
            LastSkipFrom = null; _lastSkipTo = null;
            _undoSuppression = new(from, to);
            _seekInFlightTo = null; _seekInFlightFrom = null;
            _lastPosition = from;
            await _engine.SeekAsync(from, ct).ConfigureAwait(false);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _engine.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}
