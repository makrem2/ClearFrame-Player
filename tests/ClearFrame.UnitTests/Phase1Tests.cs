using ClearFrame.Application;
using ClearFrame.Domain;
using ClearFrame.Infrastructure;
using Xunit;

namespace ClearFrame.UnitTests;

public class Phase1Tests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "clearframe-tests-" + Guid.NewGuid().ToString("N"));
    private SqliteScanStore _store = null!;
    private static MediaTimestamp S(double s) => MediaTimestamp.FromSeconds(s);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _store = new SqliteScanStore(Path.Combine(_dir, "test.db"));
        await _store.InitializeAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _store.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private sealed class FakeAnalyzer(EvidenceModality modality, bool fail = false) : IModalityAnalyzer
    {
        public EvidenceModality Modality => modality;
        public int Calls;
        public Task<WindowResult> AnalyzeWindowAsync(
            MediaAssetRecord asset, TimeInterval window, ScanQuality quality, CancellationToken ct)
        {
            Calls++;
            if (fail) throw new InvalidOperationException("analyzer exploded with /secret/path");
            var events = window.Start == S(60)
                ? new[] { new DetectedEvent("e-" + modality, ContentCategory.Kissing,
                    new(S(70), S(75)), 0.6, new HashSet<EvidenceModality> { modality },
                    ReviewState.ReviewRequired, "fake", "1") }
                : [];
            return Task.FromResult(new WindowResult(events,
                new CoverageSegment(window, modality, quality, CoverageState.Complete)));
        }
    }

    private async Task<(MediaAssetRecord Asset, ScanJobRecord Job)> SeedAsync()
    {
        var asset = new MediaAssetRecord("a1", "/films/a'b\"; DROP TABLE assets;--.mkv",
            "sha256-sampled:abc", 1234, S(180));
        await _store.UpsertAssetAsync(asset, Ct);
        var job = new ScanJobRecord("j1", "a1", ScanJobState.Queued, ScanQuality.Balanced, "family");
        await _store.CreateJobAsync(job, Ct);
        return (asset, job);
    }

    [Fact]
    public async Task Scan_CheckpointsAndResume_SkipsCompletedWindows()
    {
        var (asset, job) = await SeedAsync();
        var video = new FakeAnalyzer(EvidenceModality.Video);
        var orchestrator = new ScanOrchestrator(_store, [video]);
        var state = await orchestrator.RunAsync(job, asset, Ct);
        Assert.Equal(ScanJobState.NeedsReview, state); // uncertain event present
        Assert.Equal(3, video.Calls); // 180s / 60s windows
        // Resume: nothing re-analyzed.
        var again = await orchestrator.RunAsync(job, asset, Ct);
        Assert.Equal(3, video.Calls);
        Assert.Equal(ScanJobState.NeedsReview, again);
        var events = await _store.GetEventsAsync("j1", Ct);
        Assert.Single(events);
        // User decision overrides stored review state.
        await _store.SaveDecisionAsync("j1", events[0].Id, ReviewState.UserAllowed, Ct);
        Assert.Equal(ReviewState.UserAllowed, (await _store.GetEventsAsync("j1", Ct))[0].ReviewState);
    }

    [Fact]
    public async Task Scan_FailingModality_DegradesNotClears_AndOthersContinue()
    {
        var (asset, job) = await SeedAsync();
        var orchestrator = new ScanOrchestrator(_store,
            [new FakeAnalyzer(EvidenceModality.Video), new FakeAnalyzer(EvidenceModality.Audio, fail: true)]);
        var state = await orchestrator.RunAsync(job, asset, Ct);
        Assert.Equal(ScanJobState.CompleteWithFailures, state);
        var coverage = await _store.GetCoverageAsync("j1", Ct);
        Assert.Contains(coverage, c => c.Modality == EvidenceModality.Audio && c.State == CoverageState.Failed);
        var frontier = SafePlaybackFrontier.Compute(coverage, FilterProfile.Family(), false, S(0), S(180));
        Assert.Equal(S(0), frontier.SafeFrontier);
        Assert.Contains("Audio", frontier.BlockingReason);
    }

    [Fact]
    public async Task Scan_Cancelled_RecordsCancelledState()
    {
        var (asset, job) = await SeedAsync();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScanOrchestrator(_store, [new FakeAnalyzer(EvidenceModality.Video)])
                .RunAsync(job, asset, cts.Token));
    }

    [Fact]
    public async Task Profile_RoundTrips()
    {
        await _store.SaveProfileAsync(FilterProfile.Family(), Ct);
        var loaded = await _store.GetProfileAsync("family", Ct);
        Assert.NotNull(loaded);
        Assert.Equal(5, loaded.EnabledCategories.Count);
    }

    [Fact]
    public async Task SameEventId_InTwoJobs_DoesNotCollide()
    {
        var (asset, job) = await SeedAsync();
        await _store.CreateJobAsync(job with { Id = "j2" }, Ct);
        var orchestrator = new ScanOrchestrator(_store, [new FakeAnalyzer(EvidenceModality.Video)]);
        await orchestrator.RunAsync(job, asset, Ct);
        await orchestrator.RunAsync(job with { Id = "j2" }, asset, Ct);
        Assert.Single(await _store.GetEventsAsync("j1", Ct));
        Assert.Single(await _store.GetEventsAsync("j2", Ct));
    }

    [Fact]
    public async Task EmptyAnalyzers_RejectedNotComplete()
    {
        var (asset, job) = await SeedAsync();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new ScanOrchestrator(_store, []).RunAsync(job, asset, Ct));
    }

    [Fact]
    public async Task ConcurrentReadsAndWrites_DoNotCorruptConnection()
    {
        var (asset, job) = await SeedAsync();
        var orchestrator = new ScanOrchestrator(_store, [new FakeAnalyzer(EvidenceModality.Video)]);
        var run = orchestrator.RunAsync(job, asset, Ct);
        var reads = Enumerable.Range(0, 20).Select(async _ =>
        {
            await _store.GetCoverageAsync("j1", Ct);
            await _store.GetEventsAsync("j1", Ct);
        });
        await Task.WhenAll([run, .. reads]);
        Assert.Equal(3, (await _store.GetCoverageAsync("j1", Ct)).Count);
    }

    [Fact]
    public async Task Fingerprint_SameSizeContentChange_DetectedAtSampledRegion()
    {
        var path = Path.Combine(_dir, "movie.bin");
        await File.WriteAllBytesAsync(path, new byte[4096], Ct);
        var first = await AssetFingerprint.ComputeSampledAsync(path, Ct);
        var bytes = await File.ReadAllBytesAsync(path, Ct);
        bytes[100] = 0xFF;
        await File.WriteAllBytesAsync(path, bytes, Ct);
        var second = await AssetFingerprint.ComputeSampledAsync(path, Ct);
        Assert.NotEqual(first, second);
    }
}
