using ClearFrame.Analysis;
using ClearFrame.Domain;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ClearFrame.AI;

public interface IInferenceSession : IDisposable
{
    string ProviderId { get; }
    /// <summary>Runs a single float NCHW input and returns the first output flattened.</summary>
    float[] Run(ReadOnlyMemory<float> input, int channels, int height, int width);
}

/// <summary>
/// ONNX Runtime provider. CPU is the guaranteed baseline (P-10); thread count is
/// bounded so inference cannot starve playback. GPU execution providers are
/// capability-detected in a later phase and must never silently change model
/// semantics. Session creation failure is a typed error the scan layer turns
/// into Failed coverage — never into "clean".
/// </summary>
public sealed class OnnxInferenceProvider : IInferenceSession
{
    private readonly InferenceSession _session;
    public string ProviderId => "onnxruntime-cpu";

    public OnnxInferenceProvider(string modelPath, int maxThreads = 0)
    {
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = maxThreads > 0
                ? maxThreads
                : Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            InterOpNumThreads = 1,
        };
        try
        {
            _session = new InferenceSession(modelPath, options);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException)
        {
            options.Dispose();
            throw new InvalidOperationException(
                "ONNX model could not be loaded; this modality is unavailable, not clear.", ex);
        }
        options.Dispose();
    }

    public float[] Run(ReadOnlyMemory<float> input, int channels, int height, int width)
    {
        if (_session.InputMetadata.Count != 1)
            throw new InvalidOperationException(
                $"Expected a single-input model, found {_session.InputMetadata.Count} inputs.");
        var inputName = _session.InputMetadata.Keys.First();
        var tensor = new DenseTensor<float>(input.ToArray(), [1, channels, height, width]);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        return results[0].AsEnumerable<float>().ToArray();
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>Video frame classifier over an inference session. Preprocessing is
/// explicit and testable: rgb24 -> NCHW float in [0,1]. Output length must match
/// the manifest category count exactly; a shape mismatch is a hard error.</summary>
public sealed class OnnxVideoClassifier(ModelManifest manifest, IInferenceSession session)
    : IVideoFrameClassifier, IDisposable
{
    public string ModelId => manifest.ModelId;
    public string ModelVersion => manifest.Version;

    public Task<IReadOnlyList<CategoryScore>> ClassifyAsync(VideoFrameSample frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (frame.Width != manifest.InputWidth || frame.Height != manifest.InputHeight)
            throw new InvalidOperationException(
                $"Frame {frame.Width}x{frame.Height} does not match model input " +
                $"{manifest.InputWidth}x{manifest.InputHeight}; fix the sampling plan, do not resize silently.");
        // Pooled input buffer: at 2 fps a fresh 3x384x384 float array per frame
        // is ~1.7 MB of GC churn per frame for no reason.
        var pixels = frame.Width * frame.Height;
        var rented = System.Buffers.ArrayPool<float>.Shared.Rent(pixels * 3);
        float[] output;
        try
        {
            Preprocess(frame, rented.AsSpan(0, pixels * 3));
            output = session.Run(rented.AsMemory(0, pixels * 3), 3, frame.Height, frame.Width);
        }
        finally { System.Buffers.ArrayPool<float>.Shared.Return(rented); }
        if (output.Length != manifest.Categories.Count)
            throw new InvalidOperationException(
                $"Model output has {output.Length} values for {manifest.Categories.Count} categories.");
        var scores = new List<CategoryScore>(output.Length);
        for (var i = 0; i < output.Length; i++)
        {
            var value = manifest.OutputIsLogits ? Sigmoid(output[i]) : output[i];
            scores.Add(new CategoryScore(manifest.Categories[i],
                EventFusion.ValidateScore(value)));
        }
        return Task.FromResult<IReadOnlyList<CategoryScore>>(scores);
    }

    internal static void Preprocess(VideoFrameSample frame, Span<float> input)
    {
        var pixels = frame.Width * frame.Height;
        if (frame.Rgb24.Length != pixels * 3 || input.Length < pixels * 3)
            throw new ArgumentException("Frame buffer size does not match dimensions.", nameof(frame));
        for (var i = 0; i < pixels; i++)
        {
            input[i] = frame.Rgb24[i * 3] / 255f;                 // R plane
            input[pixels + i] = frame.Rgb24[i * 3 + 1] / 255f;    // G plane
            input[2 * pixels + i] = frame.Rgb24[i * 3 + 2] / 255f; // B plane
        }
    }

    private static double Sigmoid(float x) => 1.0 / (1.0 + Math.Exp(-x));
    public void Dispose() => session.Dispose();
}
