using ClearFrame.Domain;
using Xunit;

namespace ClearFrame.UnitTests;

public class FrontierTests
{
    private static MediaTimestamp S(double s) => MediaTimestamp.FromSeconds(s);
    private static CoverageSegment Seg(double a, double b, EvidenceModality m,
        ScanQuality q = ScanQuality.Balanced, CoverageState state = CoverageState.Complete) =>
        new(new(S(a), S(b)), m, q, state);

    [Fact]
    public void Frontier_StopsAtFirstGap_InAnyRequiredModality()
    {
        var segments = new[]
        {
            Seg(0, 600, EvidenceModality.Video),
            Seg(0, 300, EvidenceModality.Audio), Seg(400, 600, EvidenceModality.Audio),
            Seg(0, 600, EvidenceModality.Subtitles),
        };
        var result = SafePlaybackFrontier.Compute(segments, FilterProfile.Family(), true, S(0), S(600));
        Assert.Equal(S(300), result.SafeFrontier);
        Assert.Contains("Audio", result.BlockingReason);
    }

    [Fact]
    public void Frontier_ProvisionalCoverage_NeverCountsAsSafe()
    {
        var segments = new[]
        {
            Seg(0, 600, EvidenceModality.Video, ScanQuality.Fast, CoverageState.Provisional),
            Seg(0, 600, EvidenceModality.Audio), Seg(0, 600, EvidenceModality.Subtitles),
        };
        var result = SafePlaybackFrontier.Compute(segments, FilterProfile.Family(), true, S(0), S(600));
        Assert.Equal(S(0), result.SafeFrontier);
        Assert.Equal(S(600), result.ProvisionalFrontier);
    }

    [Fact]
    public void Frontier_FailedModality_BlocksAndIsNamed_NotTreatedAsClear()
    {
        var segments = new[]
        {
            Seg(0, 600, EvidenceModality.Video), Seg(0, 600, EvidenceModality.Subtitles),
            Seg(0, 600, EvidenceModality.Audio, state: CoverageState.Failed),
        };
        var result = SafePlaybackFrontier.Compute(segments, FilterProfile.Family(), true, S(0), S(600));
        Assert.Equal(S(0), result.SafeFrontier);
        Assert.Contains("failed", result.BlockingReason);
    }

    [Fact]
    public void Frontier_FromMidFilmStartPoint_UsesContiguousCoverageFromThere()
    {
        var segments = new[]
        {
            Seg(1800, 2400, EvidenceModality.Video), Seg(1800, 2400, EvidenceModality.Audio),
            Seg(1800, 2400, EvidenceModality.Subtitles),
        };
        var result = SafePlaybackFrontier.Compute(segments, FilterProfile.Family(), true, S(1800), S(3600));
        Assert.Equal(S(2400), result.SafeFrontier);
    }

    [Fact]
    public void Override_OneOccurrence_NewStallNeedsNewOverride()
    {
        var gate = new FrontierOverrideGate();
        Assert.False(gate.MayPlayAt(S(300), S(300)));
        gate.GrantOverride(S(300));
        Assert.True(gate.MayPlayAt(S(350), S(300)));   // the authorized crossing
        Assert.True(gate.MayPlayAt(S(400), S(400)));   // frontier caught up to playhead: still crossing
        Assert.True(gate.MayPlayAt(S(450), S(600)));   // analysis ahead again: override consumed/cleared
        Assert.False(gate.MayPlayAt(S(900), S(900)));  // a later stall is not pre-authorized
    }
}

public class SkipPlannerTests
{
    private static MediaTimestamp S(double s) => MediaTimestamp.FromSeconds(s);
    private static DetectedEvent Ev(double a, double b, ReviewState state = ReviewState.Confirmed,
        ContentCategory cat = ContentCategory.Nudity) => new(
        Guid.NewGuid().ToString("N"), cat, new(S(a), S(b)), 0.95,
        new HashSet<EvidenceModality> { EvidenceModality.Video }, state, "model", "1");

    [Fact]
    public void AdjacentAndOverlappingEvents_MergeIntoOneSeek_NoLoop()
    {
        var events = new[] { Ev(10, 20), Ev(19, 30), Ev(30.2, 35) };
        var merged = SkipPlanner.MergeActionable(events, FilterProfile.Family(), S(600));
        Assert.Single(merged);
        var action = SkipPlanner.Decide(S(15), events, FilterProfile.Family(), S(600), S(600), new());
        Assert.Equal(PlaybackActionKind.SkipTo, action.Kind);
        Assert.Equal(S(35.5), action.Target); // end + 500 ms post-padding
    }

    [Fact]
    public void ReviewRequired_HoldsPlayback_DeferredDoesNotBecomeAllow()
    {
        foreach (var state in new[] { ReviewState.ReviewRequired, ReviewState.Deferred })
        {
            var action = SkipPlanner.Decide(S(12), [Ev(10, 20, state)],
                FilterProfile.Family(), S(600), S(600), new());
            Assert.Equal(PlaybackActionKind.HoldForReview, action.Kind);
        }
    }

    [Fact]
    public void DisabledCategory_AndUserAllowed_AreNotSkipped()
    {
        var profile = new FilterProfile("c", "Custom", new HashSet<ContentCategory> { ContentCategory.Kissing });
        var events = new[] { Ev(10, 20), Ev(10, 20, ReviewState.UserAllowed, ContentCategory.Kissing) };
        var action = SkipPlanner.Decide(S(15), events, profile, S(600), S(600), new());
        Assert.Equal(PlaybackActionKind.Continue, action.Kind);
    }

    [Fact]
    public void BeyondFrontier_Pauses()
    {
        var action = SkipPlanner.Decide(S(300), [], FilterProfile.Family(), S(600), S(300), new());
        Assert.Equal(PlaybackActionKind.PauseAtFrontier, action.Kind);
    }

    [Fact]
    public void EventAtEndOfFilm_ClampsToDuration()
    {
        var merged = SkipPlanner.MergeActionable([Ev(595, 600)], FilterProfile.Family(), S(600));
        Assert.Equal(S(600), merged[0].End);
    }
}

public class TimelineTests
{
    [Fact]
    public void ValidTimeline_Passes()
    {
        const string json = "{\"schemaVersion\":\"1.0\",\"asset\":{\"fingerprint\":\"sha256:abc\"},\"events\":[{\"category\":\"Kissing\",\"startUs\":1000000,\"endUs\":2000000,\"confidence\":0.9,\"reviewState\":\"Confirmed\",\"evidence\":[\"Video\"]}]}";
        Assert.Empty(TimelineValidator.Validate(json));
    }

    [Theory]
    [InlineData("{\"schemaVersion\":\"2.0\",\"asset\":{\"fingerprint\":\"x\"},\"events\":[]}")]
    [InlineData("{\"schemaVersion\":\"1.0\",\"asset\":{},\"events\":[]}")]
    [InlineData("{\"schemaVersion\":\"1.0\",\"asset\":{\"fingerprint\":\"x\"},\"events\":[{\"category\":\"Nope\",\"startUs\":5,\"endUs\":5,\"reviewState\":\"Confirmed\",\"evidence\":[]}]}")]
    [InlineData("{\"schemaVersion\":\"1.0\",\"asset\":{\"fingerprint\":\"x\"},\"events\":[],\"transcript\":\"secret\"}")]
    public void InvalidTimelines_AreRejected(string json) =>
        Assert.NotEmpty(TimelineValidator.Validate(json));
}
