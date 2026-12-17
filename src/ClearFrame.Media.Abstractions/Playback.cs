using ClearFrame.Domain;

namespace ClearFrame.Media.Abstractions;

/// <summary>What a backend can actually do. Blur/black are capability flags, not promises:
/// a backend that cannot do them must say so (PRD FR-013).</summary>
public sealed record PlaybackCapabilities(
    bool CanSeekAccurately, bool CanSelectAudioTrack, bool CanSelectSubtitleTrack,
    bool CanHideVideo, bool CanMute, bool CanBlur, bool RendersIntoHostSurface,
    string BackendName, string BackendVersion);

public sealed record MediaTrack(string Id, string Kind, string? Language, string? Title, string? Codec);
public sealed record MediaMetadata(
    MediaTimestamp Duration, IReadOnlyList<MediaTrack> Tracks,
    int? Width, int? Height, double? AverageFrameRate, bool IsVariableFrameRate);

/// <summary>Adapter port for LibVLC / libmpv / future backends (SAD section 5.7).
/// Implementations own native handles and must dispose them deterministically.</summary>
public sealed record PlaybackError(string Code, string Message);

public interface IPlaybackEngine : IAsyncDisposable
{
    PlaybackCapabilities Capabilities { get; }
    /// <summary>Tracks of the currently open media; empty before OpenAsync.</summary>
    IReadOnlyList<MediaTrack> Tracks { get; }
    event EventHandler<MediaTimestamp>? PositionChanged;
    event EventHandler<PlaybackError>? PlaybackFailed;
    event EventHandler? Ended;
    Task OpenAsync(string path, CancellationToken ct);
    Task PlayAsync(CancellationToken ct);
    Task PauseAsync(CancellationToken ct);
    Task SeekAsync(MediaTimestamp position, CancellationToken ct);
    Task SetVolumeAsync(float volume01, CancellationToken ct);
    Task SetAudioTrackAsync(string? trackId, CancellationToken ct);
    Task SetSubtitleTrackAsync(string? trackId, CancellationToken ct);
    Task SetVideoVisibilityAsync(bool visible, CancellationToken ct);
    Task SetMutedAsync(bool muted, CancellationToken ct);
}

public interface IMediaInspector
{
    Task<MediaMetadata> ProbeAsync(string path, CancellationToken ct);
}
