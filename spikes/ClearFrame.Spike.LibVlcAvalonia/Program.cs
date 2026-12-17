using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;

// Phase 0 spike (compile-verified here; GUI/native playback NOT run in this Linux
// headless VM and NOT run on Windows yet). Questions it must answer on Windows:
// seek accuracy, track enumeration, overlay-over-VideoView (airspace), black screen,
// blur feasibility, packaging size, memory over a long file.
internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

internal sealed class App : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new SpikeWindow(desktop.Args?.FirstOrDefault());
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class SpikeWindow : Window
{
    private readonly LibVLC? _libVlc;
    private readonly MediaPlayer? _player;
    private Media? _media;
    private readonly TextBlock _status = new() { Text = "LibVLC spike: pass a media file path as argument." };

    public SpikeWindow(string? path)
    {
        Title = "ClearFrame spike - LibVLCSharp + Avalonia 11.3";
        Width = 960; Height = 600;
        try
        {
            Core.Initialize();
            _libVlc = new LibVLC("--no-video-title-show");
            _player = new MediaPlayer(_libVlc);
        }
        catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException)
        {
            // Missing native LibVLC is an expected spike outcome, not a crash.
            _status.Text = $"LibVLC unavailable: {ex.Message}";
            Content = _status;
            return;
        }
        var video = new VideoView { MediaPlayer = _player };
        // Black-screen probe: an overlay sibling. Whether it composites above the native
        // video surface on Windows is exactly what the Windows run must verify.
        var blackOverlay = new Border { Background = Avalonia.Media.Brushes.Black, IsVisible = false };
        var surface = new Panel { Children = { video, blackOverlay } };

        var play = new Button { Content = "Play/Pause" };
        play.Click += (_, _) => { if (_player is null) return; if (_player.IsPlaying) _player.Pause(); else _player.Play(); };
        var seek = new Button { Content = "Seek +30s" };
        seek.Click += (_, _) => { if (_player is { Time: >= 0 }) _player.SeekTo(TimeSpan.FromMilliseconds(_player.Time + 30_000)); };
        var black = new Button { Content = "Toggle black overlay + mute" };
        black.Click += (_, _) => { blackOverlay.IsVisible = !blackOverlay.IsVisible; if (_player is not null) _player.Mute = blackOverlay.IsVisible; };
        var tracks = new Button { Content = "List tracks" };
        tracks.Click += (_, _) => _status.Text = _player is null ? "No player."
            : $"audio={string.Join(",", (_player.AudioTrackDescription ?? []).Select(t => t.Name))} " +
              $"subs={string.Join(",", (_player.SpuDescription ?? []).Select(t => t.Name))} lengthMs={_player.Length}";

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { play, seek, black, tracks } };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom); DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(bar); root.Children.Add(_status); root.Children.Add(surface);
        Content = root;

        if (path is not null && _libVlc is not null && _player is not null)
        {
            // Keep the Media alive for the player's lifetime; disposing it right
            // after assignment races the native player.
            _media = new Media(_libVlc, new Uri(Path.GetFullPath(path)));
            _player.Media = _media;
            _status.Text = $"Loaded {Path.GetFileName(path)} (not auto-playing).";
        }
        Closed += (_, _) => { _player?.Dispose(); _media?.Dispose(); _libVlc?.Dispose(); };
    }
}
