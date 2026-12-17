using ClearFrame.Analysis;
using ClearFrame.Domain;
using ClearFrame.Infrastructure;
using Xunit;

namespace ClearFrame.UnitTests;

public class Phase2Tests
{
    private static MediaTimestamp S(double s) => MediaTimestamp.FromSeconds(s);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Fixture => Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "synthetic-12s.mp4");

    [Fact]
    public void Fusion_MergesNearby_KeepsFarApart_PeakDecidesReviewState()
    {
        var scored = new[]
        {
            new ScoredInterval(ContentCategory.Kissing, new(S(10), S(11)), 0.6, EvidenceModality.Video),
            new ScoredInterval(ContentCategory.Kissing, new(S(12), S(13)), 0.9, EvidenceModality.Video),
            new ScoredInterval(ContentCategory.Kissing, new(S(30), S(31)), 0.6, EvidenceModality.Video),
            new ScoredInterval(ContentCategory.Kissing, new(S(40), S(41)), 0.1, EvidenceModality.Video),
        };
        var events = EventFusion.Fuse(scored, FusionThresholds.Defaults(), "m", "1");
        Assert.Equal(2, events.Count);
        Assert.Equal(ReviewState.Confirmed, events[0].ReviewState);
        Assert.Equal(S(13), events[0].Interval.End);
        Assert.Equal(ReviewState.ReviewRequired, events[1].ReviewState);
    }

    [Fact]
    public void Fusion_InvalidScore_RejectedLoudly()
    {
        var scored = new[]
        {
            new ScoredInterval(ContentCategory.Nudity, new(S(0), S(1)), double.NaN, EvidenceModality.Video),
        };
        Assert.Throws<InvalidOperationException>(
            () => EventFusion.Fuse(scored, FusionThresholds.Defaults(), "m", "1"));
    }

    [Fact]
    public async Task FrameExtractor_SyntheticClip_YieldsSizedTimestampedFrames()
    {
        var extractor = new FfmpegFrameExtractor();
        var plan = SamplingPlan.For(ScanQuality.Balanced); // 1 fps, 320x320
        var frames = new List<VideoFrameSample>();
        await foreach (var frame in extractor.ExtractAsync(Fixture, new(S(0), S(6)), plan, Ct))
            frames.Add(frame);
        Assert.InRange(frames.Count, 5, 7);
        Assert.All(frames, f => Assert.Equal(plan.FrameBytes, f.Rgb24.Length));
        Assert.True(frames.Zip(frames.Skip(1)).All(p => p.Second.Timestamp >= p.First.Timestamp));
    }

    [Fact]
    public async Task AudioExtractor_SyntheticClip_YieldsPcmSegments()
    {
        var extractor = new FfmpegAudioExtractor();
        var totalBytes = 0;
        await foreach (var segment in extractor.ExtractAsync(Fixture, new(S(0), S(6)), Ct))
            totalBytes += segment.Pcm16Mono16Khz.Length;
        // 6s * 16000 Hz * 2 bytes = 192000, allow container padding tolerance.
        Assert.InRange(totalBytes, 180_000, 200_000);
    }

    [Fact]
    public async Task FrameExtractor_CorruptFile_ThrowsNotEmpty()
    {
        var corrupt = Path.Combine(Path.GetTempPath(), "clearframe-corrupt-" + Guid.NewGuid().ToString("N") + ".mp4");
        await File.WriteAllTextAsync(corrupt, "this is not a video", Ct);
        try
        {
            var extractor = new FfmpegFrameExtractor();
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await foreach (var _ in extractor.ExtractAsync(corrupt, new(S(0), S(6)),
                                   SamplingPlan.For(ScanQuality.Fast), Ct)) { }
            });
        }
        finally { File.Delete(corrupt); }
    }

    [Fact]
    public async Task SubtitleExtractor_NoTrack_ReturnsNullNotEmpty()
    {
        var extractor = new FfmpegSubtitleTrackExtractor();
        Assert.Null(await extractor.ExtractFirstTextTrackAsync(Fixture, Ct));
    }
}
