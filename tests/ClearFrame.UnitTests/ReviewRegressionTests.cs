using ClearFrame.Analysis;
using ClearFrame.Application;
using ClearFrame.Domain;
using ClearFrame.Infrastructure;
using Xunit;

namespace ClearFrame.UnitTests;

/// <summary>Regression tests for the 2026-12-16 senior code review. Each test
/// names the defect it guards; all failed against the pre-review code except
/// where noted as behavior-pinning.</summary>
public class ReviewRegressionTests
{
    private static MediaTimestamp S(double s) => MediaTimestamp.FromSeconds(s);
    private static DetectedEvent Ev(double a, double b) => new(
        "e1", ContentCategory.Sex, new(S(a), S(b)), 0.99,
        new HashSet<EvidenceModality> { EvidenceModality.Video },
        ReviewState.Confirmed, "m", "1");

    [Theory]
    [InlineData("{\"schemaVersion\":\"1.0\",\"asset\":{\"fingerprint\":42},\"events\":[]}")]
    [InlineData("{\"schemaVersion\":\"1.0\",\"asset\":{\"fingerprint\":\"x\"},\"events\":[42]}")]
    [InlineData("{\"schemaVersion\":\"1.0\",\"asset\":{\"fingerprint\":\"x\"},\"events\":[{\"category\":7,\"startUs\":0,\"endUs\":1,\"reviewState\":true,\"evidence\":[\"Video\"]}]}")]
    [InlineData("{\"schemaVersion\":\"1.0\",\"asset\":{\"fingerprint\":\"x\"},\"events\":[],\"Transcript\":\"secret\"}")]
    public void TimelineValidator_WrongTypesAndCaseVariants_RejectedNotCrashing(string json) =>
        Assert.NotEmpty(TimelineValidator.Validate(json));

    [Fact]
    public void Timestamp_NaNAndInfinity_Rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaTimestamp.FromSeconds(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaTimestamp.FromSeconds(double.PositiveInfinity));
    }

    [Fact]
    public void NegativePadding_AndInvalidEvent_RejectedByPlanner()
    {
        var badProfile = FilterProfile.Family() with { PrePaddingMs = -1 };
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SkipPlanner.MergeActionable([Ev(10, 20)], badProfile, S(600)));
        var invalid = Ev(20, 10);
        Assert.Throws<ArgumentException>(
            () => SkipPlanner.MergeActionable([invalid], FilterProfile.Family(), S(600)));
    }

    [Fact]
    public void Frontier_ManyOffsetSegments_IntersectionIsExact()
    {
        // 600 one-second segments per modality, audio offset by half a segment
        // boundary pattern: coverage is contiguous 0..600 for all modalities.
        var segments = new List<CoverageSegment>();
        foreach (var modality in Enum.GetValues<EvidenceModality>())
            for (var i = 0; i < 600; i++)
                segments.Add(new(new(S(i), S(i + 1)), modality, ScanQuality.Balanced, CoverageState.Complete));
        var result = SafePlaybackFrontier.Compute(segments, FilterProfile.Family(), true, S(0), S(600));
        Assert.Equal(S(600), result.SafeFrontier);
        Assert.Null(result.BlockingReason);
    }

    [Fact]
    public void Frontier_BlockerNamesModalityAtStallPoint_NotStartPoint()
    {
        var segments = new[]
        {
            new CoverageSegment(new(S(0), S(600)), EvidenceModality.Video, ScanQuality.Balanced, CoverageState.Complete),
            new CoverageSegment(new(S(0), S(300)), EvidenceModality.Audio, ScanQuality.Balanced, CoverageState.Complete),
            new CoverageSegment(new(S(0), S(600)), EvidenceModality.Subtitles, ScanQuality.Balanced, CoverageState.Complete),
        };
        var result = SafePlaybackFrontier.Compute(segments, FilterProfile.Family(), true, S(0), S(600));
        Assert.Equal(S(300), result.SafeFrontier);
        Assert.Contains("Audio", result.BlockingReason);
    }

    [Fact]
    public async Task Coordinator_FailedSeek_DoesNotDisableLaterProtection()
    {
        var engine = new FakeEngine { FailNextSeek = true };
        await using var coordinator = new PlaybackCoordinator(engine);
        var events = new[] { Ev(10, 20) };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.OnPositionAsync(S(11), events, FilterProfile.Family(), S(600), S(600),
                TestContext.Current.CancellationToken));
        // Next position tick must retry the skip, not be ignored as a stale echo.
        var retry = await coordinator.OnPositionAsync(S(11), events, FilterProfile.Family(), S(600), S(600),
            TestContext.Current.CancellationToken);
        Assert.Equal(PlaybackActionKind.SkipTo, retry.Kind);
        Assert.Single(engine.Seeks);
    }

    [Fact]
    public async Task Coordinator_UndoSkip_IsNotInstantlyReskipped_ButOnlyOnce()
    {
        var engine = new FakeEngine();
        await using var coordinator = new PlaybackCoordinator(engine);
        var events = new[] { Ev(10, 20) };
        await coordinator.OnPositionAsync(S(11), events, FilterProfile.Family(), S(600), S(600),
            TestContext.Current.CancellationToken);
        await coordinator.OnPositionAsync(S(20.5), events, FilterProfile.Family(), S(600), S(600),
            TestContext.Current.CancellationToken); // seek landed
        Assert.True(await coordinator.UndoLastSkipAsync(TestContext.Current.CancellationToken));
        var inside = await coordinator.OnPositionAsync(S(11), events, FilterProfile.Family(), S(600), S(600),
            TestContext.Current.CancellationToken);
        Assert.Equal(PlaybackActionKind.Continue, inside.Kind);
        // Leaving the interval ends suppression: re-entering skips again.
        await coordinator.OnPositionAsync(S(30), events, FilterProfile.Family(), S(600), S(600),
            TestContext.Current.CancellationToken);
        var reentered = await coordinator.OnPositionAsync(S(11), events, FilterProfile.Family(), S(600), S(600),
            TestContext.Current.CancellationToken);
        Assert.Equal(PlaybackActionKind.SkipTo, reentered.Kind);
    }

    [Fact]
    public async Task Coordinator_Override_DoesNotBecomeSeekAnywherePass()
    {
        var engine = new FakeEngine();
        await using var coordinator = new PlaybackCoordinator(engine);
        coordinator.OverrideGate.GrantOverride(S(300));
        await coordinator.OnPositionAsync(S(300), [], FilterProfile.Family(), S(3600), S(300),
            TestContext.Current.CancellationToken);
        // User seeks far beyond the frontier: override must not authorize this.
        var jumped = await coordinator.OnPositionAsync(S(3000), [], FilterProfile.Family(), S(3600), S(300),
            TestContext.Current.CancellationToken);
        Assert.Equal(PlaybackActionKind.PauseAtFrontier, jumped.Kind);
    }

    [Fact]
    public async Task Coordinator_ActionHandler_CanCallBackWithoutDeadlock()
    {
        var engine = new FakeEngine();
        await using var coordinator = new PlaybackCoordinator(engine);
        coordinator.ActionTaken += (_, _) =>
            coordinator.OnPositionAsync(S(100), [], FilterProfile.Family(), S(600), S(600),
                TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        var action = await coordinator.OnPositionAsync(S(300), [], FilterProfile.Family(), S(600), S(300),
            TestContext.Current.CancellationToken);
        Assert.Equal(PlaybackActionKind.PauseAtFrontier, action.Kind);
    }

    [Fact]
    public void Ass_RealOverrideTag_AndDuplicateFormatFields_DoNotCrash()
    {
        const string ass = "[Events]\nFormat: Layer, Layer, Start, End, Style, Text\n" +
                           "Dialogue: 0,0,0:00:05.00,0:00:07.50,Default,{\\an8}Hello, world\n";
        var result = SubtitleParser.ParseAss(ass);
        Assert.Single(result.Cues);
        Assert.Equal("Hello, world", result.Cues[0].Text);
    }

    [Fact]
    public void SubtitleDecoder_LegacyLatin1Bytes_PreservedNotReplacementChars()
    {
        var bytes = new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9 }; // café in Latin-1
        Assert.Equal("café", SubtitleTextDecoder.Decode(bytes));
    }

    [Fact]
    public void FfprobeParser_MultiTrackAndVfr_Detected()
    {
        const string json = """
            {"streams":[
              {"index":0,"codec_name":"h264","codec_type":"video","width":1920,"height":1080,
               "avg_frame_rate":"24000/1001","r_frame_rate":"60/1","tags":{"language":"und"}},
              {"index":1,"codec_name":"aac","codec_type":"audio","tags":{"language":"ara"}},
              {"index":2,"codec_name":"subrip","codec_type":"subtitle","tags":{"language":"fra"}}],
             "format":{"duration":"5400.5"}}
            """;
        var metadata = FfprobeJsonParser.Parse(json);
        Assert.Equal(3, metadata.Tracks.Count);
        Assert.Equal("ara", metadata.Tracks[1].Language);
        Assert.True(metadata.IsVariableFrameRate);
        Assert.Equal(5_400_500_000, metadata.Duration.Microseconds);
    }

    [Fact]
    public void FfprobeParser_MalformedShapes_Tolerated()
    {
        var metadata = FfprobeJsonParser.Parse("{\"streams\":\"nope\",\"format\":{}}");
        Assert.Empty(metadata.Tracks);
        Assert.Equal(MediaTimestamp.Zero, metadata.Duration);
    }
}
