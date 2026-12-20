using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ClearFrame.Analysis;
using ClearFrame.Domain;

namespace ClearFrame.Infrastructure;

/// <summary>Shared FFmpeg process plumbing: argument list only, "--" before the
/// input path, stderr always drained, cancellation kills the child tree.</summary>
internal static class FfmpegProcess
{
    public static Process Start(string executable, IEnumerable<string> arguments)
    {
        var besideExe = Path.Combine(AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? executable + ".exe" : executable);
        if (File.Exists(besideExe)) executable = besideExe;
        var psi = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);
        var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"{executable} could not be started. Is FFmpeg installed?");
        process.StandardInput.Close();
        return process;
    }

    public static async Task KillOnCancelAsync(Process process, CancellationToken ct)
    {
        try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
    }

    public static string Seconds(MediaTimestamp t) =>
        t.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture);
}

/// <summary>
/// Frame extraction via FFmpeg rawvideo pipe. The fps filter resamples to a
/// constant rate, giving deterministic presentation timestamps even for VFR
/// sources. The OS pipe provides backpressure: FFmpeg blocks when the
/// classifier is busy instead of filling memory. A non-zero FFmpeg exit is an
/// error, never an empty-but-complete window. Original media is never modified.
/// </summary>
public sealed class FfmpegFrameExtractor(string ffmpegPath = "ffmpeg") : IFrameExtractor
{
    public async IAsyncEnumerable<VideoFrameSample> ExtractAsync(
        string path, TimeInterval window, SamplingPlan plan,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var duration = (window.End.Microseconds - window.Start.Microseconds) / 1_000_000d;
        using var process = FfmpegProcess.Start(ffmpegPath,
        [
            "-v", "error", "-hwaccel", "auto", "-ss", FfmpegProcess.Seconds(window.Start),
            "-protocol_whitelist", "file", "-i", path, "-t", duration.ToString("F3", CultureInfo.InvariantCulture),
            // fps resamples to a constant rate, so frame i presents at
            // window.Start + i/rate by construction (VFR sources are
            // duplicated/dropped by the filter). Aspect is preserved with padding;
            // squashing to square would distort classifier input.
            "-vf", $"fps={plan.FramesPerSecond.ToString(CultureInfo.InvariantCulture)}," +
                   $"scale={plan.FrameWidth}:{plan.FrameHeight}:force_original_aspect_ratio=decrease," +
                   $"pad={plan.FrameWidth}:{plan.FrameHeight}:(ow-iw)/2:(oh-ih)/2",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "-",
        ]);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        var frameBytes = plan.FrameBytes;
        var index = 0;
        try
        {
            while (true)
            {
                var buffer = new byte[frameBytes];
                var read = 0;
                while (read < frameBytes)
                {
                    var n = await process.StandardOutput.BaseStream
                        .ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
                    if (n == 0) break;
                    read += n;
                }
                if (read < frameBytes) break; // EOF or truncated final frame: discard partial
                var timestamp = window.Start + TimeSpan.FromSeconds(index / plan.FramesPerSecond);
                index++;
                yield return new VideoFrameSample(timestamp, plan.FrameWidth, plan.FrameHeight, buffer);
            }
        }
        finally
        {
            if (!process.HasExited)
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }
        _ = await stderrTask.ConfigureAwait(false);
        await FfmpegProcess.KillOnCancelAsync(process, ct).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"FFmpeg extraction failed (exit {process.ExitCode}); the file may be corrupt or unsupported.");
    }

}

/// <summary>Audio extraction as 16 kHz mono PCM16 segments (ASR-ready), bounded
/// by segment size; no temp files, no transcript persistence.</summary>
public sealed class FfmpegAudioExtractor(string ffmpegPath = "ffmpeg") : IAudioExtractor
{
    private const int SampleRate = 16_000;
    private const int SegmentSeconds = 5;
    private const int SegmentBytes = SampleRate * SegmentSeconds * 2;

    public async IAsyncEnumerable<AudioSegment> ExtractAsync(
        string path, TimeInterval window, [EnumeratorCancellation] CancellationToken ct)
    {
        var duration = (window.End.Microseconds - window.Start.Microseconds) / 1_000_000d;
        using var process = FfmpegProcess.Start(ffmpegPath,
        [
            "-v", "error", "-ss", FfmpegProcess.Seconds(window.Start),
            "-protocol_whitelist", "file", "-i", path, "-t", duration.ToString("F3", CultureInfo.InvariantCulture),
            "-vn", "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "s16le", "-",
        ]);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        var offsetSeconds = 0d;
        try
        {
            while (true)
            {
                var buffer = new byte[SegmentBytes];
                var read = 0;
                while (read < SegmentBytes)
                {
                    var n = await process.StandardOutput.BaseStream
                        .ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
                    if (n == 0) break;
                    read += n;
                }
                if (read == 0) break;
                if (read < SegmentBytes) Array.Resize(ref buffer, read);
                var segmentDuration = read / 2.0 / SampleRate;
                var start = window.Start + TimeSpan.FromSeconds(offsetSeconds);
                yield return new AudioSegment(start, start + TimeSpan.FromSeconds(segmentDuration), buffer);
                offsetSeconds += segmentDuration;
                if (read < SegmentBytes) break;
            }
        }
        finally
        {
            if (!process.HasExited)
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }
        _ = await stderrTask.ConfigureAwait(false);
        await FfmpegProcess.KillOnCancelAsync(process, ct).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"FFmpeg extraction failed (exit {process.ExitCode}); the file may be corrupt or unsupported.");
    }
}

/// <summary>Extracts the first embedded text subtitle track as SRT via FFmpeg
/// and parses it. Image-based tracks fail conversion and return null
/// (Unavailable coverage), never a silent empty-as-clean result.</summary>
public sealed class FfmpegSubtitleTrackExtractor(
    string ffmpegPath = "ffmpeg", string ffprobePath = "ffprobe") : ISubtitleTrackExtractor
{
    /// <summary>Picks a text subtitle stream index by language preference.
    /// Image codecs (hdmv_pgs_subtitle, dvd_subtitle, dvb_subtitle) are skipped.</summary>
    public static int? PickSubtitleStream(
        IReadOnlyList<(int Index, string? Codec, string? Language)> streams,
        IReadOnlyList<string> preferredLanguages)
    {
        var text = streams.Where(s => s.Codec is not ("hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle")).ToList();
        foreach (var lang in preferredLanguages)
        {
            var hit = text.FirstOrDefault(s =>
                string.Equals(s.Language, lang, StringComparison.OrdinalIgnoreCase)
                || (lang == "ar" && s.Language == "ara")
                || (lang == "en" && s.Language == "eng")
                || (lang == "fr" && s.Language is "fra" or "fre"));
            if (hit.Codec is not null) return hit.Index;
        }
        return text.Count > 0 ? text[0].Index : null;
    }

    public async Task<IReadOnlyList<SubtitleCue>?> ExtractTextTrackAsync(
        string path, IReadOnlyList<string> preferredLanguages, CancellationToken ct)
    {
        var streams = await ProbeSubtitleStreamsAsync(path, ct).ConfigureAwait(false);
        var index = PickSubtitleStream(streams, preferredLanguages);
        if (index is null) return null;
        return await ExtractStreamAsync(path, $"0:{index}", ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<(int, string?, string?)>> ProbeSubtitleStreamsAsync(
        string path, CancellationToken ct)
    {
        using var process = FfmpegProcess.Start(ffprobePath,
            ["-v", "error", "-select_streams", "s", "-show_entries",
             "stream=index,codec_name:stream_tags=language", "-of", "json", "--", path]);
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await FfmpegProcess.KillOnCancelAsync(process, ct).ConfigureAwait(false);
        var json = await stdoutTask.ConfigureAwait(false);
        _ = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0) return [];
        using var doc = JsonDocument.Parse(json);
        var result = new List<(int, string?, string?)>();
        if (!doc.RootElement.TryGetProperty("streams", out var arr)) return result;
        foreach (var stream in arr.EnumerateArray())
        {
            var index = stream.GetProperty("index").GetInt32();
            var codec = stream.TryGetProperty("codec_name", out var c) ? c.GetString() : null;
            string? language = null;
            if (stream.TryGetProperty("tags", out var tags)
                && tags.TryGetProperty("language", out var lang)) language = lang.GetString();
            result.Add((index, codec, language));
        }
        return result;
    }

    public Task<IReadOnlyList<SubtitleCue>?> ExtractFirstTextTrackAsync(
        string path, CancellationToken ct) => ExtractStreamAsync(path, "0:s:0", ct);

    private async Task<IReadOnlyList<SubtitleCue>?> ExtractStreamAsync(
        string path, string map, CancellationToken ct)
    {
        using var process = FfmpegProcess.Start(ffmpegPath,
        ["-v", "error", "-protocol_whitelist", "file", "-i", path, "-map", map, "-f", "srt", "-"]);
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await FfmpegProcess.KillOnCancelAsync(process, ct).ConfigureAwait(false);
        var srt = await stdoutTask.ConfigureAwait(false);
        _ = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(srt)) return null;
        return SubtitleParser.ParseSrt(srt).Cues;
    }
}
