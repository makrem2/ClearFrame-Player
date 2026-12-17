using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using ClearFrame.Domain;

namespace ClearFrame.Presentation;

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Async command that cannot re-enter while running and surfaces
/// failures through a callback instead of async-void crashes.</summary>
public sealed class AsyncRelayCommand(Func<Task> execute, Action<Exception> onError) : ICommand
{
    private bool _running;
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !_running;
    public async void Execute(object? parameter)
    {
        if (_running) return;
        _running = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await execute().ConfigureAwait(true); }
        catch (Exception ex) { onError(ex); }
        finally
        {
            _running = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

public sealed class CategoryToggle(ContentCategory category, bool enabled) : ViewModelBase
{
    private bool _enabled = enabled;
    public ContentCategory Category { get; } = category;
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
}

public sealed record ReviewItem(string EventId, ContentCategory Category,
    MediaTimestamp Start, MediaTimestamp End, double Confidence);

/// <summary>
/// Main window view model: profile editing, scan/frontier status, review queue,
/// playback state. No Avalonia types here, so it is unit-testable headless.
/// The view marshals backend position events to the UI thread before calling
/// OnPosition; the view model itself is UI-thread affine by contract.
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private string _statusText = "";
    private string _frontierBanner = "";
    private bool _frontierBannerVisible;
    private bool _overrideWarningVisible;
    private MediaTimestamp _position;
    private MediaTimestamp _duration;
    private string? _currentFileName;

    public MainViewModel()
    {
        Categories = Enum.GetValues<ContentCategory>()
            .Select(c => new CategoryToggle(c, enabled: true)).ToList();
        foreach (var toggle in Categories)
            toggle.PropertyChanged += (_, _) =>
            {
                Raise(nameof(Profile));
                Raise(nameof(ProfileValid));
            };
    }

    public IReadOnlyList<CategoryToggle> Categories { get; }
    public List<ReviewItem> ReviewQueue { get; } = [];
    public event EventHandler<(string EventId, ReviewState Decision)>? ReviewDecided;
    public event EventHandler? OverrideConfirmed;

    public FilterProfile Profile => new("custom", "Custom",
        Categories.Where(c => c.Enabled).Select(c => c.Category).ToHashSet());
    /// <summary>All categories off is not a valid profile; the UI must block
    /// scanning instead of letting validation throw deep in the pipeline.</summary>
    public bool ProfileValid => Categories.Any(c => c.Enabled);

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string FrontierBanner { get => _frontierBanner; private set => Set(ref _frontierBanner, value); }
    public bool FrontierBannerVisible { get => _frontierBannerVisible; private set => Set(ref _frontierBannerVisible, value); }
    public bool OverrideWarningVisible { get => _overrideWarningVisible; private set => Set(ref _overrideWarningVisible, value); }
    public MediaTimestamp Position { get => _position; private set => Set(ref _position, value); }
    public MediaTimestamp Duration { get => _duration; set => Set(ref _duration, value); }
    public string? CurrentFileName { get => _currentFileName; set => Set(ref _currentFileName, value); }
    public double ProgressFraction => Duration.Microseconds == 0
        ? 0 : Math.Clamp((double)Position.Microseconds / Duration.Microseconds, 0, 1);

    public void OnPosition(MediaTimestamp position)
    {
        Position = position;
        Raise(nameof(ProgressFraction));
    }

    public void OnFrontierPaused(string reason)
    {
        FrontierBanner = reason;
        FrontierBannerVisible = true;
    }
    public void OnFrontierCleared() => FrontierBannerVisible = false;

    /// <summary>Override requires an explicit warning step; confirming is a
    /// separate action so a stray click on the banner cannot bypass protection.</summary>
    public void RequestOverride() => OverrideWarningVisible = true;
    public void CancelOverride() => OverrideWarningVisible = false;
    public void ConfirmOverride()
    {
        if (!OverrideWarningVisible) return;
        OverrideWarningVisible = false;
        FrontierBannerVisible = false;
        OverrideConfirmed?.Invoke(this, EventArgs.Empty);
    }

    public void LoadReviewQueue(IEnumerable<DetectedEvent> events)
    {
        ReviewQueue.Clear();
        ReviewQueue.AddRange(events
            .Where(e => e.ReviewState is ReviewState.ReviewRequired or ReviewState.Deferred)
            .OrderBy(e => e.Interval.Start)
            .Select(e => new ReviewItem(e.Id, e.Category, e.Interval.Start, e.Interval.End, e.Confidence)));
        Raise(nameof(ReviewQueue));
    }

    public void DecideReview(string eventId, ReviewState decision)
    {
        var item = ReviewQueue.FirstOrDefault(r => r.EventId == eventId);
        if (item is null) return;
        ReviewQueue.Remove(item);
        Raise(nameof(ReviewQueue));
        ReviewDecided?.Invoke(this, (eventId, decision));
    }
}

/// <summary>Initial UI strings (en/fr/ar). Arabic is RTL; the view sets
/// FlowDirection from IsRtl. Full resource-file localization is Phase 5 polish;
/// keys are stable so translators can take over.</summary>
public static class Strings
{
    private static readonly Dictionary<string, Dictionary<string, string>> Table = new()
    {
        ["en"] = new()
        {
            ["app.title"] = "ClearFrame",
            ["player.open"] = "Open file",
            ["player.play"] = "Play", ["player.pause"] = "Pause",
            ["frontier.paused"] = "Paused: analysis is still running ahead of playback.",
            ["frontier.override"] = "Play past this point once",
            ["frontier.warning"] = "Content beyond this point has not been analyzed. Continue once?",
            ["review.title"] = "Needs review",
            ["model.missing"] = "No analysis model is installed yet. Playback filtering is unavailable.",
        },
        ["fr"] = new()
        {
            ["app.title"] = "ClearFrame",
            ["player.open"] = "Ouvrir un fichier",
            ["player.play"] = "Lecture", ["player.pause"] = "Pause",
            ["frontier.paused"] = "En pause : l'analyse continue devant la lecture.",
            ["frontier.override"] = "Lire au-delà une fois",
            ["frontier.warning"] = "Le contenu au-delà n'a pas été analysé. Continuer une fois ?",
            ["review.title"] = "À vérifier",
            ["model.missing"] = "Aucun modèle d'analyse installé. Le filtrage est indisponible.",
        },
        ["ar"] = new()
        {
            ["app.title"] = "ClearFrame",
            ["player.open"] = "فتح ملف",
            ["player.play"] = "تشغيل", ["player.pause"] = "إيقاف مؤقت",
            ["frontier.paused"] = "متوقف: التحليل ما زال يعمل أمام موضع التشغيل.",
            ["frontier.override"] = "التشغيل بعد هذه النقطة مرة واحدة",
            ["frontier.warning"] = "المحتوى بعد هذه النقطة لم يتم تحليله. المتابعة مرة واحدة؟",
            ["review.title"] = "يحتاج إلى مراجعة",
            ["model.missing"] = "لا يوجد نموذج تحليل مثبت بعد. الفلترة غير متاحة.",
        },
    };

    public static bool IsRtl(string language) => language == "ar";
    public static string Get(string language, string key) =>
        Table.TryGetValue(language, out var table) && table.TryGetValue(key, out var value)
            ? value
            : Table["en"].TryGetValue(key, out var fallback) ? fallback : key;
}
