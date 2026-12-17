namespace ClearFrame.Domain;

/// <summary>Integer microseconds from normalized media presentation start (SAD section 11).
/// Never persist floating-point seconds as an event boundary.</summary>
public readonly record struct MediaTimestamp(long Microseconds) : IComparable<MediaTimestamp>
{
    public static MediaTimestamp Zero => new(0);
    public static MediaTimestamp FromSeconds(double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds), "Timestamp must be finite.");
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        return new(checked((long)Math.Round(seconds * 1_000_000d, MidpointRounding.AwayFromZero)));
    }
    public double TotalSeconds => Microseconds / 1_000_000d;
    public int CompareTo(MediaTimestamp other) => Microseconds.CompareTo(other.Microseconds);
    public static bool operator <(MediaTimestamp a, MediaTimestamp b) => a.Microseconds < b.Microseconds;
    public static bool operator >(MediaTimestamp a, MediaTimestamp b) => a.Microseconds > b.Microseconds;
    public static bool operator <=(MediaTimestamp a, MediaTimestamp b) => a.Microseconds <= b.Microseconds;
    public static bool operator >=(MediaTimestamp a, MediaTimestamp b) => a.Microseconds >= b.Microseconds;
    public static MediaTimestamp operator +(MediaTimestamp a, TimeSpan b) => new(checked(a.Microseconds + b.Ticks / 10));
    public static MediaTimestamp operator -(MediaTimestamp a, TimeSpan b) => new(Math.Max(0, a.Microseconds - b.Ticks / 10));
    public override string ToString() => TimeSpan.FromTicks(Microseconds * 10).ToString("c", System.Globalization.CultureInfo.InvariantCulture);
}

public enum ContentCategory { Nudity, Sex, Kissing, Suggestive, SexualDialogue }
public enum EvidenceModality { Video, Audio, Subtitles }
public enum ScanQuality { Fast = 0, Balanced = 1, HighAccuracy = 2 }
public enum CoverageState { Provisional, Complete, Failed, Unavailable }
public enum ReviewState { Confirmed, ReviewRequired, Rejected, UserAllowed, UserSkipped, Deferred }
public enum FilteringMode { Skip, BlackScreenMute, Blur }

public sealed record TimeInterval(MediaTimestamp Start, MediaTimestamp End)
{
    public bool IsValid => End > Start;
    public bool Contains(MediaTimestamp t) => t >= Start && t < End;
    public bool OverlapsOrTouches(TimeInterval other) => Start <= other.End && other.Start <= End;
}

public sealed record DetectedEvent(
    string Id, ContentCategory Category, TimeInterval Interval, double Confidence,
    IReadOnlySet<EvidenceModality> Evidence, ReviewState ReviewState,
    string ModelId, string ModelVersion)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) throw new ArgumentException("Event id is required.");
        if (!Interval.IsValid) throw new ArgumentException($"Event {Id}: end must be after start.");
        if (Confidence is < 0 or > 1 || double.IsNaN(Confidence))
            throw new ArgumentException($"Event {Id}: confidence must be in [0,1].");
        if (Evidence.Count == 0) throw new ArgumentException($"Event {Id}: at least one evidence modality is required.");
    }
}

public sealed record FilterProfile(
    string Id, string Name, IReadOnlySet<ContentCategory> EnabledCategories,
    FilteringMode Mode = FilteringMode.Skip,
    ScanQuality Quality = ScanQuality.Balanced,
    int PrePaddingMs = 250, int PostPaddingMs = 500)
{
    public void Validate()
    {
        if (EnabledCategories.Count == 0) throw new ArgumentException("At least one category must be enabled.");
        ArgumentOutOfRangeException.ThrowIfNegative(PrePaddingMs);
        ArgumentOutOfRangeException.ThrowIfNegative(PostPaddingMs);
        if (PrePaddingMs > 60_000 || PostPaddingMs > 60_000)
            throw new ArgumentException("Padding must not exceed 60 seconds.");
    }
    public static FilterProfile Family() => new("family", "Family",
        Enum.GetValues<ContentCategory>().ToHashSet());
    /// <summary>Modalities that must complete before an interval counts as covered.
    /// Subtitle coverage is required only when a text track exists (caller decides).</summary>
    public IReadOnlySet<EvidenceModality> RequiredModalities(bool hasTextSubtitleTrack)
    {
        var required = new HashSet<EvidenceModality> { EvidenceModality.Video };
        if (EnabledCategories.Contains(ContentCategory.SexualDialogue))
        {
            required.Add(EvidenceModality.Audio);
            if (hasTextSubtitleTrack) required.Add(EvidenceModality.Subtitles);
        }
        return required;
    }
}
