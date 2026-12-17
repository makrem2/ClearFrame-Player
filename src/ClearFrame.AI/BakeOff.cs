using System.Diagnostics;
using System.Text.Json;
using ClearFrame.Domain;

namespace ClearFrame.AI;

/// <summary>
/// Candidate model bake-off (docs/AI_MODEL_RESEARCH.md): runs several ONNX
/// frame classifiers over the same labeled held-out set and reports, per
/// ClearFrame category, precision/recall/F1 across thresholds plus CPU
/// latency. Native labels are mapped to ClearFrame categories in config —
/// the mapping is an explicit, reviewable assumption, never hidden in code.
/// No candidate is "approved" by winning; license/dataset gates still apply.
/// </summary>
public sealed record CandidateSpec(
    string Name,
    string ModelPath,
    int InputSize,
    string[] NativeLabels,
    IReadOnlyDictionary<string, string[]> LabelMap, // native label -> ClearFrame categories
    bool OutputIsLogits,
    float[]? Mean = null,
    float[]? Std = null,
    // Severity models (mutually exclusive ordered classes): category score
    // is the SUM of mapped class probabilities, e.g. P(Nudity)=P(medium)+P(high).
    bool Cumulative = false);

public sealed record LabeledFrame(string RelativePath, IReadOnlySet<ContentCategory> Categories);

public sealed record ThresholdPoint(double Threshold, int Tp, int Fp, int Fn,
    double Precision, double Recall, double F1);

public sealed record CandidateResult(
    string Name, int Frames, double MeanMsPerFrame, double P95MsPerFrame,
    IReadOnlyDictionary<ContentCategory, IReadOnlyList<ThresholdPoint>> ByCategory,
    IReadOnlyDictionary<ContentCategory, ThresholdPoint> BestF1);

public static class BakeOff
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static readonly double[] DefaultThresholds =
        [0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9];

    /// <summary>Parses labels.csv: relative/path.png,Nudity;Sex (empty = clean).</summary>
    public static IReadOnlyList<LabeledFrame> ParseLabels(string csv)
    {
        var frames = new List<LabeledFrame>();
        foreach (var raw in csv.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split(',', 2);
            if (parts.Length < 1 || parts[0].Trim().Length == 0)
                throw new InvalidOperationException($"Bad labels line: '{line}'");
            var cats = new HashSet<ContentCategory>();
            if (parts.Length == 2)
                foreach (var name in parts[1].Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!Enum.TryParse<ContentCategory>(name.Trim(), ignoreCase: true, out var cat))
                        throw new InvalidOperationException($"Unknown category '{name}' in labels.");
                    cats.Add(cat);
                }
            frames.Add(new LabeledFrame(parts[0].Trim(), cats));
        }
        if (frames.Count == 0) throw new InvalidOperationException("Labels file has no frames.");
        return frames;
    }

    public static void Validate(CandidateSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Name)) throw new InvalidOperationException("Candidate name required.");
        if (spec.InputSize is < 32 or > 1024) throw new InvalidOperationException($"{spec.Name}: input size out of range.");
        if (spec.NativeLabels.Length == 0) throw new InvalidOperationException($"{spec.Name}: native labels required.");
        foreach (var (native, cats) in spec.LabelMap)
        {
            if (!spec.NativeLabels.Contains(native))
                throw new InvalidOperationException($"{spec.Name}: label map key '{native}' not in native labels.");
            foreach (var c in cats)
                if (!Enum.TryParse<ContentCategory>(c, ignoreCase: true, out _))
                    throw new InvalidOperationException($"{spec.Name}: unknown category '{c}'.");
        }
        if (spec.Mean is { Length: not 3 } || spec.Std is { Length: not 3 })
            throw new InvalidOperationException($"{spec.Name}: mean/std must have 3 channels.");
        if (spec.Std is not null && spec.Std.Any(s => s <= 0))
            throw new InvalidOperationException($"{spec.Name}: std must be positive.");
    }

    /// <summary>Maps native scores to per-category scores (max over mapped labels).</summary>
    public static IReadOnlyDictionary<ContentCategory, double> MapScores(
        CandidateSpec spec, IReadOnlyList<float> nativeScores)
    {
        if (nativeScores.Count != spec.NativeLabels.Length)
            throw new InvalidOperationException(
                $"{spec.Name}: model returned {nativeScores.Count} scores, config declares {spec.NativeLabels.Length} labels.");
        var result = new Dictionary<ContentCategory, double>();
        for (var i = 0; i < spec.NativeLabels.Length; i++)
        {
            var score = (double)nativeScores[i];
            if (!double.IsFinite(score))
                throw new InvalidOperationException($"{spec.Name}: non-finite score for '{spec.NativeLabels[i]}'.");
            if (!spec.LabelMap.TryGetValue(spec.NativeLabels[i], out var cats)) continue;
            foreach (var c in cats)
            {
                var cat = Enum.Parse<ContentCategory>(c, ignoreCase: true);
                result[cat] = spec.Cumulative
                    ? Math.Min(1.0, result.GetValueOrDefault(cat) + score)
                    : Math.Max(result.GetValueOrDefault(cat), score);
            }
        }
        return result;
    }

    /// <summary>
    /// Runs one candidate. <paramref name="loadRgb24"/> must return exactly
    /// InputSize*InputSize*3 bytes per frame (decoder/resizer is caller's job).
    /// </summary>
    public static CandidateResult Run(
        CandidateSpec spec,
        IReadOnlyList<LabeledFrame> frames,
        Func<LabeledFrame, byte[]> loadRgb24,
        Func<CandidateSpec, IInferenceSession> openSession,
        IReadOnlyList<double>? thresholds = null)
    {
        Validate(spec);
        thresholds ??= DefaultThresholds;
        using var session = openSession(spec);
        var size = spec.InputSize;
        var mean = spec.Mean ?? [0f, 0f, 0f];
        var std = spec.Std ?? [1f, 1f, 1f];
        var scored = new List<(LabeledFrame Frame, IReadOnlyDictionary<ContentCategory, double> Scores)>();
        var latencies = new List<double>();
        var input = new float[3 * size * size];
        foreach (var frame in frames)
        {
            var rgb = loadRgb24(frame);
            if (rgb.Length != size * size * 3)
                throw new InvalidOperationException(
                    $"{spec.Name}: frame '{frame.RelativePath}' decoded to {rgb.Length} bytes, expected {size * size * 3}.");
            for (var px = 0; px < size * size; px++)
                for (var ch = 0; ch < 3; ch++)
                    input[ch * size * size + px] = (rgb[px * 3 + ch] / 255f - mean[ch]) / std[ch];
            var sw = Stopwatch.StartNew();
            var raw = session.Run(input, 3, size, size);
            sw.Stop();
            latencies.Add(sw.Elapsed.TotalMilliseconds);
            var probs = spec.OutputIsLogits
                ? raw.Select(v => 1f / (1f + MathF.Exp(-v))).ToArray()
                : raw;
            foreach (var p in probs)
                if (p is < -0.001f or > 1.001f)
                    throw new InvalidOperationException(
                        $"{spec.Name}: score {p} outside [0,1] — outputIsLogits likely wrong in config.");
            scored.Add((frame, MapScores(spec, probs)));
        }
        var byCategory = new Dictionary<ContentCategory, IReadOnlyList<ThresholdPoint>>();
        var best = new Dictionary<ContentCategory, ThresholdPoint>();
        foreach (var cat in Enum.GetValues<ContentCategory>())
        {
            if (!scored.Any(s => s.Scores.ContainsKey(cat)) &&
                !frames.Any(f => f.Categories.Contains(cat))) continue;
            var points = thresholds.Select(t =>
            {
                int tp = 0, fp = 0, fn = 0;
                foreach (var (frame, scores) in scored)
                {
                    var predicted = scores.GetValueOrDefault(cat) >= t;
                    var actual = frame.Categories.Contains(cat);
                    if (predicted && actual) tp++;
                    else if (predicted) fp++;
                    else if (actual) fn++;
                }
                var precision = tp + fp == 0 ? 0.0 : (double)tp / (tp + fp);
                var recall = tp + fn == 0 ? 0.0 : (double)tp / (tp + fn);
                var f1 = precision + recall == 0 ? 0.0 : 2 * precision * recall / (precision + recall);
                return new ThresholdPoint(t, tp, fp, fn, precision, recall, f1);
            }).ToList();
            byCategory[cat] = points;
            best[cat] = points.OrderByDescending(p => p.F1).ThenBy(p => p.Threshold).First();
        }
        latencies.Sort();
        return new CandidateResult(spec.Name, frames.Count,
            latencies.Average(),
            latencies[Math.Min(latencies.Count - 1, (int)(latencies.Count * 0.95))],
            byCategory, best);
    }

    public static string ToJson(IReadOnlyList<CandidateResult> results) =>
        JsonSerializer.Serialize(results.Select(r => new
        {
            candidate = r.Name, frames = r.Frames,
            meanMsPerFrame = Math.Round(r.MeanMsPerFrame, 2),
            p95MsPerFrame = Math.Round(r.P95MsPerFrame, 2),
            bestF1 = r.BestF1.ToDictionary(kv => kv.Key.ToString(), kv => new
            {
                threshold = kv.Value.Threshold, tp = kv.Value.Tp, fp = kv.Value.Fp, fn = kv.Value.Fn,
                precision = Math.Round(kv.Value.Precision, 4),
                recall = Math.Round(kv.Value.Recall, 4),
                f1 = Math.Round(kv.Value.F1, 4),
            }),
            sweep = r.ByCategory.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value.Select(p => new
            {
                threshold = p.Threshold, tp = p.Tp, fp = p.Fp, fn = p.Fn,
                precision = Math.Round(p.Precision, 4), recall = Math.Round(p.Recall, 4),
                f1 = Math.Round(p.F1, 4),
            })),
        }), JsonOptions);

    public static string ToMarkdown(IReadOnlyList<CandidateResult> results)
    {
        var lines = new List<string>
        {
            "# Bake-off results", "",
            "Best-F1 threshold per category. Winning does not approve a model:",
            "license and dataset gates in docs/AI_MODEL_RESEARCH.md still apply.", "",
            "| Candidate | Frames | ms/frame mean | p95 | Category | Thr | P | R | F1 | FP | FN |",
            "|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|",
        };
        foreach (var r in results)
            foreach (var (cat, p) in r.BestF1.OrderBy(kv => kv.Key.ToString()))
                lines.Add($"| {r.Name} | {r.Frames} | {r.MeanMsPerFrame:F1} | {r.P95MsPerFrame:F1} " +
                          $"| {cat} | {p.Threshold:F1} | {p.Precision:F3} | {p.Recall:F3} | {p.F1:F3} | {p.Fp} | {p.Fn} |");
        return string.Join('\n', lines) + "\n";
    }
}
