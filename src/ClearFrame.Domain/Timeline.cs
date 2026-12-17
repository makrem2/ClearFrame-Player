using System.Text.Json;

namespace ClearFrame.Domain;

/// <summary>Validator for the versioned JSON timeline contract (PRD FR-014).
/// Schema: docs/timeline.schema.json. Exported timelines must never carry extracted
/// frames, subtitle text, or transcripts (PROJECT_CONTEXT section 4.5).</summary>
public static class TimelineValidator
{
    public const int SupportedMajorVersion = 1;
    private static readonly string[] ForbiddenFields =
        ["transcript", "subtitleText", "cueText", "frame", "frameImage", "thumbnail", "audioData"];

    public static IReadOnlyList<string> Validate(string json)
    {
        var errors = new List<string>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException ex) { return [$"Invalid JSON: {ex.Message}"]; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return ["Root must be an object."];
            foreach (var field in ForbiddenFields)
                if (ContainsProperty(root, field)) // case-insensitive: "Transcript" must not bypass
                    errors.Add($"Forbidden content field '{field}' must not appear in a timeline.");

            if (!root.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.String
                || !Version.TryParse(version.GetString(), out var parsed))
                errors.Add("schemaVersion (e.g. '1.0') is required.");
            else if (parsed.Major != SupportedMajorVersion)
                errors.Add($"Unsupported timeline major version {parsed.Major}; supported: {SupportedMajorVersion}.");

            if (!root.TryGetProperty("asset", out var asset) || asset.ValueKind != JsonValueKind.Object
                || !asset.TryGetProperty("fingerprint", out var fp)
                || fp.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(fp.GetString()))
                errors.Add("asset.fingerprint is required (path alone is not an identity).");

            if (!root.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array)
            { errors.Add("events array is required."); return errors; }

            var i = 0;
            foreach (var e in events.EnumerateArray())
            {
                i++;
                if (e.ValueKind != JsonValueKind.Object)
                { errors.Add($"events[{i}]: must be an object."); continue; }
                if (!e.TryGetProperty("category", out var cat)
                    || cat.ValueKind != JsonValueKind.String
                    || !Enum.TryParse<ContentCategory>(cat.GetString(), ignoreCase: true, out _))
                    errors.Add($"events[{i}]: unknown or missing category.");
                var start = GetLong(e, "startUs"); var end = GetLong(e, "endUs");
                if (start is null || end is null || end <= start || start < 0)
                    errors.Add($"events[{i}]: require integer 0 <= startUs < endUs (microseconds).");
                if (e.TryGetProperty("confidence", out var conf)
                    && (conf.ValueKind != JsonValueKind.Number || conf.GetDouble() is < 0 or > 1))
                    errors.Add($"events[{i}]: confidence must be in [0,1].");
                if (!e.TryGetProperty("reviewState", out var rs)
                    || rs.ValueKind != JsonValueKind.String
                    || !Enum.TryParse<ReviewState>(rs.GetString(), ignoreCase: true, out _))
                    errors.Add($"events[{i}]: unknown or missing reviewState.");
                if (!e.TryGetProperty("evidence", out var ev) || ev.ValueKind != JsonValueKind.Array
                    || ev.GetArrayLength() == 0)
                    errors.Add($"events[{i}]: at least one evidence modality is required.");
            }
        }
        return errors;
    }

    private static long? GetLong(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetInt64(out var n) ? n : null;

    private static bool ContainsProperty(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var prop in element.EnumerateObject())
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase)
                    || ContainsProperty(prop.Value, name)) return true;
        if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
                if (ContainsProperty(item, name)) return true;
        return false;
    }
}
