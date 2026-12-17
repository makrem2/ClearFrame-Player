using ClearFrame.Domain;
using ClearFrame.Presentation;
using Xunit;

namespace ClearFrame.UnitTests;

public class Phase4Tests
{
    [Fact]
    public void Profile_ReflectsCategoryToggles()
    {
        var vm = new MainViewModel();
        Assert.Equal(5, vm.Profile.EnabledCategories.Count);
        vm.Categories.First(c => c.Category == ContentCategory.Kissing).Enabled = false;
        Assert.Equal(4, vm.Profile.EnabledCategories.Count);
        Assert.DoesNotContain(ContentCategory.Kissing, vm.Profile.EnabledCategories);
    }

    [Fact]
    public void Profile_AllCategoriesOff_IsInvalid()
    {
        var vm = new MainViewModel();
        foreach (var toggle in vm.Categories) toggle.Enabled = false;
        Assert.False(vm.ProfileValid);
    }

    [Fact]
    public void Override_RequiresWarningStep_ConfirmWithoutRequestDoesNothing()
    {
        var vm = new MainViewModel();
        var confirmed = 0;
        vm.OverrideConfirmed += (_, _) => confirmed++;
        vm.ConfirmOverride(); // no warning shown: must not bypass
        Assert.Equal(0, confirmed);
        vm.RequestOverride();
        Assert.True(vm.OverrideWarningVisible);
        vm.ConfirmOverride();
        Assert.Equal(1, confirmed);
        Assert.False(vm.OverrideWarningVisible);
    }

    [Fact]
    public void ReviewQueue_OnlyUncertain_DecisionRemovesAndRaises()
    {
        var vm = new MainViewModel();
        DetectedEvent Ev(string id, ReviewState state) => new(id, ContentCategory.Nudity,
            new(MediaTimestamp.FromSeconds(1), MediaTimestamp.FromSeconds(2)), 0.6,
            new HashSet<EvidenceModality> { EvidenceModality.Video }, state, "m", "1");
        vm.LoadReviewQueue([Ev("a", ReviewState.ReviewRequired), Ev("b", ReviewState.Confirmed)]);
        Assert.Single(vm.ReviewQueue);
        (string, ReviewState)? decided = null;
        vm.ReviewDecided += (_, e) => decided = e;
        vm.DecideReview("a", ReviewState.UserSkipped);
        Assert.Empty(vm.ReviewQueue);
        Assert.Equal(("a", ReviewState.UserSkipped), decided);
    }

    [Theory]
    [InlineData("en", false)]
    [InlineData("fr", false)]
    [InlineData("ar", true)]
    [InlineData("de", false)] // falls back to English strings
    public void Localization_RtlAndFallback(string language, bool rtl)
    {
        Assert.Equal(rtl, Strings.IsRtl(language));
        Assert.NotEqual("frontier.paused", Strings.Get(language, "frontier.paused"));
    }

    [Fact]
    public async Task AsyncRelayCommand_NoReentry_ErrorsSurfaced()
    {
        var runs = 0;
        Exception? error = null;
        var command = new AsyncRelayCommand(async () =>
        {
            runs++;
            await Task.Delay(50);
            throw new InvalidOperationException("boom");
        }, ex => error = ex);
        command.Execute(null);
        command.Execute(null); // re-entry while running: ignored
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(1, runs);
        Assert.IsType<InvalidOperationException>(error);
    }
}
