using Avalonia;
using AvaloniaApplication = Avalonia.Application;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using ClearFrame.Domain;
using ClearFrame.Playback.LibMpv;
using ClearFrame.Presentation;

namespace ClearFrame.Desktop;

// Desktop shell (Avalonia 12, MVVM). COMPILE-VERIFIED ONLY in this VM: no
// display, no native libmpv, no Windows run. The OpenGL surface is the libmpv
// render-API host; wiring mpv_render_context into it is the Windows-spike task.
// Until a model is installed the UI says filtering is unavailable instead of
// pretending playback is protected.
internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

internal sealed class App : AvaloniaApplication
{
    public override void OnFrameworkInitializationCompleted()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
        if (ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>Native child window that mpv renders into via the wid option,
/// so video plays inside ClearFrame like VLC, not in a separate app window.</summary>
internal sealed class VideoSurface : NativeControlHost
{
    public IntPtr Handle { get; private set; }
    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (OperatingSystem.IsWindows())
        {
            Handle = CreateWindowExW(0, "STATIC", "", 0x50000000, 0, 0, 100, 100,
                parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return new PlatformHandle(Handle, "HWND");
        }
        return base.CreateNativeControlCore(parent);
    }
    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (OperatingSystem.IsWindows() && Handle != IntPtr.Zero) DestroyWindow(Handle);
        Handle = IntPtr.Zero;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet =
        System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className,
        string windowName, int style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);
}

internal sealed class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private readonly LibMpvPlaybackEngine _engine = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _banner = new() { IsVisible = false };
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, Value = 0 };
    private readonly TextBlock _time = new() { Text = "00:00 / 00:00" };
    private readonly string _language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
    private IReadOnlyList<TimeInterval> _skipIntervals = [];
    private double _scannedUntilSeconds;
    private bool _scanComplete = true;
    private bool _frontierPaused;
    private bool _seekingPastSkip;
    private bool _scrubbing;
    private double _durationSeconds;
    private bool _playing;
    private readonly VideoSurface _surface = new();
    private string? _currentPath;
    private int _openGeneration;
    private CancellationTokenSource? _scanCts;
    private readonly List<(CheckBox Box, CategoryToggle Toggle)> _categoryBoxes = [];
    private readonly Border _loading = new() { IsVisible = false };
    private readonly TextBlock _loadingText = new();
    private readonly ProgressBar _loadingBar = new() { Minimum = 0, Maximum = 1 };
    private static string StatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ClearFrame", "state.json");
    private Dictionary<string, double> _resume = new();
    private List<string> _recent = new();

    public MainWindow()
    {
        Title = Strings.Get(_language, "app.title");
        try
        {
            using var iconStream = Avalonia.Platform.AssetLoader.Open(
                new Uri("avares://ClearFrame.Desktop/clearframe.png"));
            Icon = new WindowIcon(iconStream);
        }
        catch { /* icon is cosmetic; never block startup */ }
        Width = 1100; Height = 700;
        Background = new SolidColorBrush(Color.Parse("#0B0E12"));
        _status.Foreground = new SolidColorBrush(Color.Parse("#F5B544"));
        _status.FontSize = 13;
        _banner.Foreground = Brushes.White;
        _banner.Background = new SolidColorBrush(Color.Parse("#7A4A00"));
        _banner.Padding = new Thickness(12, 8);
        _time.Foreground = Brushes.White;
        _time.VerticalAlignment = VerticalAlignment.Center;
        _seek.Margin = new Thickness(16, 4);
        if (Strings.IsRtl(_language)) FlowDirection = Avalonia.Media.FlowDirection.RightToLeft;
        _status.Text = FilteringScanner.FindModel() is null
            ? Strings.Get(_language, "model.missing") + " Run scripts/get-model.ps1."
            : "Model found. Open a file: it is scanned first, then played with skipping.";
        _status.Margin = new Thickness(16, 6);

        var open = StyledButton(Strings.Get(_language, "player.open"));
        open.Click += async (_, _) =>
        {
            try { await OpenFileAsync().ConfigureAwait(true); }
            catch (Exception ex) { _status.Text = ex.Message; }
        };
        var playPause = StyledButton("▶");
        playPause.FontSize = 20;
        playPause.Click += async (_, _) =>
        {
            _playing = !_playing;
            playPause.Content = _playing ? "❚❚" : "▶";
            await GuardAsync(() => _playing
                ? _engine.PlayAsync(default)
                : _engine.PauseAsync(default)).ConfigureAwait(true);
        };
        var back10 = StyledButton("⏪ 10");
        back10.Click += async (_, _) => await GuardAsync(() => _engine.SeekAsync(
            MediaTimestamp.FromSeconds(Math.Max(0, _viewModel.Position.TotalSeconds - 10)),
            default)).ConfigureAwait(true);
        var fwd10 = StyledButton("10 ⏩");
        fwd10.Click += async (_, _) => await GuardAsync(() => _engine.SeekAsync(
            MediaTimestamp.FromSeconds(Math.Min(FrontierLimit(),
                _viewModel.Position.TotalSeconds + 10)), default)).ConfigureAwait(true);
        var fullscreen = StyledButton("⛶");
        fullscreen.Click += (_, _) => ToggleFullscreen();
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = 1, Width = 110,
            VerticalAlignment = VerticalAlignment.Center };
        volume.ValueChanged += async (_, e) =>
            await GuardAsync(() => _engine.SetVolumeAsync((float)e.NewValue, default))
                .ConfigureAwait(true);

        var categories = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(16, 6) };
        foreach (var toggle in _viewModel.Categories)
        {
            var check = new CheckBox { Content = toggle.Category.ToString(), IsChecked = toggle.Enabled, Foreground = Brushes.White };
            check.IsCheckedChanged += (_, _) => { toggle.Enabled = check.IsChecked == true; SaveState(); };
            _categoryBoxes.Add((check, toggle));
            categories.Children.Add(check);
        }

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Margin = new Thickness(16, 8),
            Children = { open, back10, playPause, fwd10, _time, volume, fullscreen },
        };
        _seek.Foreground = new SolidColorBrush(Color.Parse("#E50914"));
        _seek.AddHandler(PointerPressedEvent, (_, _) => _scrubbing = true,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _seek.AddHandler(PointerReleasedEvent, async (_, _) =>
        {
            _scrubbing = false;
            if (_durationSeconds > 0)
                await GuardAsync(() => _engine.SeekAsync(
                    MediaTimestamp.FromSeconds(Math.Min(_seek.Value * _durationSeconds, FrontierLimit())),
                    default)).ConfigureAwait(true);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        var openItem = new MenuItem { Header = "Open file..." };
        openItem.Click += async (_, _) =>
        {
            try { await OpenFileAsync().ConfigureAwait(true); }
            catch (Exception ex) { _status.Text = ex.Message; }
        };
        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => Close();
        var settingsItem = new MenuItem { Header = "Filtering settings..." };
        settingsItem.Click += (_, _) => new SettingsWindow(_viewModel).ShowDialog(this);
        var aboutItem = new MenuItem { Header = "About ClearFrame" };
        aboutItem.Click += (_, _) => new AboutWindow().ShowDialog(this);
        var menu = new Menu
        {
            Items =
            {
                new MenuItem { Header = "File", Items = { openItem, exitItem } },
                new MenuItem { Header = "Settings", Items = { settingsItem } },
                new MenuItem { Header = "Help", Items = { aboutItem } },
            },
        };
        var root = new DockPanel();
        DockPanel.SetDock(menu, Dock.Top);
        root.Children.Add(menu);
        DockPanel.SetDock(bar, Dock.Bottom);
        DockPanel.SetDock(_seek, Dock.Bottom);
        DockPanel.SetDock(categories, Dock.Bottom);
        DockPanel.SetDock(_banner, Dock.Bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(_seek);
        root.Children.Add(categories);
        root.Children.Add(_banner);
        root.Children.Add(_status);
        _loading.Background = new SolidColorBrush(Color.Parse("#E60B0E12"));
        _loadingText.Foreground = Brushes.White; _loadingText.FontSize = 16;
        _loadingText.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        _loadingBar.Width = 420; _loadingBar.Height = 10;
        _loadingBar.Foreground = new SolidColorBrush(Color.Parse("#E50914"));
        _loading.Child = new StackPanel
        {
            Spacing = 14, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "ClearFrame", FontSize = 28, Foreground = Brushes.White,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center },
                _loadingText, _loadingBar,
                new TextBlock { Text = "Scanning protects you: playback starts after the first scanned minute.",
                    Foreground = Brushes.Gray, FontSize = 12,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center },
            },
        };
        var stage = new Grid();
        stage.Children.Add(_surface);
        stage.Children.Add(_loading);
        root.Children.Add(stage);
        _chrome = [menu, categories, _status, _banner];
        _controls = [bar, _seek];
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (WindowState == WindowState.FullScreen)
            {
                foreach (var control in _controls) control.IsVisible = false;
                Cursor = new Cursor(StandardCursorType.None);
            }
        };
        _pollTimer.Tick += (_, _) =>
        {
            if (WindowState != WindowState.FullScreen || !OperatingSystem.IsWindows())
                return;
            var escDown = (GetAsyncKeyState(0x1B) & 0x8000) != 0;
            if (escDown && !_escWasDown) ToggleFullscreen();
            _escWasDown = escDown;
            if (!GetCursorPos(out var point)) return;
            if (point.X == _lastCursor.X && point.Y == _lastCursor.Y) return;
            _lastCursor = (point.X, point.Y);
            foreach (var control in _controls)
            {
                control.IsVisible = true;
                control.Opacity = 1;
            }
            Cursor = Cursor.Default;
            _hideTimer.Stop();
            _hideTimer.Start();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && WindowState == WindowState.FullScreen)
                ToggleFullscreen();
            if (e.Key == Key.F) ToggleFullscreen();
            if (e.Key == Key.Space) playPause.RaiseEvent(
                new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        };
        Content = root;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var dropped = e.DataTransfer.TryGetFiles()?.FirstOrDefault();
            if (dropped is not null)
                try { await OpenPathAsync(dropped.Path.LocalPath).ConfigureAwait(true); }
                catch (Exception ex) { _status.Text = ex.Message; }
        });
        LoadState();
        foreach (var (box, toggle) in _categoryBoxes) box.IsChecked = toggle.Enabled;

        // Backend events arrive on native threads: marshal to the UI thread.
        _engine.PositionChanged += (_, position) =>
            Dispatcher.UIThread.Post(() =>
            {
                _viewModel.OnPosition(position);
                // Safe frontier: never play into unscanned territory.
                if (!_scanComplete && position.TotalSeconds >= _scannedUntilSeconds - 2)
                {
                    if (!_frontierPaused)
                    {
                        _frontierPaused = true;
                        _status.Text = "Paused at scan frontier - waiting for scan ahead...";
                        _ = _engine.PauseAsync(default);
                    }
                }
                else if (_frontierPaused && _scannedUntilSeconds > position.TotalSeconds + 30)
                {
                    _frontierPaused = false;
                    _ = _engine.PlayAsync(default);
                }
                var skip = _skipIntervals.FirstOrDefault(i =>
                    position >= i.Start && position < i.End);
                if (!_seekingPastSkip && skip is not null && skip.End > skip.Start)
                {
                    _seekingPastSkip = true;
                    var target = MediaTimestamp.FromSeconds(Math.Min(skip.End.TotalSeconds, FrontierLimit()));
                    _status.Text = $"Skipped filtered scene to {target}.";
                    _ = _engine.SeekAsync(target, default)
                        .ContinueWith(_ => _seekingPastSkip = false,
                            TaskScheduler.FromCurrentSynchronizationContext());
                }
                if (!_scrubbing && _durationSeconds > 0)
                    _seek.Value = position.TotalSeconds / _durationSeconds;
                _time.Text = $"{FormatTime(position.TotalSeconds)} / {FormatTime(_durationSeconds)}";
                if (_currentPath is not null && position.TotalSeconds > 5
                    && Math.Abs(position.TotalSeconds - _resume.GetValueOrDefault(_currentPath)) > 10)
                {
                    _resume[_currentPath] = position.TotalSeconds;
                    SaveState();
                }
            });
        _engine.PlaybackFailed += (_, error) =>
            Dispatcher.UIThread.Post(() => _status.Text = error.Message);
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.FrontierBannerVisible))
            {
                _banner.Text = _viewModel.FrontierBanner;
                _banner.IsVisible = _viewModel.FrontierBannerVisible;
            }
        };
        Closed += async (_, _) => await _engine.DisposeAsync().ConfigureAwait(true);
    }

    private Control[] _chrome = [];
    private Control[] _controls = [];
    private readonly Avalonia.Threading.DispatcherTimer _hideTimer = new()
    { Interval = TimeSpan.FromSeconds(3) };
    // The native mpv child window eats mouse/keyboard events, so Avalonia
    // PointerMoved/KeyDown never fire over the video. Poll the OS instead.
    private readonly Avalonia.Threading.DispatcherTimer _pollTimer = new()
    { Interval = TimeSpan.FromMilliseconds(150) };
    private (int X, int Y) _lastCursor;
    private bool _escWasDown;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
    private struct NativePoint { public int X; public int Y; }
    private void ToggleFullscreen()
    {
        var entering = WindowState != WindowState.FullScreen;
        WindowState = entering ? WindowState.FullScreen : WindowState.Normal;
        foreach (var control in _chrome) control.IsVisible = !entering && control != _banner;
        if (!entering) _banner.IsVisible = _viewModel.FrontierBannerVisible;
        foreach (var control in _controls) control.IsVisible = true;
        Cursor = Cursor.Default;
        if (entering)
        {
            _hideTimer.Stop(); _hideTimer.Start(); _pollTimer.Start();
        }
        else
        {
            _hideTimer.Stop(); _pollTimer.Stop();
            foreach (var control in _controls) control.Opacity = 1;
        }
    }

    private static string FormatTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture) : t.ToString(@"mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Button StyledButton(string content) => new()
    {
        Content = content,
        Padding = new Thickness(18, 8),
        FontSize = 14,
        Background = new SolidColorBrush(Color.Parse("#1F6FEB")),
        Foreground = Brushes.White,
        CornerRadius = new CornerRadius(6),
    };

    private async Task OpenFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter =
            [
                new Avalonia.Platform.Storage.FilePickerFileType("Video")
                {
                    Patterns = ["*.mp4", "*.mkv", "*.avi", "*.mov", "*.webm"],
                },
            ],
        }).ConfigureAwait(true);
        var file = files.Count > 0 ? files[0] : null;
        if (file is null) return;
        await OpenPathAsync(file.Path.LocalPath).ConfigureAwait(true);
    }

    private async Task OpenPathAsync(string path)
    {
        var generation = ++_openGeneration;
        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var scanToken = _scanCts.Token;
        _skipIntervals = [];
        _frontierPaused = false;
        var file = new FileInfo(path);
        _currentPath = path;
        _recent.Remove(path); _recent.Insert(0, path);
        _recent = _recent.Take(10).ToList(); SaveState();
        _viewModel.CurrentFileName = file.Name;
        _status.Text = $"Opening {file.Name} - scanning first minute, please wait...";
        _loading.IsVisible = true;
        _loadingBar.IsIndeterminate = true;
        _loadingText.Text = $"Opening {file.Name}...";
        ClearFrame.Media.Abstractions.MediaMetadata metadata;
        try
        {
            metadata = await new ClearFrame.Infrastructure.FfprobeMediaInspector()
                .ProbeAsync(path, default).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _loading.IsVisible = false;
            _status.Text = "Could not open this file: " + ex.Message;
            return;
        }
        _durationSeconds = metadata.Duration.TotalSeconds;
        _playing = true;
        var modelPath = FilteringScanner.FindModel();
        if (modelPath is not null)
        {
            var enabled = _viewModel.Categories.Where(c => c.Enabled)
                .Select(c => c.Category).ToHashSet();
            var scanner = await Task.Run(() => new FilteringScanner(modelPath)).ConfigureAwait(true);
            if (generation != _openGeneration) { scanner.Dispose(); return; }
            var kissState = !enabled.Contains(ClearFrame.Domain.ContentCategory.Kissing)
                ? ""
                : scanner.KissingDetectorActive
                    ? " Kissing detector: ON (SigLIP2)."
                    : " Kissing detector: OFF - proxy only, run scripts/get-kissing-model.ps1.";
            var firstWindow = new TaskCompletionSource();
            _scanComplete = false;
            _scannedUntilSeconds = 0;
            // Per-frame progress must not release playback early: the first
            // scanned minute (or the whole file, if shorter/cached) has to
            // finish first, so a scene at the very start is already a skip
            // interval before frame one plays. The loading bar therefore
            // measures that first minute, not the whole movie - a whole-file
            // percentage barely moves on a long film and looks stuck.
            var firstWindowSeconds = Math.Min(60, Math.Max(1, _durationSeconds));
            var firstWindowDone = false;
            var progress = new Progress<double>(p =>
            {
                if (generation != _openGeneration) return;
                _scannedUntilSeconds = p * _durationSeconds;
                // C1: resume check must run here too - while frontier-paused
                // mpv emits no position events, so this is the only heartbeat.
                if (_frontierPaused && (_scanComplete || _scannedUntilSeconds > _viewModel.Position.TotalSeconds + 30))
                {
                    _frontierPaused = false;
                    _ = _engine.PlayAsync(default);
                }
                if (p >= 1) _scanComplete = true;
                if (!firstWindowDone)
                {
                    var wait = Math.Min(1, _scannedUntilSeconds / firstWindowSeconds);
                    _loadingBar.IsIndeterminate = false;
                    _loadingBar.Value = wait;
                    _loadingText.Text = p >= 1
                        ? "Scan complete - playing"
                        : $"Scanning first minute... {wait:P0}";
                    _status.Text = (p >= 1
                        ? $"Scan complete: {_skipIntervals.Count} scene(s) will be skipped."
                        : $"Scanning first minute... {wait:P0} - playback starts when this finishes.")
                        + kissState + scanner.DialogueState;
                    if (p >= 1 || _scannedUntilSeconds >= firstWindowSeconds)
                    {
                        firstWindowDone = true;
                        firstWindow.TrySetResult();
                    }
                }
                else
                {
                    _status.Text = (p >= 1
                        ? $"Scan complete: {_skipIntervals.Count} scene(s) will be skipped."
                        : $"Playing. Scanning ahead... {p:P0}")
                        + kissState + scanner.DialogueState;
                }
            });
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await scanner.ScanAsync(
                        path, enabled, progress, scanToken,
                        intervals => { if (generation == _openGeneration) _skipIntervals = intervals; }).ConfigureAwait(false);
                    if (generation == _openGeneration) _skipIntervals = result;
                }
                catch (OperationCanceledException) { /* superseded by a newer file */ }
                catch (Exception ex)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (generation != _openGeneration) return;
                        _scanComplete = true; // fail open with a loud status, never deadlock
                        _frontierPaused = false;
                        _status.Text = "Scan failed - playing WITHOUT filtering: " + ex.Message;
                    });
                }
                finally { scanner.Dispose(); firstWindow.TrySetResult(); }
            });
            // Safe frontier: wait only for the first scanned minute (or the
            // whole file when cached), then play while scanning continues.
            await firstWindow.Task.ConfigureAwait(true);
            _loading.IsVisible = false;
        }
        else
        {
            _loading.IsVisible = false;
            _status.Text = "Filtering model not found - playing WITHOUT filtering.";
        }
        _engine.HostWindowId = _surface.Handle;
        await GuardAsync(() => _engine.OpenAsync(path, default)).ConfigureAwait(true);
        if (_resume.TryGetValue(path, out var resumeAt) && resumeAt > 10
            && resumeAt < _durationSeconds - 30)
        {
            await GuardAsync(() => _engine.SeekAsync(
                MediaTimestamp.FromSeconds(Math.Min(resumeAt, FrontierLimit())),
                default)).ConfigureAwait(true);
            _status.Text = $"Resumed at {FormatTime(resumeAt)}.";
        }
    }

    private void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(StatePath));
            if (doc.RootElement.TryGetProperty("resume", out var resume))
                foreach (var entry in resume.EnumerateObject())
                    _resume[entry.Name] = entry.Value.GetDouble();
            if (doc.RootElement.TryGetProperty("recent", out var recent))
                _recent = recent.EnumerateArray().Select(e => e.GetString()!).ToList();
            if (doc.RootElement.TryGetProperty("categories", out var categories))
            {
                var enabled = categories.EnumerateArray().Select(e => e.GetString()).ToHashSet();
                foreach (var toggle in _viewModel.Categories)
                    toggle.Enabled = enabled.Contains(toggle.Category.ToString());
            }
        }
        catch { /* state is convenience only */ }
    }

    private void SaveState()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, System.Text.Json.JsonSerializer.Serialize(new
            {
                resume = _resume,
                recent = _recent,
                categories = _viewModel.Categories.Where(c => c.Enabled)
                    .Select(c => c.Category.ToString()).ToArray(),
            }));
        }
        catch { /* never break playback for state */ }
    }

    private double FrontierLimit() =>
        _scanComplete ? _durationSeconds : Math.Max(0, _scannedUntilSeconds - 2);

    private async Task GuardAsync(Func<Task> action)
    {
        try { await action().ConfigureAwait(true); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _status.Text = ex.Message;
        }
    }
}


internal sealed class SettingsWindow : Window
{
    public SettingsWindow(MainViewModel viewModel)
    {
        Title = "Filtering settings";
        Width = 420; Height = 360;
        Background = new SolidColorBrush(Color.Parse("#14181D"));
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "Categories to skip", Foreground = Brushes.White,
            FontSize = 16, FontWeight = FontWeight.Bold,
        });
        foreach (var toggle in viewModel.Categories)
        {
            var check = new CheckBox
            {
                Content = toggle.Category.ToString(), IsChecked = toggle.Enabled,
                Foreground = Brushes.White,
            };
            check.IsCheckedChanged += (_, _) => toggle.Enabled = check.IsChecked == true;
            panel.Children.Add(check);
        }
        panel.Children.Add(new TextBlock
        {
            Text = "Changes apply to the next file you open (scan runs on open).",
            Foreground = new SolidColorBrush(Color.Parse("#F5B544")),
            TextWrapping = TextWrapping.Wrap,
        });
        var close = new Button { Content = "Close", Padding = new Thickness(18, 8) };
        close.Click += (_, _) => Close();
        panel.Children.Add(close);
        Content = panel;
    }
}

internal sealed class AboutWindow : Window
{
    public AboutWindow()
    {
        Title = "About ClearFrame";
        Width = 420; Height = 260;
        Background = new SolidColorBrush(Color.Parse("#0B0E12"));
        var link = new Button
        {
            Content = "https://makremjebali.com/",
            Foreground = new SolidColorBrush(Color.Parse("#4DA3FF")),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        };
        link.Click += (_, _) => System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("https://makremjebali.com/")
            { UseShellExecute = true });
        Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 10,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "ClearFrame", FontSize = 26, Foreground = Brushes.White,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center },
                new TextBlock { Text = "Local filtering video player", Foreground = Brushes.Gray,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center },
                new TextBlock { Text = "Developed by Makrem Jebali", FontSize = 16, Foreground = Brushes.White,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center },
                link,
            },
        };
    }
}
