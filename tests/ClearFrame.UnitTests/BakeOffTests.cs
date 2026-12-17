using ClearFrame.AI;
using ClearFrame.Domain;
using Xunit;

namespace ClearFrame.UnitTests;

public class BakeOffTests
{
    private sealed class ScriptedSession(Queue<float[]> outputs) : IInferenceSession
    {
        public string ProviderId => "fake";
        public float[] Run(ReadOnlyMemory<float> input, int channels, int height, int width) =>
            outputs.Dequeue();
        public void Dispose() { }
    }

    private static CandidateSpec Spec(bool logits = false) => new(
        "fake-candidate", "model.onnx", 32,
        ["porn", "sexy", "neutral"],
        new Dictionary<string, string[]>
        {
            ["porn"] = ["Sex", "Nudity"],
            ["sexy"] = ["Suggestive"],
        },
        logits);

    [Fact]
    public void ParseLabels_MultiLabelAndClean()
    {
        var frames = BakeOff.ParseLabels("# comment\na.png,Nudity;Sex\nb.png,\nc.png,Suggestive\n");
        Assert.Equal(3, frames.Count);
        Assert.Equal(2, frames[0].Categories.Count);
        Assert.Empty(frames[1].Categories);
        Assert.Throws<InvalidOperationException>(() => BakeOff.ParseLabels("a.png,Bogus"));
        Assert.Throws<InvalidOperationException>(() => BakeOff.ParseLabels(""));
    }

    [Fact]
    public void MapScores_MaxOverMappedLabels_AndShapeChecked()
    {
        var mapped = BakeOff.MapScores(Spec(), [0.9f, 0.4f, 0.1f]);
        Assert.Equal(0.9, mapped[ContentCategory.Sex], 3);
        Assert.Equal(0.9, mapped[ContentCategory.Nudity], 3);
        Assert.Equal(0.4, mapped[ContentCategory.Suggestive], 3);
        Assert.Throws<InvalidOperationException>(() => BakeOff.MapScores(Spec(), [0.5f]));
    }

    [Fact]
    public void Run_ThresholdSweep_KnownConfusion()
    {
        var frames = BakeOff.ParseLabels("a.png,Sex\nb.png,Sex\nc.png,\nd.png,Suggestive");
        // porn scores: a .9 (TP), b .3 (FN at .5), c .8 (FP), d .1
        var outputs = new Queue<float[]>(
            [[0.9f, 0.1f, 0f], [0.3f, 0.1f, 0f], [0.8f, 0.1f, 0f], [0.1f, 0.95f, 0f]]);
        var result = BakeOff.Run(Spec(), frames,
            _ => new byte[32 * 32 * 3],
            _ => new ScriptedSession(outputs));
        var at50 = result.ByCategory[ContentCategory.Sex].Single(p => p.Threshold == 0.5);
        Assert.Equal((1, 1, 1), (at50.Tp, at50.Fp, at50.Fn));
        Assert.Equal(0.5, at50.Precision, 3);
        Assert.Equal(0.5, at50.Recall, 3);
        // Suggestive: only d labeled and scored .95 -> perfect at .5
        var sug = result.ByCategory[ContentCategory.Suggestive].Single(p => p.Threshold == 0.5);
        Assert.Equal(1.0, sug.F1, 3);
        Assert.Equal(4, result.Frames);
        Assert.Contains("fake-candidate", BakeOff.ToMarkdown([result]));
        Assert.Contains("\"candidate\": \"fake-candidate\"", BakeOff.ToJson([result]));
    }

    [Fact]
    public void Run_RejectsBadConfigAndWrongDecodedSize()
    {
        var bad = Spec() with { LabelMap = new Dictionary<string, string[]> { ["nope"] = ["Sex"] } };
        Assert.Throws<InvalidOperationException>(() => BakeOff.Validate(bad));
        var frames = BakeOff.ParseLabels("a.png,Sex");
        Assert.Throws<InvalidOperationException>(() => BakeOff.Run(Spec(), frames,
            _ => new byte[10], _ => new ScriptedSession(new Queue<float[]>([[0.5f, 0.5f, 0f]]))));
    }

    [Fact]
    public void Run_LogitsConverted_ProbabilitiesRangeChecked()
    {
        var frames = BakeOff.ParseLabels("a.png,Sex");
        var result = BakeOff.Run(Spec(logits: true), frames,
            _ => new byte[32 * 32 * 3],
            _ => new ScriptedSession(new Queue<float[]>([[4.0f, -4.0f, 0f]])));
        Assert.Equal(1.0, result.BestF1[ContentCategory.Sex].F1, 3);
        // Probabilities mode with logit-looking values must fail loudly.
        Assert.Throws<InvalidOperationException>(() => BakeOff.Run(Spec(), frames,
            _ => new byte[32 * 32 * 3],
            _ => new ScriptedSession(new Queue<float[]>([[4.0f, -4.0f, 0f]]))));
    }
}
