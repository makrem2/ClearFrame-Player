using ClearFrame.Analysis;
using ClearFrame.Application;
using ClearFrame.Domain;
using ClearFrame.Infrastructure;

namespace ClearFrame.Sdk;

/// <summary>Supported public SDK surface: register media, run/resume scans with
/// caller-supplied modality analyzers, read coverage/events, compute the safe
/// frontier. No UI dependency. Licensing of this assembly is audit item C-07.</summary>
public sealed class ClearFrameClient : IAsyncDisposable
{
    private readonly SqliteScanStore _store;
    private readonly FfprobeMediaInspector _inspector = new();

    public ClearFrameClient(string databasePath) => _store = new SqliteScanStore(databasePath);
    public Task InitializeAsync(CancellationToken ct) => _store.InitializeAsync(ct);

    public async Task<MediaAssetRecord> RegisterMediaAsync(string path, CancellationToken ct)
    {
        var metadata = await _inspector.ProbeAsync(path, ct).ConfigureAwait(false);
        var fingerprint = await AssetFingerprint.ComputeSampledAsync(path, ct).ConfigureAwait(false);
        var asset = new MediaAssetRecord(
            Guid.NewGuid().ToString("N"), Path.GetFullPath(path), fingerprint,
            new FileInfo(path).Length, metadata.Duration);
        var canonicalId = await _store.UpsertAssetAsync(asset, ct).ConfigureAwait(false);
        return asset with { Id = canonicalId };
    }

    public async Task<ScanJobState> ScanAsync(
        MediaAssetRecord asset, FilterProfile profile,
        IReadOnlyList<IModalityAnalyzer> analyzers, string? resumeJobId, CancellationToken ct)
    {
        await _store.SaveProfileAsync(profile, ct).ConfigureAwait(false);
        var job = new ScanJobRecord(resumeJobId ?? Guid.NewGuid().ToString("N"),
            asset.Id, ScanJobState.Queued, profile.Quality, profile.Id);
        if (resumeJobId is null) await _store.CreateJobAsync(job, ct).ConfigureAwait(false);
        else
        {
            var existing = await _store.GetJobAsync(resumeJobId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Resume job not found.");
            if (existing.AssetId != asset.Id || existing.Quality != profile.Quality
                || existing.ProfileId != profile.Id)
                throw new InvalidOperationException(
                    "Resume job belongs to a different asset/profile/quality; start a new scan instead.");
        }
        return await new ScanOrchestrator(_store, analyzers).RunAsync(job, asset, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Events with scan-window-boundary splits merged back into scenes.</summary>
    public async Task<IReadOnlyList<DetectedEvent>> GetEventsAsync(string jobId, CancellationToken ct) =>
        EventFusion.MergeAcrossWindows(
            await _store.GetEventsAsync(jobId, ct).ConfigureAwait(false));

    public async Task<FrontierResult> GetFrontierAsync(
        string jobId, FilterProfile profile, bool hasTextSubtitleTrack,
        MediaTimestamp startPoint, MediaTimestamp duration, CancellationToken ct)
    {
        var coverage = await _store.GetCoverageAsync(jobId, ct).ConfigureAwait(false);
        return SafePlaybackFrontier.Compute(coverage, profile, hasTextSubtitleTrack, startPoint, duration);
    }

    public ValueTask DisposeAsync() => _store.DisposeAsync();
}
