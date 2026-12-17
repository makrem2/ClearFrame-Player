using System.Diagnostics;
using System.Text.Json;
using ClearFrame.Analysis;

namespace ClearFrame.Infrastructure;

/// <summary>
/// whisper.cpp (MIT) process adapter. Writes the segment to a temp WAV,
/// runs whisper-cli with JSON output, deletes both files. Transcript stays
/// in memory. Missing binary/model is a typed failure, never empty-as-clean:
/// callers must treat it as modality failure, not silence.
/// </summary>
public sealed class WhisperTranscriber(string whisperCliPath, string modelPath, string modelVersion = "small")
    : ITranscriber
{
    public string ModelId => "whisper.cpp";
    public string ModelVersion => modelVersion;

    public async Task<string> TranscribeAsync(AudioSegment segment, string? language, CancellationToken ct)
    {
        if (!File.Exists(whisperCliPath))
            throw new InvalidOperationException($"whisper-cli not found at '{whisperCliPath}'.");
        if (!File.Exists(modelPath))
            throw new InvalidOperationException($"Whisper model not found at '{modelPath}'.");
        var dir = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "clearframe-whisper-" + Guid.NewGuid().ToString("N")));
        try
        {
            var wav = Path.Combine(dir.FullName, "segment.wav");
            await File.WriteAllBytesAsync(wav, Wav16kMono(segment.Pcm16Mono16Khz), ct).ConfigureAwait(false);
            var psi = new ProcessStartInfo(whisperCliPath)
            {
                RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in new[] { "-m", modelPath, "-f", wav, "-oj", "-of",
                         Path.Combine(dir.FullName, "out"), "-nt",
                         "-l", language ?? "auto" })
                psi.ArgumentList.Add(a);
            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Could not start whisper-cli.");
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw;
            }
            _ = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            var jsonPath = Path.Combine(dir.FullName, "out.json");
            if (process.ExitCode != 0 || !File.Exists(jsonPath))
                throw new InvalidOperationException(
                    $"whisper-cli failed (exit {process.ExitCode}): {stderr.Trim()}");
            return ParseWhisperJson(await File.ReadAllTextAsync(jsonPath, ct).ConfigureAwait(false));
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    public static string ParseWhisperJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("transcription", out var segments)
            || segments.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Unexpected whisper JSON: no transcription array.");
        return string.Join(' ', segments.EnumerateArray()
            .Select(s => s.TryGetProperty("text", out var t) ? t.GetString()?.Trim() : null)
            .Where(t => !string.IsNullOrEmpty(t)));
    }

    internal static byte[] Wav16kMono(byte[] pcm)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(pcm.Length); w.Write(pcm);
        return ms.ToArray();
    }
}
