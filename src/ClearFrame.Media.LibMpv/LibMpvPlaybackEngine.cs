using System.Runtime.InteropServices;
using System.Text.Json;
using ClearFrame.Domain;
using ClearFrame.Media.Abstractions;

namespace ClearFrame.Playback.LibMpv;

/// <summary>
/// libmpv adapter behind IPlaybackEngine (provisional lead, ADR-0001).
/// COMPILE-VERIFIED ONLY: no native libmpv exists in the build VM and no
/// playback has been run. Capabilities are therefore conservative:
/// CanHideVideo/CanBlur are false until the Windows protocol proves a
/// black/blur path (render-API filter or overlay). Missing native library
/// surfaces as PlaybackFailed + a typed exception, never a crash.
/// Position comes from observing the time-pos property on mpv's event thread.
/// </summary>
public sealed partial class LibMpvPlaybackEngine : IPlaybackEngine
{
    static LibMpvPlaybackEngine()
    {
        // Windows mpv-dev packages ship libmpv-2.dll; .NET would otherwise
        // probe only mpv.dll/libmpv.dll and report the library missing
        // (found on owner's Windows machine 2026-12-16).
        NativeLibrary.SetDllImportResolver(typeof(LibMpvPlaybackEngine).Assembly,
            (name, assembly, searchPath) =>
            {
                if (name != "mpv") return IntPtr.Zero;
                foreach (var candidate in new[] { "libmpv-2.dll", "mpv-2.dll", "libmpv.dll", "mpv.dll", "libmpv.so.2", "libmpv.dylib" })
                {
                    var beside = Path.Combine(AppContext.BaseDirectory, candidate);
                    if (File.Exists(beside) && NativeLibrary.TryLoad(beside, out var handle)) return handle;
                    if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out handle)) return handle;
                }
                return IntPtr.Zero;
            });
    }

    private IntPtr _handle;
    private Thread? _eventThread;
    private volatile bool _disposed;

    public PlaybackCapabilities Capabilities { get; } = new(
        CanSeekAccurately: true, CanSelectAudioTrack: true, CanSelectSubtitleTrack: true,
        CanHideVideo: false, CanMute: true, CanBlur: false,
        RendersIntoHostSurface: true, BackendName: "libmpv", BackendVersion: "unverified");
    public IReadOnlyList<MediaTrack> Tracks { get; private set; } = [];
    /// <summary>Native host window handle (HWND on Windows). When set before
    /// first open, mpv renders inside the host window like VLC instead of
    /// opening its own window.</summary>
    public IntPtr HostWindowId { get; set; }
    public event EventHandler<MediaTimestamp>? PositionChanged;
    public event EventHandler<PlaybackError>? PlaybackFailed;
    public event EventHandler? Ended;

    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_handle != IntPtr.Zero) return;
        try
        {
            _handle = mpv_create();
            if (_handle == IntPtr.Zero) throw new InvalidOperationException("mpv_create returned null.");
            // Interim: mpv opens its own video window until the render-API
            // host surface is wired and proven (ADR-0001 Windows protocol).
            // vo=libmpv without a render context would show nothing.
            SetOption("keep-open", "yes");
            if (HostWindowId != IntPtr.Zero)
            {
                SetOption("wid", HostWindowId.ToInt64().ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
                SetOption("input-default-bindings", "no");
            }
            var rc = mpv_initialize(_handle);
            if (rc < 0) throw new InvalidOperationException($"mpv_initialize failed ({rc}).");
            mpv_observe_property(_handle, 1, "time-pos", MpvFormat.Double);
            _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "libmpv-events" };
            _eventThread.Start();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            PlaybackFailed?.Invoke(this, new PlaybackError("native-missing",
                "libmpv native library was not found. Install the ClearFrame native package."));
            throw new InvalidOperationException("libmpv native library not found.", ex);
        }
    }

    private void EventLoop()
    {
        while (!_disposed && _handle != IntPtr.Zero)
        {
            var eventPtr = mpv_wait_event(_handle, 0.5);
            if (eventPtr == IntPtr.Zero) continue;
            var mpvEvent = Marshal.PtrToStructure<MpvEvent>(eventPtr);
            switch (mpvEvent.EventId)
            {
                case MpvEventId.PropertyChange when mpvEvent.Data != IntPtr.Zero:
                    var property = Marshal.PtrToStructure<MpvEventProperty>(mpvEvent.Data);
                    if (property.Format == MpvFormat.Double && property.Data != IntPtr.Zero)
                    {
                        var seconds = Marshal.PtrToStructure<double>(property.Data);
                        if (double.IsFinite(seconds) && seconds >= 0)
                            PositionChanged?.Invoke(this, MediaTimestamp.FromSeconds(seconds));
                    }
                    break;
                case MpvEventId.EndFile:
                    Ended?.Invoke(this, EventArgs.Empty);
                    break;
                case MpvEventId.FileLoaded:
                    Tracks = ReadTracks();
                    break;
            }
        }
    }

    private List<MediaTrack> ReadTracks()
    {
        var jsonPtr = mpv_get_property_string(_handle, "track-list");
        if (jsonPtr == IntPtr.Zero) return [];
        try
        {
            var json = Marshal.PtrToStringUTF8(jsonPtr);
            if (json is null) return [];
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(track => new MediaTrack(
                track.TryGetProperty("id", out var id)
                    ? id.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) : "?",
                track.TryGetProperty("type", out var type) ? type.GetString() ?? "unknown" : "unknown",
                track.TryGetProperty("lang", out var lang) ? lang.GetString() : null,
                track.TryGetProperty("title", out var title) ? title.GetString() : null,
                track.TryGetProperty("codec", out var codec) ? codec.GetString() : null)).ToList();
        }
        catch (JsonException) { return []; }
        finally { mpv_free(jsonPtr); }
    }

    public Task OpenAsync(string path, CancellationToken ct)
    {
        EnsureInitialized();
        Command("loadfile", Path.GetFullPath(path));
        return Task.CompletedTask;
    }
    public Task PlayAsync(CancellationToken ct) { SetProperty("pause", "no"); return Task.CompletedTask; }
    public Task PauseAsync(CancellationToken ct) { SetProperty("pause", "yes"); return Task.CompletedTask; }
    public Task SeekAsync(MediaTimestamp position, CancellationToken ct)
    {
        Command("seek", position.TotalSeconds.ToString("F3",
            System.Globalization.CultureInfo.InvariantCulture), "absolute+exact");
        return Task.CompletedTask;
    }
    public Task SetVolumeAsync(float volume01, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(volume01);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(volume01, 1f);
        SetProperty("volume", (volume01 * 100).ToString("F0",
            System.Globalization.CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }
    public Task SetAudioTrackAsync(string? trackId, CancellationToken ct)
    { SetProperty("aid", trackId ?? "no"); return Task.CompletedTask; }
    public Task SetSubtitleTrackAsync(string? trackId, CancellationToken ct)
    { SetProperty("sid", trackId ?? "no"); return Task.CompletedTask; }
    public Task SetVideoVisibilityAsync(bool visible, CancellationToken ct) =>
        throw new NotSupportedException(
            "Black-screen concealment is not proven for this backend yet (Capabilities.CanHideVideo=false).");
    public Task SetMutedAsync(bool muted, CancellationToken ct)
    { SetProperty("mute", muted ? "yes" : "no"); return Task.CompletedTask; }

    private void SetOption(string name, string value) =>
        mpv_set_option_string(_handle, name, value);
    private void SetProperty(string name, string value)
    {
        EnsureInitialized();
        mpv_set_property_string(_handle, name, value);
    }
    private void Command(params string[] args)
    {
        EnsureInitialized();
        var pointers = new IntPtr[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++) pointers[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            pointers[^1] = IntPtr.Zero;
            var rc = mpv_command(_handle, pointers);
            if (rc < 0) PlaybackFailed?.Invoke(this,
                new PlaybackError("command-failed",
                    $"mpv command '{(args.Length > 0 ? args[0] : "?")}' failed ({rc})."));
        }
        finally { foreach (var p in pointers) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        if (_handle != IntPtr.Zero)
        {
            var handle = _handle;
            _handle = IntPtr.Zero;
            mpv_wakeup(handle);
            _eventThread?.Join(TimeSpan.FromSeconds(2));
            mpv_terminate_destroy(handle);
        }
        return ValueTask.CompletedTask;
    }

    private enum MpvFormat { None = 0, String = 1, Flag = 3, Int64 = 4, Double = 5 }
    private enum MpvEventId { None = 0, Shutdown = 1, FileLoaded = 8, EndFile = 7, PropertyChange = 22 }
    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEvent { public MpvEventId EventId; public int Error; public ulong ReplyUserdata; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventProperty { public IntPtr Name; public MpvFormat Format; public IntPtr Data; }

    [LibraryImport("mpv", EntryPoint = "mpv_create", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr mpv_create();
    [LibraryImport("mpv", EntryPoint = "mpv_initialize", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int mpv_initialize(IntPtr handle);
    [LibraryImport("mpv", EntryPoint = "mpv_command", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int mpv_command(IntPtr handle, IntPtr[] args);
    [LibraryImport("mpv", EntryPoint = "mpv_set_option_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int mpv_set_option_string(IntPtr handle, string name, string value);
    [LibraryImport("mpv", EntryPoint = "mpv_set_property_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int mpv_set_property_string(IntPtr handle, string name, string value);
    [LibraryImport("mpv", EntryPoint = "mpv_get_property_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr mpv_get_property_string(IntPtr handle, string name);
    [LibraryImport("mpv", EntryPoint = "mpv_observe_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int mpv_observe_property(IntPtr handle, ulong replyUserdata, string name, MpvFormat format);
    [LibraryImport("mpv", EntryPoint = "mpv_wait_event", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr mpv_wait_event(IntPtr handle, double timeout);
    [LibraryImport("mpv", EntryPoint = "mpv_wakeup", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void mpv_wakeup(IntPtr handle);
    [LibraryImport("mpv", EntryPoint = "mpv_free", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void mpv_free(IntPtr data);
    [LibraryImport("mpv", EntryPoint = "mpv_terminate_destroy", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void mpv_terminate_destroy(IntPtr handle);
}
