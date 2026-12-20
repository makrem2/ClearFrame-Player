using ClearFrame.Analysis;
using ClearFrame.Domain;

namespace ClearFrame.AI;

public sealed record CategoryMetrics(
    ContentCategory Category, int TruePositives, int FalsePositives, int FalseNegatives,
    double Precision, double Recall, double F1, double MeanBoundaryErrorSeconds);

/// <summary>
/// Per-category evaluation against labeled ground truth (master instruction
/// section 8): precision/recall/F1, false skips (FP), missed detections (FN),
/// and boundary error. An event matches a label of the same category when they
/// overlap; matching is greedy by overlap size so one prediction cannot claim
/// two labels. No accuracy claim is valid without this on held-out data.
/// </summary>
public static class EvaluationHarness
{
    public static IReadOnlyList<CategoryMetrics> Evaluate(
        IReadOnlyList<DetectedEvent> predicted, IReadOnlyList<DetectedEvent> groundTruth)
    {
        var results = new List<CategoryMetrics>();
        foreach (var category in Enum.GetValues<ContentCategory>())
        {
            var preds = predicted.Where(e => e.Category == category).ToList();
            var labels = groundTruth.Where(e => e.Category == category).ToList();
            if (preds.Count == 0 && labels.Count == 0) continue;
            var pairs = preds
                .SelectMany(p => labels.Select(l => (Pred: p, Label: l, Overlap: OverlapSeconds(p, l))))
                .Where(x => x.Overlap > 0)
                .OrderByDescending(x => x.Overlap).ToList();
            var matchedPreds = new HashSet<DetectedEvent>();
            var matchedLabels = new HashSet<DetectedEvent>();
            var boundaryErrors = new List<double>();
            foreach (var (pred, label, _) in pairs)
            {
                if (matchedPreds.Contains(pred) || matchedLabels.Contains(label)) continue;
                matchedPreds.Add(pred); matchedLabels.Add(label);
                boundaryErrors.Add(
                    (Math.Abs(pred.Interval.Start.Microseconds - label.Interval.Start.Microseconds)
                     + Math.Abs(pred.Interval.End.Microseconds - label.Interval.End.Microseconds))
                    / 2.0 / 1_000_000d);
            }
            var tp = matchedPreds.Count;
            var fp = preds.Count - tp;
            var fn = labels.Count - matchedLabels.Count;
            // No predictions against existing labels is 0 precision for reporting
            // purposes; 1.0 would inflate a model that detects nothing.
            var precision = tp + fp == 0 ? 0.0 : (double)tp / (tp + fp);
            var recall = tp + fn == 0 ? 0.0 : (double)tp / (tp + fn);
            var f1 = precision + recall == 0 ? 0 : 2 * precision * recall / (precision + recall);
            results.Add(new CategoryMetrics(category, tp, fp, fn, precision, recall, f1,
                boundaryErrors.Count == 0 ? 0 : boundaryErrors.Average()));
        }
        return results;
    }

    private static double OverlapSeconds(DetectedEvent a, DetectedEvent b)
    {
        var start = Math.Max(a.Interval.Start.Microseconds, b.Interval.Start.Microseconds);
        var end = Math.Min(a.Interval.End.Microseconds, b.Interval.End.Microseconds);
        return Math.Max(0, end - start) / 1_000_000d;
    }
}

/// <summary>
/// Deterministic lexicon baseline for subtitle dialogue scoring. This is NOT an
/// AI model and must never be marketed as detection: explicit terms only, so
/// implied/romantic dialogue is missed by design and common swear words that
/// appear in clean scenes (fr "putain", en "damn") are deliberately excluded.
/// A single term scores 0.6: below the fusion confirm threshold (PRD FR-006),
/// while the desktop scanner treats 0.6 as a flag because the owner asked for
/// explicit lines to skip. Matching normalizes case, Latin accents and Arabic
/// letter variants/diacritics; Latin terms match on word boundaries so clean
/// words containing a term ("Sussex") never fire.
/// </summary>
public sealed class LexiconDialogueClassifier : ISubtitleDialogueClassifier
{
    public string ModelId => "lexicon-baseline-not-ai";
    public string ModelVersion => "0.2";

    // Latin terms, already accent-folded. A trailing * means prefix (stem).
    private static readonly string[] LatinTerms =
    [
        "sexual intercourse", "erotic", "aroused", "orgasm", "horny",
        "fuck*", "blowjob", "handjob", "masturbat*", "porn*",
        "rapport sexuel", "erotique", "orgasme", "baise-moi", "baisee",
        "salope", "encule*", "branl*", "masturb*", "pute", "prostitue*",
    ];

    // Arabic terms, matched as substrings after normalization (prefixes like
    // ال/و attach to the word, so word boundaries do not apply).
    private static readonly string[] ArabicTerms =
    [
        "جنس", "شهوة", "شهواني", "اثارة", "عاهرة", "قحبة", "دعارة", "زنا",
        "فاحشة", "اغتصاب", "مضاجعة", "نكاح", "استمناء", "قضيب", "مهبل",
    ];

    private static readonly System.Text.RegularExpressions.Regex[] LatinPatterns =
        LatinTerms.Select(term => new System.Text.RegularExpressions.Regex(
            term.EndsWith('*')
                ? $@"\b{System.Text.RegularExpressions.Regex.Escape(term[..^1])}\w*"
                : $@"\b{System.Text.RegularExpressions.Regex.Escape(term)}\b",
            System.Text.RegularExpressions.RegexOptions.Compiled)).ToArray();

    private static readonly string[] NormalizedArabicTerms =
        ArabicTerms.Select(Normalize).ToArray();

    internal static string Normalize(string text)
    {
        var decomposed = text.ToLowerInvariant()
            .Normalize(System.Text.NormalizationForm.FormD);
        var chars = new List<char>(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
                == System.Globalization.UnicodeCategory.NonSpacingMark)
                continue; // Latin accents and Arabic harakat
            chars.Add(c switch
            {
                'أ' or 'إ' or 'آ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                'ـ' => '\0',
                _ => c,
            });
        }
        return new string(chars.Where(c => c != '\0').ToArray());
    }

    public Task<double> ScoreSexualDialogueAsync(string cueText, string? language, CancellationToken ct)
    {
        var normalized = Normalize(cueText);
        var hits = LatinPatterns.Count(p => p.IsMatch(normalized))
            + NormalizedArabicTerms.Count(term =>
                normalized.Contains(term, StringComparison.Ordinal));
        var score = hits switch { 0 => 0.0, 1 => 0.6, 2 => 0.8, _ => 0.9 };
        return Task.FromResult(score);
    }
}
