using System.Diagnostics;
using ClearFrame.Analysis;
using ClearFrame.Domain;
using ClearFrame.AI;
using ClearFrame.Infrastructure;
using System.Text.Json;

// Phase 0 CLI: probe / validate-timeline / subtitles / bench.
// No media is uploaded or modified. Expected failures (missing file, corrupt
// media, unsupported subtitle format) print one actionable line and exit 1;
// they must never surface as an unhandled stack trace.
try
{
    return args switch
    {
        ["probe", var path] => await Probe(path),
        ["validate-timeline", var path] => ValidateTimeline(path),
        ["subtitles", var path] => Subtitles(path),
        ["bench"] => Bench(),
        ["bakeoff", var config, var dataset] => BakeOffCommand(config, dataset),
        _ => Usage(),
    };
}
catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException
                               or NotSupportedException or InvalidOperationException
                               or UnauthorizedAccessException or IOException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

static int Usage()
{
    Console.WriteLine("clearframe probe <file> | validate-timeline <file.json> | subtitles <file.srt|.vtt|.ass> | bench | bakeoff <candidates.json> <datasetDir>");
    return 2;
}

static async Task<int> Probe(string path)
{
    var metadata = await new FfprobeMediaInspector().ProbeAsync(path, CancellationToken.None);
    Console.WriteLine($"duration: {metadata.Duration.TotalSeconds:F3}s ({metadata.Duration.Microseconds} us)");
    foreach (var track in metadata.Tracks)
        Console.WriteLine($"  {track.Kind}: {track.Codec ?? "?"} lang={track.Language ?? "-"}");
    if (metadata.Width is { } width)
        Console.WriteLine($"  video size: {width}x{metadata.Height}, avg fps: {metadata.AverageFrameRate:F3}"
                          + (metadata.IsVariableFrameRate ? " (possible VFR: do not assume constant frame rate)" : ""));
    return 0;
}

static int ValidateTimeline(string path)
{
    var errors = TimelineValidator.Validate(File.ReadAllText(path));
    if (errors.Count == 0) { Console.WriteLine("Timeline is valid (schema major 1)."); return 0; }
    foreach (var error in errors) Console.Error.WriteLine(error);
    return 1;
}

static int Subtitles(string path)
{
    var format = Path.GetExtension(path).TrimStart('.');
    var text = SubtitleTextDecoder.Decode(File.ReadAllBytes(path));
    var result = SubtitleParser.Parse(text, format);
    // Count and timing only: cue text is never printed or persisted by default.
    Console.WriteLine($"cues: {result.Cues.Count}, skipped blocks: {result.SkippedBlocks}");
    if (result.Cues.Count > 0)
        Console.WriteLine($"span: {result.Cues[0].Interval.Start} .. {result.Cues[^1].Interval.End}");
    return 0;
}

static int Bench()
{
    // Domain micro-benchmarks on THIS machine only. These say nothing about playback
    // or AI inference performance; see docs/PLAYBACK_ENGINE_EVALUATION.md.
    var profile = FilterProfile.Family();
    var duration = MediaTimestamp.FromSeconds(7200);
    var events = Enumerable.Range(0, 2000).Select(i => new DetectedEvent(
        $"e{i}", ContentCategory.Nudity,
        new(MediaTimestamp.FromSeconds(i * 3), MediaTimestamp.FromSeconds(i * 3 + 1)),
        0.9, new HashSet<EvidenceModality> { EvidenceModality.Video },
        ReviewState.Confirmed, "bench", "0")).ToList();
    var segments = Enum.GetValues<EvidenceModality>().Select(m => new CoverageSegment(
        new(MediaTimestamp.Zero, duration), m, ScanQuality.Balanced, CoverageState.Complete)).ToList();
    var srt = string.Join("\n\n", Enumerable.Range(0, 10000).Select(i =>
        $"{i + 1}\n{TimeSpan.FromSeconds(i * 2):hh\\:mm\\:ss\\,fff} --> {TimeSpan.FromSeconds(i * 2 + 1):hh\\:mm\\:ss\\,fff}\nline {i}"));

    BenchOne("merge 2000 events", () => SkipPlanner.MergeActionable(events, profile, duration).Count);
    BenchOne("frontier compute", () => SafePlaybackFrontier.Compute(segments, profile, true, MediaTimestamp.Zero, duration).SafeFrontier.Microseconds);
    BenchOne("parse 10000 SRT cues", () => SubtitleParser.ParseSrt(srt).Cues.Count);
    return 0;

    static void BenchOne<T>(string name, Func<T> run)
    {
        run(); // warm-up
        var sw = Stopwatch.StartNew(); var result = run(); sw.Stop();
        Console.WriteLine($"{name}: {sw.Elapsed.TotalMilliseconds:F2} ms (result {result})");
    }
}

static int BakeOffCommand(string configPath, string datasetDir)
{
    // Dataset dir: labels.csv (path,Category;Category) + frame images.
    // Frames are decoded/resized locally with FFmpeg; nothing is uploaded.
    // Verify each candidate's native label ORDER against its model card
    // before trusting results — config order is an assumption.
    var specs = JsonSerializer.Deserialize<List<CandidateSpec>>(
        File.ReadAllText(configPath),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
        ?? throw new InvalidOperationException("Empty candidates config.");
    var frames = BakeOff.ParseLabels(File.ReadAllText(Path.Combine(datasetDir, "labels.csv")));
    var results = new List<CandidateResult>();
    foreach (var spec in specs)
    {
        Console.WriteLine($"running {spec.Name} on {frames.Count} frames...");
        results.Add(BakeOff.Run(spec, frames,
            frame =>
            {
                var root = Path.GetFullPath(datasetDir);
                var full = Path.GetFullPath(Path.Combine(root, frame.RelativePath));
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Label path escapes dataset dir: {frame.RelativePath}");
                return DecodeRgb24(full, spec.InputSize);
            },
            s => new OnnxInferenceProvider(s.ModelPath)));
    }
    File.WriteAllText("bakeoff-report.json", BakeOff.ToJson(results));
    File.WriteAllText("bakeoff-report.md", BakeOff.ToMarkdown(results));
    Console.WriteLine(BakeOff.ToMarkdown(results));
    Console.WriteLine("wrote bakeoff-report.json and bakeoff-report.md");
    return 0;
}

static byte[] DecodeRgb24(string imagePath, int size)
{
    if (!File.Exists(imagePath)) throw new FileNotFoundException($"Frame not found: {imagePath}");
    var psi = new ProcessStartInfo("ffmpeg")
    {
        RedirectStandardOutput = true, RedirectStandardError = true,
        UseShellExecute = false, CreateNoWindow = true,
    };
    foreach (var a in new[] { "-v", "error", "-i", imagePath,
                 "-vf", $"scale={size}:{size}:force_original_aspect_ratio=decrease,pad={size}:{size}:(ow-iw)/2:(oh-ih)/2",
                 "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "-" })
        psi.ArgumentList.Add(a);
    using var process = Process.Start(psi)
        ?? throw new InvalidOperationException("Could not start ffmpeg (is it installed and on PATH?).");
    using var ms = new MemoryStream();
    var stderr = process.StandardError.ReadToEndAsync();
    process.StandardOutput.BaseStream.CopyTo(ms);
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"ffmpeg failed decoding {Path.GetFileName(imagePath)}: {stderr.Result.Trim()}");
    return ms.ToArray();
}
