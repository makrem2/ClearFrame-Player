using System.Globalization;
using System.Text.RegularExpressions;
using ClearFrame.Domain;

namespace ClearFrame.Analysis;

/// <summary>A parsed cue. Text lives in memory for classification only; it is never
/// persisted or exported by default (PRD FR-006/FR-008).</summary>
public sealed record SubtitleCue(TimeInterval Interval, string Text);
public sealed record SubtitleParseResult(IReadOnlyList<SubtitleCue> Cues, int SkippedBlocks);

public static partial class SubtitleParser
{
    public static SubtitleParseResult Parse(string content, string format) =>
        format.ToLowerInvariant() switch
        {
            "srt" => ParseSrt(content),
            "vtt" => ParseVtt(content),
            "ass" or "ssa" => ParseAss(content),
            _ => throw new NotSupportedException(
                $"Subtitle format '{format}' is not a supported text format (image-based tracks need OCR, a later phase)."),
        };

    public static SubtitleParseResult ParseSrt(string content)
    {
        var cues = new List<SubtitleCue>(); var skipped = 0;
        foreach (var block in SplitBlocks(content))
        {
            var lines = block.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            var timing = lines.FirstOrDefault(l => l.Contains("-->", StringComparison.Ordinal));
            if (timing is null || !TryParseRange(timing, out var interval)) { skipped++; continue; }
            var text = string.Join(' ', lines.SkipWhile(l => l != timing).Skip(1));
            if (text.Length > 0) cues.Add(new(interval, StripTags(text)));
        }
        return new(cues, skipped);
    }

    public static SubtitleParseResult ParseVtt(string content)
    {
        var cues = new List<SubtitleCue>(); var skipped = 0;
        foreach (var block in SplitBlocks(content))
        {
            if (block.StartsWith("WEBVTT", StringComparison.Ordinal)
                || block.StartsWith("NOTE", StringComparison.Ordinal)
                || block.StartsWith("STYLE", StringComparison.Ordinal)) continue;
            var lines = block.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            var timing = lines.FirstOrDefault(l => l.Contains("-->", StringComparison.Ordinal));
            if (timing is null || !TryParseRange(timing, out var interval)) { skipped++; continue; }
            var text = string.Join(' ', lines.SkipWhile(l => l != timing).Skip(1));
            if (text.Length > 0) cues.Add(new(interval, StripTags(text)));
        }
        return new(cues, skipped);
    }

    public static SubtitleParseResult ParseAss(string content)
    {
        var cues = new List<SubtitleCue>(); var skipped = 0;
        string[]? fields = null;
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
                fields = line[7..].Split(',').Select(f => f.Trim()).ToArray();
            else if (line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase) && fields is null)
                skipped++; // Dialogue before any Format line: malformed, counted not crashed
            else if (line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase) && fields is not null)
            {
                // Text is the last field and may contain commas: split into at most fields.Length parts.
                var parts = line[9..].Split(',', fields.Length);
                if (parts.Length < fields.Length) { skipped++; continue; }
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (field, value) in fields.Zip(parts)) map.TryAdd(field, value.Trim());
                if (!map.TryGetValue("Start", out var s) || !map.TryGetValue("End", out var e)
                    || !TryParseAssTime(s, out var start) || !TryParseAssTime(e, out var end)
                    || end <= start) { skipped++; continue; }
                var text = StripTags(map.GetValueOrDefault("Text", ""));
                if (text.Length > 0) cues.Add(new(new(start, end), text));
            }
        }
        return new(cues, skipped);
    }

    private static IEnumerable<string> SplitBlocks(string content) =>
        Regex.Split(content.Replace("\r\n", "\n", StringComparison.Ordinal), @"\n\s*\n")
             .Select(b => b.Trim()).Where(b => b.Length > 0);

    private static bool TryParseRange(string timing, out TimeInterval interval)
    {
        interval = default!;
        var sides = timing.Split("-->", StringSplitOptions.TrimEntries);
        if (sides.Length != 2) return false;
        // VTT cue settings follow the end time; SRT coordinates may too.
        if (!TryParseClock(sides[0].Split(' ')[0], out var start)
            || !TryParseClock(sides[1].Split(' ')[0], out var end) || end <= start) return false;
        interval = new(start, end); return true;
    }

    private static bool TryParseClock(string value, out MediaTimestamp result)
    {
        result = default;
        var normalized = value.Replace(',', '.');
        if (!TimeSpan.TryParseExact(normalized, [@"h\:mm\:ss\.fff", @"mm\:ss\.fff", @"h\:mm\:ss", @"mm\:ss"],
                CultureInfo.InvariantCulture, out var ts)) return false;
        result = new(ts.Ticks / 10); return true;
    }

    private static bool TryParseAssTime(string value, out MediaTimestamp result)
    {
        result = default;
        // ASS: H:MM:SS.cc (centiseconds)
        if (!TimeSpan.TryParseExact(value.Trim(), @"h\:mm\:ss\.ff", CultureInfo.InvariantCulture, out var ts))
            return false;
        result = new(ts.Ticks / 10); return true;
    }

    [GeneratedRegex("<[^>]+>|\\{[^}]*\\}")]
    private static partial Regex TagRegex();
    private static string StripTags(string text) => TagRegex().Replace(text, "").Trim();
}

/// <summary>Decodes subtitle file bytes. Real-world Arabic/French subtitles are
/// often Windows-1256/1252, not UTF-8. Strict UTF-8 first; when that fails and
/// high bytes are dense (Arabic letters in cp1256 sit at 0xC0-0xFF and make up
/// a large share of the file, unlike sparse French accents in cp1252), decode
/// as Windows-1256 so Arabic text survives instead of turning into Latin-1
/// mojibake that no dialogue term can match. Otherwise Latin-1 preserves the
/// bytes deterministically.</summary>
public static class SubtitleTextDecoder
{
    // Windows-1256 mapping for bytes 0x80-0xFF.
    private const string Cp1256High =
        "\u20ac\u067e\u201a\u0192\u201e\u2026\u2020\u2021\u02c6\u2030\u0679\u2039\u0152\u0686\u0698\u0688" +
        "\u06af\u2018\u2019\u201c\u201d\u2022\u2013\u2014\u06a9\u2122\u0691\u203a\u0153\u200c\u200d\u06ba" +
        "\u00a0\u060c\u00a2\u00a3\u00a4\u00a5\u00a6\u00a7\u00a8\u00a9\u06be\u00ab\u00ac\u00ad\u00ae\u00af" +
        "\u00b0\u00b1\u00b2\u00b3\u00b4\u00b5\u00b6\u00b7\u00b8\u00b9\u061b\u00bb\u00bc\u00bd\u00be\u061f" +
        "\u06c1\u0621\u0622\u0623\u0624\u0625\u0626\u0627\u0628\u0629\u062a\u062b\u062c\u062d\u062e\u062f" +
        "\u0630\u0631\u0632\u0633\u0634\u0635\u0636\u00d7\u0637\u0638\u0639\u063a\u0640\u0641\u0642\u0643" +
        "\u00e0\u0644\u00e2\u0645\u0646\u0647\u0648\u00e7\u00e8\u00e9\u00ea\u00eb\u0649\u064a\u00ee\u00ef" +
        "\u064b\u064c\u064d\u064e\u00f4\u064f\u0650\u00f7\u0651\u00f9\u0652\u00fb\u00fc\u200e\u200f\u06d2";

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            return System.Text.Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE }))
            return System.Text.Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xFE, 0xFF }))
            return System.Text.Encoding.BigEndianUnicode.GetString(bytes[2..]);
        try
        {
            return new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false,
                throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (System.Text.DecoderFallbackException)
        {
            var high = 0;
            foreach (var b in bytes) if (b >= 0xC0) high++;
            if (high >= 32 && high * 100 > bytes.Length * 15)
            {
                var chars = new char[bytes.Length];
                for (var i = 0; i < bytes.Length; i++)
                    chars[i] = bytes[i] < 0x80 ? (char)bytes[i] : Cp1256High[bytes[i] - 0x80];
                return new string(chars);
            }
            return System.Text.Encoding.Latin1.GetString(bytes);
        }
    }
}

/// <summary>Picks an external subtitle file sitting beside the movie
/// (movie.srt, movie.ar.srt, movie.eng.ass, ...). Players auto-load these for
/// viewing, so the dialogue scanner must read the same file or it silently
/// scans nothing while the user watches subtitled dialogue.</summary>
public static class SidecarSubtitles
{
    private static readonly string[] Extensions = [".srt", ".ass", ".ssa", ".vtt"];

    public static string? Pick(string moviePath, IEnumerable<string> candidatePaths)
    {
        var baseName = Path.GetFileNameWithoutExtension(moviePath);
        string? best = null;
        var bestRank = int.MaxValue;
        foreach (var candidate in candidatePaths)
        {
            var name = Path.GetFileName(candidate);
            var ext = Path.GetExtension(name).ToLowerInvariant();
            var extRank = Array.IndexOf(Extensions, ext);
            if (extRank < 0) continue;
            var stem = name[..^ext.Length];
            int langRank;
            if (stem.Equals(baseName, StringComparison.OrdinalIgnoreCase))
                langRank = 3; // untagged: after ar/en/fr, before other languages
            else if (stem.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase))
            {
                var tag = stem[(baseName.Length + 1)..].ToLowerInvariant();
                langRank = tag switch
                {
                    "ar" or "ara" or "arabic" => 0,
                    "en" or "eng" or "english" => 1,
                    "fr" or "fra" or "fre" or "french" => 2,
                    _ => 4,
                };
            }
            else continue;
            var rank = langRank * 10 + extRank;
            if (rank < bestRank) { bestRank = rank; best = candidate; }
        }
        return best;
    }

    /// <summary>Scans the movie's folder for a sidecar subtitle file.</summary>
    public static string? FindBeside(string moviePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(moviePath));
            if (dir is null || !Directory.Exists(dir)) return null;
            return Pick(moviePath, Directory.EnumerateFiles(dir));
        }
        catch { return null; }
    }
}
