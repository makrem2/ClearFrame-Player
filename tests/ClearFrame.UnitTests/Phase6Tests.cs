using ClearFrame.AI;
using ClearFrame.Analysis;
using ClearFrame.Domain;
using ClearFrame.Infrastructure;
using Xunit;

namespace ClearFrame.UnitTests;

public class Phase6Tests
{
    private static MediaTimestamp S(double s) => MediaTimestamp.FromSeconds(s);
    private static DetectedEvent Ev(double a, double b, ReviewState r = ReviewState.Confirmed,
        ContentCategory c = ContentCategory.Nudity) => new(
        $"{c}-{a}", c, new(S(a), S(b)), 0.9,
        new HashSet<EvidenceModality> { EvidenceModality.Video }, r, "m", "1");

    [Fact]
    public void MergeAcrossWindows_JoinsBoundarySplit_KeepsReview()
    {
        var merged = EventFusion.MergeAcrossWindows(
            [Ev(55, 60), Ev(60, 75, ReviewState.ReviewRequired), Ev(200, 210)]);
        Assert.Equal(2, merged.Count);
        Assert.Equal(S(75), merged[0].Interval.End);
        Assert.Equal(ReviewState.ReviewRequired, merged[0].ReviewState);
    }

    [Fact]
    public void PickSubtitleStream_PrefersArabic_SkipsImageCodecs()
    {
        var streams = new List<(int, string?, string?)>
        {
            (2, "hdmv_pgs_subtitle", "ara"), (3, "subrip", "eng"), (4, "ass", "ara"),
        };
        Assert.Equal(4, FfmpegSubtitleTrackExtractor.PickSubtitleStream(streams, ["ar", "en", "fr"]));
        Assert.Equal(3, FfmpegSubtitleTrackExtractor.PickSubtitleStream(streams, ["fr", "en"]));
        Assert.Null(FfmpegSubtitleTrackExtractor.PickSubtitleStream(
            [(2, "dvd_subtitle", "eng")], ["en"]));
    }

    private sealed class FakeTranscriber(string text) : ITranscriber
    {
        public string ModelId => "fake-asr"; public string ModelVersion => "1";
        public Task<string> TranscribeAsync(AudioSegment segment, string? language, CancellationToken ct) =>
            Task.FromResult(text);
    }
    private sealed class FakeText(double score) : ISubtitleDialogueClassifier
    {
        public string ModelId => "fake-text"; public string ModelVersion => "1";
        public Task<double> ScoreSexualDialogueAsync(string cueText, string? language, CancellationToken ct) =>
            Task.FromResult(score);
    }

    [Fact]
    public async Task TranscribingClassifier_SilenceZero_SpeechScored()
    {
        var segment = new AudioSegment(S(0), S(5), new byte[160000]);
        var silent = new TranscribingDialogueClassifier(new FakeTranscriber("  "), new FakeText(0.99));
        Assert.Equal(0.0, await silent.ScoreSexualDialogueAsync(segment, TestContext.Current.CancellationToken));
        var speech = new TranscribingDialogueClassifier(new FakeTranscriber("hello"), new FakeText(0.7));
        Assert.Equal(0.7, await speech.ScoreSexualDialogueAsync(segment, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void WhisperJson_ParsesSegments_RejectsGarbage()
    {
        Assert.Equal("hello world", WhisperTranscriber.ParseWhisperJson(
            """{"transcription":[{"text":" hello "},{"text":"world"}]}"""));
        Assert.Throws<InvalidOperationException>(() => WhisperTranscriber.ParseWhisperJson("{}"));
    }

    [Fact]
    public async Task Whisper_MissingBinary_TypedFailureNotClean()
    {
        var whisper = new WhisperTranscriber("/nonexistent/whisper-cli", "/nonexistent/model.bin");
        await Assert.ThrowsAsync<InvalidOperationException>(() => whisper.TranscribeAsync(
            new AudioSegment(S(0), S(5), new byte[10]), "ar", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void SidecarSubtitles_PrefersArabic_ThenEnglish_IgnoresOtherMovies()
    {
        var picked = SidecarSubtitles.Pick("/movies/film.mkv",
        [
            "/movies/film.en.srt", "/movies/film.ar.srt", "/movies/other.ar.srt",
            "/movies/film.jpg", "/movies/film2.ar.srt",
        ]);
        Assert.Equal("/movies/film.ar.srt", picked);
        Assert.Equal("/movies/film.srt", SidecarSubtitles.Pick("/movies/film.mkv",
            ["/movies/film.de.srt", "/movies/film.srt"]));
        Assert.Null(SidecarSubtitles.Pick("/movies/film.mkv", ["/movies/other.srt"]));
    }

    [Fact]
    public void SubtitleDecoder_Cp1256Arabic_DecodesAsArabic()
    {
        // "علاقة جنسية" repeated in Windows-1256 bytes, as in real Arabic .srt files.
        var phrase = new byte[]
        {
            0xDA, 0xE1, 0xC7, 0xDE, 0xC9, 0x20, 0xCC, 0xE4, 0xD3, 0xED, 0xC9, 0x0A,
        };
        var bytes = Enumerable.Repeat(phrase, 8).SelectMany(b => b).ToArray();
        var decoded = SubtitleTextDecoder.Decode(bytes);
        Assert.Contains("علاقة", decoded);
        Assert.Contains("جنسية", decoded);
    }

    [Fact]
    public async Task Lexicon_ExplicitLinesFlag_CleanLinesDoNot()
    {
        var classifier = new LexiconDialogueClassifier();
        var ct = TestContext.Current.CancellationToken;
        Assert.True(await classifier.ScoreSexualDialogueAsync(
            "علاقة جنسية", "ar", ct) >= 0.6);
        Assert.True(await classifier.ScoreSexualDialogueAsync(
            "C'est érotique", "fr", ct) >= 0.6);
        Assert.True(await classifier.ScoreSexualDialogueAsync(
            "fuck off", "en", ct) >= 0.6);
        Assert.Equal(0, await classifier.ScoreSexualDialogueAsync(
            "a romantic dinner in Sussex", "en", ct));
        Assert.Equal(0, await classifier.ScoreSexualDialogueAsync(
            "un baiser, putain de merde", "fr", ct));
        Assert.Equal(0, await classifier.ScoreSexualDialogueAsync(
            "أحبك كثيرا", "ar", ct));
    }
}
