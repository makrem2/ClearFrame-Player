using MediaTrack = ClearFrame.Media.Abstractions.MediaTrack;
using VlcMedia = LibVLCSharp.Shared.Media;
using ClearFrame.Domain;
using ClearFrame.Media.Abstractions;
using LibVLCSharp.Shared;

namespace ClearFrame.Playback.LibVlc;

/// <summary>
/// LibVLC adapter (fallback, ADR-0001). COMPILE-VERIFIED ONLY: no native LibVLC
/// in the build VM, no playback run. The host UI owns the VideoView surface;
/// this adapter owns LibVLC/MediaPlayer/Media lifetimes. CanHideVideo/CanBlur
/// are false until overlay compositing over the native surface is proven on
/// Windows. Position events arrive on LibVLC threads; consumers must marshal.
/// </summary>
public sealed class LibVlcPlaybackEngine : IPlaybackEngine
{
    private LibVLC? _libVlc;
    private MediaPlayer? _player;
    private VlcMedia? _media;
    private bool _disposed;

    public PlaybackCapabilities Capabilities { get; } = new(
        CanSeekAccurately: true, CanSelectAudioTrack: true, CanSelectSubtitleTrack: true,
        CanHideVideo: false, CanMute: true, CanBlur: false,
        RendersIntoHostSurface: false, BackendName: "LibVLC", BackendVersion: "unverified");
    public IReadOnlyList<MediaTrack> Tracks { get; private set; } = [];
    public event EventHandler<MediaTimestamp>? PositionChanged;
    public event EventHandler<PlaybackError>? PlaybackFailed;
    public event EventHandler? Ended;

    /// <summary>The host VideoView binds to this once initialized.</summary>
    public MediaPlayer? Player => _player;

    private MediaPlayer EnsurePlayer()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_player is not null) return _player;
        try
        {
            Core.Initialize();
            _libVlc = new LibVLC("--no-video-title-show");
            _player = new MediaPlayer(_libVlc);
        }
        catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException)
        {
            PlaybackFailed?.Invoke(this, new PlaybackError("native-missing",
                "LibVLC native library was not found. Install the ClearFrame native package."));
            throw new InvalidOperationException("LibVLC native library not found.", ex);
        }
        _player.TimeChanged += (_, e) =>
        {
            if (e.Time >= 0) PositionChanged?.Invoke(this, new MediaTimestamp(e.Time * 1000));
        };
        _player.EndReached += (_, _) => Ended?.Invoke(this, EventArgs.Empty);
        _player.EncounteredError += (_, _) => PlaybackFailed?.Invoke(this,
            new PlaybackError("playback-error", "LibVLC reported a playback error."));
        return _player;
    }

    public Task OpenAsync(string path, CancellationToken ct)
    {
        var player = EnsurePlayer();
        _media?.Dispose();
        _media = new VlcMedia(_libVlc!, new Uri(Path.GetFullPath(path)));
        player.Media = _media;
        // Track descriptions are empty until LibVLC parses the media; reading
        // them synchronously here would publish an empty track list.
        _media.ParsedChanged += (_, _) => Tracks =
        [
            .. (player.AudioTrackDescription ?? []).Select(t =>
                new MediaTrack(t.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "audio", null, t.Name, null)),
            .. (player.SpuDescription ?? []).Select(t =>
                new MediaTrack(t.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "subtitle", null, t.Name, null)),
        ];
        _ = _media.Parse(MediaParseOptions.ParseLocal, cancellationToken: ct);
        return Task.CompletedTask;
    }
    public Task PlayAsync(CancellationToken ct) { EnsurePlayer().Play(); return Task.CompletedTask; }
    public Task PauseAsync(CancellationToken ct) { EnsurePlayer().Pause(); return Task.CompletedTask; }
    public Task SeekAsync(MediaTimestamp position, CancellationToken ct)
    {
        EnsurePlayer().SeekTo(TimeSpan.FromMicroseconds(position.Microseconds));
        return Task.CompletedTask;
    }
    public Task SetVolumeAsync(float volume01, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(volume01);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(volume01, 1f);
        EnsurePlayer().Volume = (int)(volume01 * 100);
        return Task.CompletedTask;
    }
    public Task SetAudioTrackAsync(string? trackId, CancellationToken ct)
    {
        EnsurePlayer().SetAudioTrack(trackId is null ? -1 : int.Parse(trackId,
            System.Globalization.CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }
    public Task SetSubtitleTrackAsync(string? trackId, CancellationToken ct)
    {
        EnsurePlayer().SetSpu(trackId is null ? -1 : int.Parse(trackId,
            System.Globalization.CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }
    public Task SetVideoVisibilityAsync(bool visible, CancellationToken ct) =>
        throw new NotSupportedException(
            "Black-screen concealment is not proven for this backend yet (Capabilities.CanHideVideo=false).");
    public Task SetMutedAsync(bool muted, CancellationToken ct)
    { EnsurePlayer().Mute = muted; return Task.CompletedTask; }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _player?.Dispose();
        _media?.Dispose();
        _libVlc?.Dispose();
        return ValueTask.CompletedTask;
    }
}
