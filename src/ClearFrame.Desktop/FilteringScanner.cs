using ClearFrame.AI;
using ClearFrame.Analysis;
using ClearFrame.Domain;
using ClearFrame.Infrastructure;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ClearFrame.Desktop;

/// <summary>
/// Local pre-scan for the desktop player: samples frames with FFmpeg,
/// classifies them with the locally installed NotSoSafety nano ONNX model
/// (owner-downloaded via scripts/get-model.ps1; weights are never bundled),
/// and returns merged skip intervals. Labels: sexual/explicit maps to
/// Sex+Nudity, sexual/suggestive to Suggestive. Kissing is scored by the
/// SigLIP2 zero-shot detector (scripts/get-kissing-model.ps1) when its model
/// file is present, and falls back to a suggestive-score proxy when it is
/// not. Sexual dialogue is scored from sidecar/embedded subtitles with the
/// lexicon baseline (see DialogueState).
/// </summary>
internal sealed class FilteringScanner : IDisposable
{
    private readonly OnnxInferenceProvider _session;
    private readonly InferenceSession? _kissSession;
    private readonly float[][] _kissPositive = [];
    private readonly float[][] _kissNegative = [];

    public FilteringScanner(string modelPath)
    {
        _session = new OnnxInferenceProvider(modelPath);
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(modelPath))!;
            var vision = Path.Combine(dir, "siglip2-vision-q4.onnx");
            var prompts = new[]
            {
                Path.Combine(dir, "..", "kissing-prompts.json"),
                Path.Combine(AppContext.BaseDirectory, "models", "kissing-prompts.json"),
                Path.Combine(Directory.GetCurrentDirectory(), "models", "kissing-prompts.json"),
            }.FirstOrDefault(File.Exists);
            if (File.Exists(vision) && prompts is not null)
            {
                _kissSession = new InferenceSession(vision);
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(prompts));
                _kissPositive = ReadEmbeddings(doc.RootElement.GetProperty("positive"));
                _kissNegative = ReadEmbeddings(doc.RootElement.GetProperty("negative"));
            }
        }
        catch { _kissSession?.Dispose(); _kissSession = null; } // never leak native session
    }

    /// <summary>True when the SigLIP2 kissing model loaded; false means the
    /// suggestive-score proxy is used for Kissing. Surfaced in the UI status
    /// so a missing model can never silently look like a detector test.</summary>
    public bool KissingDetectorActive =>
        _kissSession is not null && _kissPositive.Length > 0 && _kissNegative.Length > 0;

    /// <summary>Human-readable dialogue-scan state, set during ScanAsync and
    /// shown in the status line. A missing subtitle track must be visible,
    /// never a silent "dialogue covered" impression.</summary>
    public string DialogueState { get; private set; } = "";

    public static string? FindModel()
    {
        foreach (var candidate in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "models", "notsosafety-nano.onnx"),
            Path.Combine(Directory.GetCurrentDirectory(), "models", "local", "notsosafety-nano.onnx"),
            Path.Combine(AppContext.BaseDirectory, "notsosafety-nano.onnx"),
        })
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    public async Task<IReadOnlyList<TimeInterval>> ScanAsync(
        string path, IReadOnlySet<ContentCategory> enabled,
        IProgress<double> progress, CancellationToken ct,
        Action<IReadOnlyList<TimeInterval>>? onIntervals = null)
    {
        var cachePath = CachePath(path, enabled);
        if (cachePath is not null && File.Exists(cachePath))
        {
            try
            {
                var cached = System.Text.Json.JsonSerializer.Deserialize<double[][]>(
                    await File.ReadAllTextAsync(cachePath, ct).ConfigureAwait(false));
                if (cached is not null && cached.All(i => i.Length >= 2))
                {
                    if (enabled.Contains(ContentCategory.SexualDialogue))
                        DialogueState = " Dialogue: cached scan (delete scan cache to rescan).";
                    var intervals = cached.Select(i => new TimeInterval(
                        MediaTimestamp.FromSeconds(i[0]),
                        MediaTimestamp.FromSeconds(i[1]))).ToList();
                    onIntervals?.Invoke(intervals); // live before progress releases playback
                    progress.Report(1);
                    return intervals;
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                try { File.Delete(cachePath); } catch { /* rescan anyway */ }
            }
        }
        var metadata = await new FfprobeMediaInspector().ProbeAsync(path, ct).ConfigureAwait(false);
        var duration = metadata.Duration.TotalSeconds;
        var extractor = new FfmpegFrameExtractor();
        var plan = new SamplingPlan(1.0, 256, 256);
        var flagged = new List<double>();
        // Sexual dialogue from subtitles: an external sidecar file beside the
        // movie first (that is what the player auto-loads for viewing), else
        // the embedded ar/en/fr track. Scored cues become skip points merged
        // with visual detections. Lexicon baseline only - not AI; Whisper ASR
        // is the next dialogue step. The outcome is always surfaced in
        // DialogueState so a missing track can never look like coverage.
        if (enabled.Contains(ContentCategory.SexualDialogue))
        {
            try
            {
                IReadOnlyList<SubtitleCue>? cues = null;
                var source = "";
                var sidecar = SidecarSubtitles.FindBeside(path);
                if (sidecar is not null)
                {
                    var format = Path.GetExtension(sidecar).TrimStart('.');
                    cues = SubtitleParser.Parse(
                        SubtitleTextDecoder.Decode(
                            await File.ReadAllBytesAsync(sidecar, ct).ConfigureAwait(false)),
                        format).Cues;
                    source = $"external {Path.GetFileName(sidecar)}";
                }
                if (cues is null || cues.Count == 0)
                {
                    cues = await new FfmpegSubtitleTrackExtractor()
                        .ExtractTextTrackAsync(path, ["ar", "en", "fr"], ct)
                        .ConfigureAwait(false);
                    source = "embedded track";
                }
                if (cues is null || cues.Count == 0)
                {
                    DialogueState = " Dialogue: OFF - no subtitle file or track found.";
                }
                else
                {
                    var classifier = new LexiconDialogueClassifier();
                    var flaggedCues = 0;
                    foreach (var cue in cues)
                    {
                        var score = await classifier.ScoreSexualDialogueAsync(
                            cue.Text, null, ct).ConfigureAwait(false);
                        if (score >= 0.6)
                        {
                            flaggedCues++;
                            // Flag start and end: a long cue must stay covered
                            // past the +6s padding applied to a single point.
                            flagged.Add(cue.Interval.Start.TotalSeconds);
                            flagged.Add(cue.Interval.End.TotalSeconds);
                        }
                    }
                    DialogueState =
                        $" Dialogue: ON ({source}, {flaggedCues} explicit line(s)).";
                }
            }
            catch
            {
                DialogueState = " Dialogue: OFF - subtitle read failed.";
            }
        }
        var previousHit = false;
        var previousKissHit = false;
        var kissWithSiglip = enabled.Contains(ContentCategory.Kissing)
            && KissingDetectorActive;
        for (double start = 0; start < duration; start += 60)
        {
            var window = new TimeInterval(
                MediaTimestamp.FromSeconds(start),
                MediaTimestamp.FromSeconds(Math.Min(start + 60, duration)));
            await foreach (var frame in extractor.ExtractAsync(path, window, plan, ct)
                               .ConfigureAwait(false))
            {
                var scores = Classify(frame);
                var explicitScore = scores[0];
                var suggestiveScore = scores[2];
                // Owner movie tests 2026-12-16: nude skipping perfect at
                // explicit >= 0.30 with -4s/+6s padding; do not retune here.
                // Kissing: SigLIP2 margin when its model is present (the
                // suggestive proxy then no longer applies to Kissing, which
                // is what cut clean scenes); proxy at 0.15 only as fallback.
                var suggestiveThreshold =
                    enabled.Contains(ContentCategory.Kissing) && !KissingDetectorActive
                        ? 0.15 : 0.45;
                var hit =
                    ((enabled.Contains(ContentCategory.Sex) || enabled.Contains(ContentCategory.Nudity))
                        && explicitScore >= 0.30)
                    || ((enabled.Contains(ContentCategory.Suggestive)
                         || (enabled.Contains(ContentCategory.Kissing) && !KissingDetectorActive))
                        && suggestiveScore >= suggestiveThreshold);
                if (float.IsNaN(explicitScore) || float.IsNaN(suggestiveScore))
                    throw new InvalidOperationException("Model returned NaN scores; filtering cannot be trusted.");
                var strong =
                    ((enabled.Contains(ContentCategory.Sex) || enabled.Contains(ContentCategory.Nudity)) && explicitScore >= 0.60)
                    || ((enabled.Contains(ContentCategory.Suggestive)
                         || (enabled.Contains(ContentCategory.Kissing) && !KissingDetectorActive)) && suggestiveScore >= 0.70);
                if (hit && (strong || previousHit))
                    flagged.Add(frame.Timestamp.TotalSeconds);
                previousHit = hit;
                if (kissWithSiglip)
                {
                    // Margin >= 0.03 with temporal confirmation; a strong
                    // margin flags on a single frame. Separate confirmation
                    // track so explicit/suggestive hits cannot confirm a kiss.
                    var margin = KissMargin(frame);
                    var kissHit = margin >= 0.03;
                    if (kissHit && (margin >= 0.08 || previousKissHit))
                        flagged.Add(frame.Timestamp.TotalSeconds);
                    previousKissHit = kissHit;
                }
                // Publish intervals before progress: progress is what lets
                // playback advance to the frontier, so the skip intervals
                // for everything scanned so far must already be live.
                // Publishing only at each 60s window end left a gap where
                // scanned scenes were known but not yet skippable.
                onIntervals?.Invoke(Merge(flagged, duration));
                progress.Report(Math.Min(1,
                    frame.Timestamp.TotalSeconds / Math.Max(1, duration)));
            }
            onIntervals?.Invoke(Merge(flagged, duration));
            progress.Report(Math.Min(1, (start + 60) / duration));
        }
        var result = Merge(flagged, duration);
        if (cachePath is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var tmp = cachePath + ".tmp";
            await File.WriteAllTextAsync(tmp,
                System.Text.Json.JsonSerializer.Serialize(
                    result.Select(i => new[] { i.Start.TotalSeconds, i.End.TotalSeconds })),
                ct).ConfigureAwait(false);
            File.Move(tmp, cachePath, overwrite: true); // atomic: crash cannot corrupt cache
        }
        return result;
    }

    private string? CachePath(string path, IReadOnlySet<ContentCategory> enabled)
    {
        try
        {
            var info = new FileInfo(path);
            // v7: dialogue scan reads sidecar subtitles with the broader
            // lexicon (v6 was embedded-only, 9 terms). Detector mode is part
            // of the key so downloading the kissing model later cannot reuse
            // a proxy scan.
            var kissMode = !enabled.Contains(ContentCategory.Kissing) ? "off"
                : KissingDetectorActive ? "siglip2" : "proxy";
            var key = $"v7|{kissMode}|{Path.GetFullPath(path)}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|" +
                      string.Join(",", enabled.OrderBy(c => c));
            var hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(key)));
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClearFrame", "scans", hash + ".json");
        }
        catch { return null; }
    }

    private float[] Classify(VideoFrameSample frame)
    {
        var pixels = frame.Width * frame.Height;
        var input = new float[pixels * 3];
        for (var i = 0; i < pixels; i++)
            for (var c = 0; c < 3; c++)
                input[c * pixels + i] = (frame.Rgb24[i * 3 + c] / 255f - 0.5f) / 0.5f;
        var output = _session.Run(input, 3, frame.Height, frame.Width);
        if (output.Length != 4)
            throw new InvalidOperationException(
                $"Unexpected model output length {output.Length}; expected 4 labels.");
        return output;
    }

    internal static IReadOnlyList<TimeInterval> Merge(List<double> flagged, double duration)
    {
        var intervals = new List<TimeInterval>();
        foreach (var t in flagged.OrderBy(x => x))
        {
            var start = Math.Max(0, t - 4);
            var end = Math.Min(duration, t + 6);
            if (intervals.Count > 0 &&
                start <= intervals[^1].End.TotalSeconds + 15)
            {
                var last = intervals[^1];
                intervals[^1] = new TimeInterval(last.Start,
                    MediaTimestamp.FromSeconds(Math.Max(last.End.TotalSeconds, end)));
            }
            else
            {
                intervals.Add(new TimeInterval(
                    MediaTimestamp.FromSeconds(start), MediaTimestamp.FromSeconds(end)));
            }
        }
        return intervals;
    }

    public void Dispose()
    {
        _session.Dispose();
        _kissSession?.Dispose();
    }

    private static float[][] ReadEmbeddings(System.Text.Json.JsonElement element) =>
        element.EnumerateArray()
            .Select(row => row.EnumerateArray().Select(v => v.GetSingle()).ToArray())
            .ToArray();

    // Margin of best kissing prompt over best non-kissing prompt (cosine).
    private double KissMargin(VideoFrameSample frame)
    {
        if (frame.Width != 256 || frame.Height != 256) return -1;
        var input = new DenseTensor<float>(new[] { 1, 3, 256, 256 });
        for (var i = 0; i < 256 * 256; i++)
            for (var c = 0; c < 3; c++)
                input[0, c, i / 256, i % 256] = frame.Rgb24[i * 3 + c] / 127.5f - 1f;
        using var results = _kissSession!.Run(
            [NamedOnnxValue.CreateFromTensor("pixel_values", input)]);
        var pooled = results[1].AsTensor<float>();
        var norm = Math.Sqrt(Enumerable.Range(0, 768).Sum(i => (double)pooled[0, i] * pooled[0, i]));
        double Cos(float[] prompt) =>
            Enumerable.Range(0, 768).Sum(i => pooled[0, i] / norm * prompt[i]);
        var positive = _kissPositive.Max(Cos);
        var negative = _kissNegative.Max(Cos);
        return positive >= 0.08 ? positive - negative : -1;
    }
}
