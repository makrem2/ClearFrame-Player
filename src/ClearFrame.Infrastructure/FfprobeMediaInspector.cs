using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ClearFrame.Domain;
using ClearFrame.Media.Abstractions;

namespace ClearFrame.Infrastructure;

/// <summary>
/// Media inspection via a local ffprobe process. Argument list only (never a shell
/// string), "--" before the path so a file named like an option cannot inject
/// flags, stdout and stderr drained concurrently (redirecting stderr without
/// reading it deadlocks once the pipe buffer fills), and cancellation kills the
/// child. No media leaves the device; the source file is opened read-only by ffprobe.
/// </summary>
public sealed class FfprobeMediaInspector(string ffprobePath = "ffprobe") : IMediaInspector
{
    public async Task<MediaMetadata> ProbeAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Media file not found.", path);
        var besideExe = Path.Combine(AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? ffprobePath + ".exe" : ffprobePath);
        var psi = new ProcessStartInfo(File.Exists(besideExe) ? besideExe : ffprobePath)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-v", "error", "-show_format", "-show_streams", "-of", "json", "--", path })
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("ffprobe could not be started. Is FFmpeg installed and on PATH?");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        var json = await stdoutTask.ConfigureAwait(false);
        _ = await stderrTask.ConfigureAwait(false); // drained; content may contain paths, never logged
        if (process.ExitCode != 0)
            throw new InvalidOperationException("ffprobe could not read this file (unsupported or corrupt).");
        return FfprobeJsonParser.Parse(json);
    }
}

public static class FfprobeJsonParser
{
    public static MediaMetadata Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var durationSeconds = 0d;
        if (root.TryGetProperty("format", out var format)
            && format.TryGetProperty("duration", out var duration)
            && duration.ValueKind == JsonValueKind.String)
            double.TryParse(duration.GetString(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out durationSeconds);

        var tracks = new List<MediaTrack>();
        int? width = null, height = null;
        double? averageFps = null;
        var isVfr = false;
        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var kind = GetString(stream, "codec_type") ?? "unknown";
                var codec = GetString(stream, "codec_name");
                string? language = null, title = null;
                if (stream.TryGetProperty("tags", out var tags))
                {
                    language = GetString(tags, "language");
                    title = GetString(tags, "title");
                }
                var index = stream.TryGetProperty("index", out var idx) && idx.TryGetInt32(out var i) ? i : tracks.Count;
                tracks.Add(new MediaTrack(index.ToString(CultureInfo.InvariantCulture), kind, language, title, codec));
                if (kind == "video" && width is null)
                {
                    if (stream.TryGetProperty("width", out var w) && w.TryGetInt32(out var wi)) width = wi;
                    if (stream.TryGetProperty("height", out var h) && h.TryGetInt32(out var hi)) height = hi;
                    var avg = ParseRational(GetString(stream, "avg_frame_rate"));
                    var real = ParseRational(GetString(stream, "r_frame_rate"));
                    averageFps = avg;
                    isVfr = avg is not null && real is not null && Math.Abs(avg.Value - real.Value) > 0.01;
                }
            }
        }
        return new MediaMetadata(
            durationSeconds > 0 ? MediaTimestamp.FromSeconds(durationSeconds) : MediaTimestamp.Zero,
            tracks, width, height, averageFps, isVfr);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static double? ParseRational(string? value)
    {
        if (value is null) return null;
        var parts = value.Split('/');
        if (parts.Length == 2
            && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var numerator)
            && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var denominator)
            && denominator != 0)
            return numerator / denominator;
        return double.TryParse(value, CultureInfo.InvariantCulture, out var plain) ? plain : null;
    }
}
