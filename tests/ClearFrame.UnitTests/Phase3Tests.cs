using ClearFrame.AI;
using ClearFrame.Analysis;
using ClearFrame.Domain;
using Xunit;

namespace ClearFrame.UnitTests;

public class Phase3Tests
{
    private static MediaTimestamp S(double s) => MediaTimestamp.FromSeconds(s);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static ModelManifest Manifest(string license = "MIT", string sha = null!) => new(
        "test-model", "1.0", "model.onnx", sha ?? new string('a', 64), license,
        [ContentCategory.Nudity, ContentCategory.Kissing], 224, 224, OutputIsLogits: true,
        DatasetLicenseSpdx: "CC-BY-4.0", TrainingDataProvenance: "synthetic test fixture");

    [Theory]
    [InlineData("CC-BY-NC-4.0")]
    [InlineData("CC-BY-ND-4.0")]
    [InlineData("Proprietary")]
    [InlineData("")]
    public void Manifest_NonCommercialOrUnknownLicense_Rejected(string license) =>
        Assert.NotEmpty(Manifest(license).Validate());

    [Fact]
    public async Task Verifier_HashMismatch_RefusesToLoad()
    {
        var dir = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "clearframe-model-" + Guid.NewGuid().ToString("N")));
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(dir.FullName, "model.onnx"), [1, 2, 3], Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ModelPackageVerifier.VerifyAsync(Manifest(), dir.FullName, Ct));
        }
        finally { dir.Delete(recursive: true); }
    }

    private sealed class FakeSession(float[] output) : IInferenceSession
    {
        public string ProviderId => "fake";
        public float[]? LastInput;
        public float[] Run(ReadOnlyMemory<float> input, int channels, int height, int width)
        { LastInput = input.ToArray(); return output; }
        public void Dispose() { }
    }

    [Fact]
    public async Task OnnxClassifier_LogitsBecomeScores_PreprocessingIsNchw()
    {
        var session = new FakeSession([2.0f, -2.0f]);
        using var classifier = new OnnxVideoClassifier(Manifest(), session);
        var frame = new VideoFrameSample(S(0), 224, 224, new byte[224 * 224 * 3]);
        frame.Rgb24[0] = 255; // first pixel red
        var scores = await classifier.ClassifyAsync(frame, Ct);
        Assert.Equal(0.88, scores[0].Score, precision: 2);
        Assert.Equal(0.12, scores[1].Score, precision: 2);
        Assert.Equal(1.0f, session.LastInput![0]); // R plane first
    }

    [Fact]
    public async Task OnnxClassifier_OutputShapeMismatch_HardError()
    {
        using var classifier = new OnnxVideoClassifier(Manifest(), new FakeSession([0.5f]));
        var frame = new VideoFrameSample(S(0), 224, 224, new byte[224 * 224 * 3]);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => classifier.ClassifyAsync(frame, Ct));
    }

    [Fact]
    public void OnnxProvider_InvalidModelFile_TypedFailureNotCrash()
    {
        var path = Path.Combine(Path.GetTempPath(), "clearframe-bad-" + Guid.NewGuid().ToString("N") + ".onnx");
        File.WriteAllBytes(path, [0, 1, 2, 3]);
        try
        {
            Assert.Throws<InvalidOperationException>(() => new OnnxInferenceProvider(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Evaluation_KnownConfusion_MetricsAreExact()
    {
        DetectedEvent Ev(double a, double b, ContentCategory c = ContentCategory.Kissing) => new(
            Guid.NewGuid().ToString("N"), c, new(S(a), S(b)), 0.9,
            new HashSet<EvidenceModality> { EvidenceModality.Video },
            ReviewState.Confirmed, "m", "1");
        var predicted = new[] { Ev(10, 20), Ev(50, 55) };       // 1 TP, 1 FP
        var truth = new[] { Ev(11, 21), Ev(80, 90) };           // 1 matched, 1 FN
        var metrics = EvaluationHarness.Evaluate(predicted, truth);
        var kissing = Assert.Single(metrics);
        Assert.Equal((1, 1, 1), (kissing.TruePositives, kissing.FalsePositives, kissing.FalseNegatives));
        Assert.Equal(0.5, kissing.Precision);
        Assert.Equal(0.5, kissing.Recall);
        Assert.Equal(1.0, kissing.MeanBoundaryErrorSeconds);
    }

    [Fact]
    public async Task LexiconBaseline_SingleTerm_CappedBelowConfirm()
    {
        var classifier = new LexiconDialogueClassifier();
        var score = await classifier.ScoreSexualDialogueAsync("an erotic scene", "en", Ct);
        Assert.True(score < FusionThresholds.Defaults().ByCategory[ContentCategory.SexualDialogue].Confirm);
        Assert.Equal(0, await classifier.ScoreSexualDialogueAsync("a romantic dinner", "en", Ct));
    }
}
