using ClearFrame.Application;
using ClearFrame.Domain;

namespace ClearFrame.Analysis;

public sealed record SamplingPlan(double FramesPerSecond, int FrameWidth, int FrameHeight)
{
    public static SamplingPlan For(ScanQuality quality) => quality switch
    {
        ScanQuality.Fast => new(0.5, 224, 224),
        ScanQuality.Balanced => new(1.0, 320, 320),
        ScanQuality.HighAccuracy => new(2.0, 384, 384),
        _ => throw new ArgumentOutOfRangeException(nameof(quality)),
    };
    public int FrameBytes => checked(FrameWidth * FrameHeight * 3); // rgb24
}

/// <summary>One sampled frame. Pixels are owned by the consumer and must not be
/// retained beyond classification; frames are never persisted or exported.</summary>
public sealed record VideoFrameSample(MediaTimestamp Timestamp, int Width, int Height, byte[] Rgb24);
public sealed record AudioSegment(MediaTimestamp Start, MediaTimestamp End, byte[] Pcm16Mono16Khz);
public sealed record CategoryScore(ContentCategory Category, double Score);

public interface IVideoFrameClassifier
{
    string ModelId { get; } string ModelVersion { get; }
    Task<IReadOnlyList<CategoryScore>> ClassifyAsync(VideoFrameSample frame, CancellationToken ct);
}
public interface IAudioDialogueClassifier
{
    string ModelId { get; } string ModelVersion { get; }
    Task<double> ScoreSexualDialogueAsync(AudioSegment segment, CancellationToken ct);
}
public interface ISubtitleDialogueClassifier
{
    string ModelId { get; } string ModelVersion { get; }
    // Cue text is in-memory only; implementations must not log or persist it.
    Task<double> ScoreSexualDialogueAsync(string cueText, string? language, CancellationToken ct);
}

public interface IFrameExtractor
{
    IAsyncEnumerable<VideoFrameSample> ExtractAsync(
        string path, TimeInterval window, SamplingPlan plan, CancellationToken ct);
}
public interface IAudioExtractor
{
    IAsyncEnumerable<AudioSegment> ExtractAsync(string path, TimeInterval window, CancellationToken ct);
}
public interface ISubtitleTrackExtractor
{
    /// <summary>Null when the file has no text subtitle track.</summary>
    Task<IReadOnlyList<SubtitleCue>?> ExtractFirstTextTrackAsync(string path, CancellationToken ct);

    /// <summary>Preferred-language text track (ar/en/fr by default), falling
    /// back to the first text track. Null when none exists.</summary>
    Task<IReadOnlyList<SubtitleCue>?> ExtractTextTrackAsync(
        string path, IReadOnlyList<string> preferredLanguages, CancellationToken ct) =>
        ExtractFirstTextTrackAsync(path, ct);
}

/// <summary>Speech-to-text port. Transcript text is in-memory only: never
/// logged, persisted, or exported (privacy rule).</summary>
public interface ITranscriber
{
    string ModelId { get; } string ModelVersion { get; }
    Task<string> TranscribeAsync(AudioSegment segment, string? language, CancellationToken ct);
}

/// <summary>Audio dialogue scoring = transcribe, then score the text.
/// Empty transcript scores 0 (silence/music), it is not an error.</summary>
public sealed class TranscribingDialogueClassifier(
    ITranscriber transcriber, ISubtitleDialogueClassifier textClassifier, string? language = null)
    : IAudioDialogueClassifier
{
    public string ModelId => $"{transcriber.ModelId}+{textClassifier.ModelId}";
    public string ModelVersion => $"{transcriber.ModelVersion}+{textClassifier.ModelVersion}";
    public async Task<double> ScoreSexualDialogueAsync(AudioSegment segment, CancellationToken ct)
    {
        var text = await transcriber.TranscribeAsync(segment, language, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text)) return 0.0;
        return EventFusion.ValidateScore(
            await textClassifier.ScoreSexualDialogueAsync(text, language, ct).ConfigureAwait(false));
    }
}

/// <summary>Per-category thresholds. No single generic threshold: categories and
/// modalities have different precision/recall trade-offs (SAD section 6). Values
/// here are placeholders until the evaluation harness measures real models;
/// they are configuration, not accuracy claims.</summary>
public sealed record FusionThresholds(
    IReadOnlyDictionary<ContentCategory, (double Review, double Confirm)> ByCategory)
{
    public static FusionThresholds Defaults() => new(new Dictionary<ContentCategory, (double, double)>
    {
        [ContentCategory.Nudity] = (0.45, 0.80),
        [ContentCategory.Sex] = (0.45, 0.80),
        [ContentCategory.Kissing] = (0.50, 0.85),
        [ContentCategory.Suggestive] = (0.55, 0.85),
        [ContentCategory.SexualDialogue] = (0.50, 0.85),
    });
}

public sealed record ScoredInterval(
    ContentCategory Category, TimeInterval Interval, double Score, EvidenceModality Modality);

public static class EventFusion
{
    /// <summary>Merges scored intervals of one category separated by at most
    /// <paramref name="maxGap"/> into events. Peak score decides review state;
    /// evidence modalities are unioned. Invalid scores are rejected loudly:
    /// a NaN from a broken model must not silently become "clean".</summary>
    public static IReadOnlyList<DetectedEvent> Fuse(
        IEnumerable<ScoredInterval> scored, FusionThresholds thresholds,
        string modelId, string modelVersion, TimeSpan? maxGap = null)
    {
        var gap = maxGap ?? TimeSpan.FromSeconds(2);
        var events = new List<DetectedEvent>();
        foreach (var group in scored.GroupBy(s => s.Category))
        {
            if (!thresholds.ByCategory.TryGetValue(group.Key, out var threshold))
                throw new InvalidOperationException(
                    $"No fusion threshold configured for {group.Key}; refusing to report clean.");
            if (double.IsNaN(threshold.Review) || double.IsNaN(threshold.Confirm)
                || threshold.Review < 0 || threshold.Confirm < threshold.Review || threshold.Confirm > 1)
                throw new InvalidOperationException(
                    $"Invalid fusion threshold for {group.Key}: review={threshold.Review} confirm={threshold.Confirm}.");
            var candidates = group.Where(s => ValidateScore(s.Score) >= threshold.Review)
                .OrderBy(s => s.Interval.Start).ToList();
            ScoredInterval? current = null;
            var evidence = new HashSet<EvidenceModality>();
            var peak = 0d;
            void Flush()
            {
                if (current is null) return;
                events.Add(new DetectedEvent(
                    $"{group.Key}-{current.Interval.Start.Microseconds}",
                    group.Key, current.Interval, peak, new HashSet<EvidenceModality>(evidence),
                    peak >= threshold.Confirm ? ReviewState.Confirmed : ReviewState.ReviewRequired,
                    modelId, modelVersion));
            }
            foreach (var candidate in candidates)
            {
                if (current is not null
                    && candidate.Interval.Start <= current.Interval.End + gap)
                {
                    current = current with
                    {
                        Interval = new(current.Interval.Start,
                            candidate.Interval.End > current.Interval.End
                                ? candidate.Interval.End : current.Interval.End),
                    };
                    peak = Math.Max(peak, candidate.Score);
                    evidence.Add(candidate.Modality);
                }
                else
                {
                    Flush();
                    current = candidate;
                    peak = candidate.Score;
                    evidence = [candidate.Modality];
                }
            }
            Flush();
        }
        return events.OrderBy(e => e.Interval.Start).ToList();
    }

    /// <summary>Merges events of the same category/model separated by at most
    /// <paramref name="maxGap"/> — fixes scenes split at scan-window boundaries.
    /// Review state: confirmed only if every merged part was confirmed; a
    /// reviewed/allowed part keeps the merged event out of Confirmed.</summary>
    public static IReadOnlyList<DetectedEvent> MergeAcrossWindows(
        IReadOnlyList<DetectedEvent> events, TimeSpan? maxGap = null)
    {
        var gap = maxGap ?? TimeSpan.FromSeconds(2);
        var merged = new List<DetectedEvent>();
        foreach (var group in events.GroupBy(e => (e.Category, e.ModelId)))
        {
            DetectedEvent? current = null;
            foreach (var e in group.OrderBy(e => e.Interval.Start))
            {
                if (current is not null && e.Interval.Start <= current.Interval.End + gap)
                {
                    current = current with
                    {
                        Interval = new(current.Interval.Start,
                            e.Interval.End > current.Interval.End ? e.Interval.End : current.Interval.End),
                        Confidence = Math.Max(current.Confidence, e.Confidence),
                        Evidence = new HashSet<EvidenceModality>(current.Evidence.Union(e.Evidence)),
                        ReviewState = current.ReviewState == ReviewState.Confirmed && e.ReviewState == ReviewState.Confirmed
                            ? ReviewState.Confirmed : ReviewState.ReviewRequired,
                    };
                }
                else
                {
                    if (current is not null) merged.Add(current);
                    current = e;
                }
            }
            if (current is not null) merged.Add(current);
        }
        return merged.OrderBy(e => e.Interval.Start).ToList();
    }

    public static double ValidateScore(double score)
    {
        if (!double.IsFinite(score) || score is < 0 or > 1)
            throw new InvalidOperationException($"Classifier returned invalid score {score}; refusing to treat it as clean.");
        return score;
    }
}

public sealed class VideoAnalyzer(
    IFrameExtractor extractor, IVideoFrameClassifier classifier, FusionThresholds thresholds)
    : IModalityAnalyzer
{
    public EvidenceModality Modality => EvidenceModality.Video;
    public async Task<WindowResult> AnalyzeWindowAsync(
        MediaAssetRecord asset, TimeInterval window, ScanQuality quality, CancellationToken ct)
    {
        var plan = SamplingPlan.For(quality);
        var scored = new List<ScoredInterval>();
        var frameDuration = TimeSpan.FromSeconds(1.0 / plan.FramesPerSecond);
        var frameCount = 0;
        await foreach (var frame in extractor.ExtractAsync(asset.Path, window, plan, ct)
                           .WithCancellation(ct).ConfigureAwait(false))
        {
            frameCount++;
            foreach (var score in await classifier.ClassifyAsync(frame, ct).ConfigureAwait(false))
                scored.Add(new ScoredInterval(score.Category,
                    new(frame.Timestamp, frame.Timestamp + frameDuration),
                    EventFusion.ValidateScore(score.Score), EvidenceModality.Video));
        }
        // Zero frames from a window that should contain video is an extraction
        // failure, not a clean result.
        if (frameCount == 0)
            throw new InvalidOperationException("Frame extraction produced no frames for this window.");
        var events = EventFusion.Fuse(scored, thresholds, classifier.ModelId, classifier.ModelVersion);
        return new WindowResult(events,
            new CoverageSegment(window, Modality, quality, CoverageState.Complete));
    }
}

public sealed class AudioAnalyzer(
    IAudioExtractor extractor, IAudioDialogueClassifier classifier, FusionThresholds thresholds)
    : IModalityAnalyzer
{
    public EvidenceModality Modality => EvidenceModality.Audio;
    public async Task<WindowResult> AnalyzeWindowAsync(
        MediaAssetRecord asset, TimeInterval window, ScanQuality quality, CancellationToken ct)
    {
        var scored = new List<ScoredInterval>();
        var segmentCount = 0;
        await foreach (var segment in extractor.ExtractAsync(asset.Path, window, ct)
                           .WithCancellation(ct).ConfigureAwait(false))
        {
            segmentCount++;
            var score = EventFusion.ValidateScore(
                await classifier.ScoreSexualDialogueAsync(segment, ct).ConfigureAwait(false));
            scored.Add(new ScoredInterval(ContentCategory.SexualDialogue,
                new(segment.Start, segment.End), score, EvidenceModality.Audio));
        }
        if (segmentCount == 0)
            throw new InvalidOperationException("Audio extraction produced no segments for this window.");
        var events = EventFusion.Fuse(scored, thresholds, classifier.ModelId, classifier.ModelVersion);
        return new WindowResult(events,
            new CoverageSegment(window, Modality, quality, CoverageState.Complete));
    }
}

public sealed class SubtitleAnalyzer(
    ISubtitleTrackExtractor extractor, ISubtitleDialogueClassifier classifier,
    FusionThresholds thresholds, string? language = null) : IModalityAnalyzer, IDisposable
{
    public EvidenceModality Modality => EvidenceModality.Subtitles;
    private readonly SemaphoreSlim _cacheGate = new(1, 1);
    private (string Fingerprint, IReadOnlyList<SubtitleCue>? Cues)? _cache;

    public async Task<WindowResult> AnalyzeWindowAsync(
        MediaAssetRecord asset, TimeInterval window, ScanQuality quality, CancellationToken ct)
    {
        IReadOnlyList<SubtitleCue>? cues;
        await _cacheGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cache is { } cached && cached.Fingerprint == asset.Fingerprint) cues = cached.Cues;
            else
            {
                cues = await extractor.ExtractTextTrackAsync(asset.Path, ["ar", "en", "fr"], ct).ConfigureAwait(false);
                _cache = (asset.Fingerprint, cues);
            }
        }
        finally { _cacheGate.Release(); }
        if (cues is null)
            return new WindowResult([],
                new CoverageSegment(window, Modality, quality, CoverageState.Unavailable));
        var scored = new List<ScoredInterval>();
        foreach (var cue in cues.Where(c => c.Interval.OverlapsOrTouches(window)))
        {
            var score = EventFusion.ValidateScore(
                await classifier.ScoreSexualDialogueAsync(cue.Text, language, ct).ConfigureAwait(false));
            scored.Add(new ScoredInterval(ContentCategory.SexualDialogue, cue.Interval, score,
                EvidenceModality.Subtitles));
        }
        var events = EventFusion.Fuse(scored, thresholds, classifier.ModelId, classifier.ModelVersion);
        return new WindowResult(events,
            new CoverageSegment(window, Modality, quality, CoverageState.Complete));
    }
    public void Dispose() => _cacheGate.Dispose();
}
