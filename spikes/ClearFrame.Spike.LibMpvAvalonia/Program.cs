using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;

// Phase 0 spike (compile-verified here; native libmpv is NOT present in this VM and
// GUI playback was NOT run). It deliberately uses a minimal hand-written P/Invoke
// surface instead of an unaudited community binding, to measure the real ownership
// cost of the libmpv route: client API + render API + native binary distribution.
// The OpenGL control is the intended render-API host; wiring mpv_render_context
// into it is the first Windows-spike task, not claimed as done here.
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

internal sealed partial class MpvClient : IDisposable
{
    private IntPtr _handle;
    public bool NativeAvailable { get; private set; }
    public string? LoadError { get; private set; }

    public bool TryInitialize()
    {
        try
        {
            _handle = mpv_create();
            if (_handle == IntPtr.Zero) { LoadError = "mpv_create returned null."; return false; }
            var rc = mpv_initialize(_handle);
            if (rc < 0) { LoadError = $"mpv_initialize failed ({rc})."; return false; }
            NativeAvailable = true; return true;
        }
        catch (DllNotFoundException ex) { LoadError = $"libmpv not found: {ex.Message}"; return false; }
        catch (EntryPointNotFoundException ex) { LoadError = $"libmpv ABI mismatch: {ex.Message}"; return false; }
    }

    public int Command(params string[] args)
    {
        // Calling into native code with a null/destroyed handle crashes the process;
        // a missing libmpv must stay a status message, never a segfault.
        if (!NativeAvailable || _handle == IntPtr.Zero) return -1;
        var pointers = new IntPtr[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++) pointers[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            pointers[^1] = IntPtr.Zero;
            return mpv_command(_handle, pointers);
        }
        finally { foreach (var p in pointers) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            mpv_terminate_destroy(_handle);
            _handle = IntPtr.Zero;
            NativeAvailable = false;
        }
    }

    [LibraryImport("mpv", EntryPoint = "mpv_create")]
    private static partial IntPtr mpv_create();
    [LibraryImport("mpv", EntryPoint = "mpv_initialize")]
    private static partial int mpv_initialize(IntPtr handle);
    [LibraryImport("mpv", EntryPoint = "mpv_command")]
    private static partial int mpv_command(IntPtr handle, IntPtr[] args);
    [LibraryImport("mpv", EntryPoint = "mpv_terminate_destroy")]
    private static partial void mpv_terminate_destroy(IntPtr handle);
}

internal sealed class MpvSurface : OpenGlControlBase
{
    // Render-API host placeholder: OnOpenGlRender is where mpv_render_context_render
    // will draw into Avalonia's framebuffer once native libmpv is available to test.
    protected override void OnOpenGlRender(GlInterface gl, int fb) { }
}

internal sealed class SpikeWindow : Window
{
    private readonly MpvClient _mpv = new();
    public SpikeWindow(string? path)
    {
        Title = "ClearFrame spike - libmpv + Avalonia 12";
        Width = 960; Height = 600;
        var status = new TextBlock();
        var ok = _mpv.TryInitialize();
        status.Text = ok
            ? "libmpv initialized. Render-API wiring is the next spike step."
            : $"libmpv unavailable (expected without a native build): {_mpv.LoadError}";
        var play = new Button { Content = "Load + play" };
        play.Click += (_, _) =>
        {
            if (ok && path is not null) status.Text = $"loadfile rc={_mpv.Command("loadfile", Path.GetFullPath(path))}";
        };
        var root = new DockPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { play } };
        DockPanel.SetDock(bar, Dock.Bottom); DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(bar); root.Children.Add(status); root.Children.Add(new MpvSurface());
        Content = root;
        Closed += (_, _) => _mpv.Dispose();
    }
}
