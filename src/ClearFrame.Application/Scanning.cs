using ClearFrame.Domain;

namespace ClearFrame.Application;

public enum ScanJobState { Queued, Scanning, PartiallyCovered, Complete, CompleteWithFailures, Failed, Cancelled, NeedsReview }
public sealed record MediaAssetRecord(string Id, string Path, string Fingerprint, long SizeBytes, MediaTimestamp Duration);
public sealed record ScanJobRecord(string Id, string AssetId, ScanJobState State, ScanQuality Quality, string ProfileId);
public sealed record WindowResult(IReadOnlyList<DetectedEvent> Events, CoverageSegment Coverage);
public sealed record ScanProgress(string JobId, int CompletedWindows, int TotalWindows, MediaTimestamp CoveredUntil);

/// <summary>One modality's analysis of one time window. Implementations are the
/// video/audio/subtitle pipelines; the orchestrator owns scheduling, checkpointing
/// and failure isolation so a modality crash cannot corrupt other results.</summary>
public interface IModalityAnalyzer
{
    EvidenceModality Modality { get; }
    Task<WindowResult> AnalyzeWindowAsync(
        MediaAssetRecord asset, TimeInterval window, ScanQuality quality, CancellationToken ct);
}

public interface IScanStore
{
    Task InitializeAsync(CancellationToken ct);
    /// <returns>The canonical asset id (an existing row for the fingerprint wins).</returns>
    Task<string> UpsertAssetAsync(MediaAssetRecord asset, CancellationToken ct);
    Task<MediaAssetRecord?> GetAssetByFingerprintAsync(string fingerprint, CancellationToken ct);
    Task CreateJobAsync(ScanJobRecord job, CancellationToken ct);
    Task<ScanJobRecord?> GetJobAsync(string jobId, CancellationToken ct);
    Task UpdateJobStateAsync(string jobId, ScanJobState state, CancellationToken ct);
    Task SaveWindowResultAsync(string jobId, WindowResult result, CancellationToken ct);
    Task<IReadOnlyList<CoverageSegment>> GetCoverageAsync(string jobId, CancellationToken ct);
    Task<IReadOnlyList<DetectedEvent>> GetEventsAsync(string jobId, CancellationToken ct);
    Task SaveProfileAsync(FilterProfile profile, CancellationToken ct);
    Task<FilterProfile?> GetProfileAsync(string profileId, CancellationToken ct);
    Task SaveDecisionAsync(string jobId, string eventId, ReviewState decision, CancellationToken ct);
}

/// <summary>
/// Resumable scan scheduling. Windows are analyzed pre-analysis-first (the first
/// five minutes, P-22) then in order; every completed window is checkpointed in
/// the store before the next starts, so cancellation or a crash loses at most
/// the in-flight window. Resume recomputes the plan and skips windows whose
/// coverage is already Complete at the job quality. A failing modality marks
/// its coverage Failed (frontier blocks there) and scanning continues with the
/// other modalities instead of failing the whole job.
/// </summary>
public sealed class ScanOrchestrator(IScanStore store, IReadOnlyList<IModalityAnalyzer> analyzers)
{
    public static readonly TimeSpan WindowSize = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan PreAnalysisWindow = TimeSpan.FromMinutes(5);
    public event EventHandler<ScanProgress>? ProgressChanged;

    public static IReadOnlyList<TimeInterval> PlanWindows(MediaTimestamp duration)
    {
        var windows = new List<TimeInterval>();
        for (var start = MediaTimestamp.Zero; start < duration; start += WindowSize)
        {
            var end = start + WindowSize;
            windows.Add(new(start, end > duration ? duration : end));
        }
        // Pre-analysis windows first (already in order), which is simply chronological:
        // playback starts at the beginning or at a resume point handled by the caller
        // passing a start offset in a later phase.
        return windows;
    }

    public async Task<ScanJobState> RunAsync(
        ScanJobRecord job, MediaAssetRecord asset, CancellationToken ct)
    {
        // An empty analyzer set would otherwise report Complete with zero coverage:
        // the most dangerous possible false-clean result.
        if (analyzers.Count == 0) throw new ArgumentException("At least one modality analyzer is required.");
        if (analyzers.GroupBy(a => a.Modality).Any(g => g.Count() > 1))
            throw new ArgumentException("Duplicate modality analyzers are not allowed.");
        if (asset.Duration <= MediaTimestamp.Zero)
            throw new ArgumentException("Asset duration must be positive to scan.");
        await store.UpdateJobStateAsync(job.Id, ScanJobState.Scanning, ct).ConfigureAwait(false);
        var windows = PlanWindows(asset.Duration);
        var existing = await store.GetCoverageAsync(job.Id, ct).ConfigureAwait(false);
        var done = existing
            .Where(c => c.State == CoverageState.Complete && c.Quality >= job.Quality)
            .Select(c => (c.Modality, c.Interval.Start.Microseconds, c.Interval.End.Microseconds))
            .ToHashSet();
        var failures = 0;
        var completed = 0;
        var total = windows.Count * analyzers.Count;
        try
        {
            foreach (var window in windows)
            {
                foreach (var analyzer in analyzers)
                {
                    ct.ThrowIfCancellationRequested();
                    if (done.Contains((analyzer.Modality, window.Start.Microseconds, window.End.Microseconds)))
                    { completed++; continue; }
                    WindowResult result;
                    try
                    {
                        result = await analyzer.AnalyzeWindowAsync(asset, window, job.Quality, ct)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // Degraded, not clear: record Failed coverage so the frontier
                        // blocks and names this modality. Details stay out of the DB
                        // (exception messages can contain paths/content).
                        failures++;
                        result = new WindowResult([],
                            new CoverageSegment(window, analyzer.Modality, job.Quality, CoverageState.Failed));
                    }
                    await store.SaveWindowResultAsync(job.Id, result, ct).ConfigureAwait(false);
                    completed++;
                    ProgressChanged?.Invoke(this, new ScanProgress(
                        job.Id, completed, total, window.End));
                }
            }
        }
        catch (OperationCanceledException)
        {
            await store.UpdateJobStateAsync(job.Id, ScanJobState.Cancelled, CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        var events = await store.GetEventsAsync(job.Id, ct).ConfigureAwait(false);
        var state = failures > 0 ? ScanJobState.CompleteWithFailures
            : events.Any(e => e.ReviewState == ReviewState.ReviewRequired) ? ScanJobState.NeedsReview
            : ScanJobState.Complete;
        await store.UpdateJobStateAsync(job.Id, state, ct).ConfigureAwait(false);
        return state;
    }
}
