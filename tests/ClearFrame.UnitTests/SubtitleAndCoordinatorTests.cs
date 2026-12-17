using ClearFrame.Analysis;
using ClearFrame.Application;
using ClearFrame.Domain;
using ClearFrame.Media.Abstractions;
using Xunit;

namespace ClearFrame.UnitTests;

public class SubtitleTests
{
    [Fact]
    public void Srt_ParsesCues_SkipsMalformed_KeepsArabicText()
    {
        const string srt = "1\n00:00:01,000 --> 00:00:03,500\n\u0645\u0631\u062d\u0628\u0627\n\n" +
                           "2\nnot a timing line\nbroken\n\n" +
                           "3\n00:01:00,000 --> 00:01:02,000\n<i>Hello</i> world\n";
        var result = SubtitleParser.ParseSrt(srt);
        Assert.Equal(2, result.Cues.Count);
        Assert.Equal(1, result.SkippedBlocks);
        Assert.Equal(1_000_000, result.Cues[0].Interval.Start.Microseconds);
        Assert.Equal("Hello world", result.Cues[1].Text);
    }

    [Fact]
    public void Vtt_ParsesCuesWithSettings()
    {
        const string vtt = "WEBVTT\n\n00:01.000 --> 00:04.000 align:start\nBonjour\n";
        var result = SubtitleParser.ParseVtt(vtt);
        Assert.Single(result.Cues);
        Assert.Equal(4_000_000, result.Cues[0].Interval.End.Microseconds);
    }

    [Fact]
    public void Ass_ParsesDialogue_TextMayContainCommas_TagsStripped()
    {
        const string ass = "[Events]\nFormat: Layer, Start, End, Style, Text\n" +
                           "Dialogue: 0,0:00:05.00,0:00:07.50,Default,{\\an8}Hello, world\n";
        var result = SubtitleParser.ParseAss(ass);
        Assert.Single(result.Cues);
        Assert.Equal("Hello, world", result.Cues[0].Text);
        Assert.Equal(7_500_000, result.Cues[0].Interval.End.Microseconds);
    }

    [Fact]
    public void ImageBasedFormat_IsRejectedNotSilentlyIgnored() =>
        Assert.Throws<NotSupportedException>(() => SubtitleParser.Parse("", "sup"));
}

public sealed class FakeEngine : IPlaybackEngine
{
    public PlaybackCapabilities Capabilities { get; } =
        new(true, true, true, true, true, false, false, "Fake", "0");
    public List<MediaTimestamp> Seeks { get; } = [];
    public bool FailNextSeek { get; set; }
    public IReadOnlyList<MediaTrack> Tracks { get; } = [];
    public int Pauses { get; private set; }
    public event EventHandler<MediaTimestamp>? PositionChanged { add { } remove { } }
    public event EventHandler<PlaybackError>? PlaybackFailed { add { } remove { } }
    public event EventHandler? Ended { add { } remove { } }
    public Task OpenAsync(string path, CancellationToken ct) => Task.CompletedTask;
    public Task PlayAsync(CancellationToken ct) => Task.CompletedTask;
    public Task PauseAsync(CancellationToken ct) { Pauses++; return Task.CompletedTask; }
    public Task SeekAsync(MediaTimestamp position, CancellationToken ct)
    {
        if (FailNextSeek) { FailNextSeek = false; throw new InvalidOperationException("seek failed (injected)"); }
        Seeks.Add(position); return Task.CompletedTask;
    }
    public Task SetVolumeAsync(float volume01, CancellationToken ct) => Task.CompletedTask;
    public Task SetAudioTrackAsync(string? trackId, CancellationToken ct) => Task.CompletedTask;
    public Task SetSubtitleTrackAsync(string? trackId, CancellationToken ct) => Task.CompletedTask;
    public Task SetVideoVisibilityAsync(bool visible, CancellationToken ct) => Task.CompletedTask;
    public Task SetMutedAsync(bool muted, CancellationToken ct) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public class CoordinatorTests
{
    private static MediaTimestamp S(double s) => MediaTimestamp.FromSeconds(s);

    [Fact]
    public async Task Skip_SeeksOnce_StalePositionEchoDoesNotLoop()
    {
        var engine = new FakeEngine();
        await using var coordinator = new PlaybackCoordinator(engine);
        var events = new[] { new DetectedEvent("e1", ContentCategory.Sex, new(S(10), S(20)), 0.99,
            new HashSet<EvidenceModality> { EvidenceModality.Video }, ReviewState.Confirmed, "m", "1") };
        var first = await coordinator.OnPositionAsync(S(11), events, FilterProfile.Family(), S(600), S(600), TestContext.Current.CancellationToken);
        var echo = await coordinator.OnPositionAsync(S(11), events, FilterProfile.Family(), S(600), S(600), TestContext.Current.CancellationToken);
        Assert.Equal(PlaybackActionKind.SkipTo, first.Kind);
        Assert.Equal(PlaybackActionKind.Continue, echo.Kind);
        Assert.Single(engine.Seeks);
        Assert.Equal(S(20.5), engine.Seeks[0]);
    }

    [Fact]
    public async Task Frontier_PausesEngine()
    {
        var engine = new FakeEngine();
        await using var coordinator = new PlaybackCoordinator(engine);
        var action = await coordinator.OnPositionAsync(S(300), [], FilterProfile.Family(), S(600), S(300), TestContext.Current.CancellationToken);
        Assert.Equal(PlaybackActionKind.PauseAtFrontier, action.Kind);
        Assert.Equal(1, engine.Pauses);
    }
}
