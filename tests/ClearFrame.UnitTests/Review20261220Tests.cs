using ClearFrame.AI;
using ClearFrame.Analysis;
using ClearFrame.Domain;
using Xunit;

namespace ClearFrame.UnitTests;

/// <summary>Regression tests for the 2026-12-20 senior review.</summary>
public class Review20261220Tests
{
    private static MediaTimestamp S(double s) => MediaTimestamp.FromSeconds(s);
    private static DetectedEvent Ev(string id, double a, double b) => new(
        id, ContentCategory.Sex, new(S(a), S(b)), 0.99,
        new HashSet<EvidenceModality> { EvidenceModality.Video },
        ReviewState.Confirmed, "m", "1");

    [Fact]
    public void Evaluation_TwoPredictionsOneLabel_SecondIsFalsePositive()
    {
        var m = EvaluationHarness.Evaluate(
            [Ev("p1", 10, 20), Ev("p2", 12, 18)], [Ev("g1", 10, 20)]).Single();
        Assert.Equal(1, m.TruePositives);
        Assert.Equal(1, m.FalsePositives);
        Assert.Equal(0, m.FalseNegatives);
    }

    [Fact]
    public void FrontierOverride_DoesNotBecomeSeekAnywherePass()
    {
        var gate = new FrontierOverrideGate();
        gate.GrantOverride(S(60));
        Assert.True(gate.MayPlayAt(S(90), S(60)));    // inside bounded crossing
        Assert.False(gate.MayPlayAt(S(300), S(120))); // far ahead: new override required
    }

    [Fact]
    public void Fusion_MissingThreshold_ThrowsInsteadOfFalseClean()
    {
        var thresholds = new FusionThresholds(
            new Dictionary<ContentCategory, (double, double)>());
        Assert.Throws<InvalidOperationException>(() => EventFusion.Fuse(
            [new ScoredInterval(ContentCategory.Nudity, new(S(0), S(1)), 0.99, EvidenceModality.Video)],
            thresholds, "m", "1"));
    }

    [Fact]
    public void Fusion_NaNThreshold_ThrowsInsteadOfFalseClean()
    {
        var thresholds = new FusionThresholds(new Dictionary<ContentCategory, (double, double)>
            { [ContentCategory.Nudity] = (double.NaN, 0.8) });
        Assert.Throws<InvalidOperationException>(() => EventFusion.Fuse(
            [new ScoredInterval(ContentCategory.Nudity, new(S(0), S(1)), 0.99, EvidenceModality.Video)],
            thresholds, "m", "1"));
    }
}
