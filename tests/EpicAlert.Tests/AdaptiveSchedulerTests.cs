using EpicAlert.Core.Models;
using EpicAlert.Core.Services;
using Xunit;

namespace EpicAlert.Tests;

public sealed class AdaptiveSchedulerTests
{
    private static readonly DateTimeOffset NowUtc = DateTimeOffset.Parse("2026-12-24T13:00:00Z");
    private static readonly AppSettings DefaultSettings = new();

    private static FreeGameOffer MakeOffer(
        string id,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        bool isMystery = false) => new(
        id,
        "ns",
        isMystery ? "Mystery Game" : $"Game {id}",
        "",
        "BASE_GAME",
        $"https://store.epicgames.com/en-US/p/{id}",
        $"com.epicgames.launcher://store/p/{id}",
        null,
        "$19.99",
        startUtc,
        endUtc,
        isMystery);

    [Fact]
    public void ComputeNextCheck_WeeklyWindowFarAway_UsesNormalMode()
    {
        var snapshot = new EpicCatalogSnapshot(
            [MakeOffer("weekly", NowUtc.AddHours(-20), NowUtc.AddDays(6))],
            [],
            NowUtc);

        var decision = AdaptiveScheduler.ComputeNextCheck(NowUtc, snapshot, 0, 0, DefaultSettings);

        Assert.False(decision.IsRapidMode);
        Assert.Equal(TimeSpan.FromMinutes(30), decision.Delay);
    }

    [Fact]
    public void ComputeNextCheck_TransitionImminent_WakesAfterGracePeriod()
    {
        var endUtc = NowUtc.AddMinutes(8);
        var snapshot = new EpicCatalogSnapshot(
            [MakeOffer("weekly", NowUtc.AddDays(-7), endUtc)],
            [],
            NowUtc);

        var decision = AdaptiveScheduler.ComputeNextCheck(NowUtc, snapshot, 0, 0, DefaultSettings);

        Assert.True(decision.IsRapidMode);
        Assert.Equal(TimeSpan.FromMinutes(10), decision.Delay);
        Assert.Equal(endUtc.AddMinutes(2), decision.NextCheckUtc);
    }

    [Fact]
    public void ComputeNextCheck_DailyHolidayGiveaway_EntersRapidMode()
    {
        var snapshot = new EpicCatalogSnapshot(
            [MakeOffer("holiday", NowUtc.AddHours(-1), NowUtc.AddHours(23))],
            [],
            NowUtc);

        var decision = AdaptiveScheduler.ComputeNextCheck(NowUtc, snapshot, 0, 0, DefaultSettings);

        Assert.True(decision.IsRapidMode);
        Assert.Equal(TimeSpan.FromMinutes(10), decision.Delay);
    }

    [Fact]
    public void ComputeNextCheck_MultiHourFlashSpecial_WakesAtEndPlusGrace()
    {
        var endUtc = NowUtc.AddMinutes(5);
        var snapshot = new EpicCatalogSnapshot(
            [MakeOffer("flash", NowUtc.AddHours(-4), endUtc)],
            [],
            NowUtc);

        var decision = AdaptiveScheduler.ComputeNextCheck(NowUtc, snapshot, 0, 0, DefaultSettings);

        Assert.True(decision.IsRapidMode);
        Assert.Equal(TimeSpan.FromMinutes(7), decision.Delay);
    }

    [Fact]
    public void ComputeNextCheck_ActiveMysteryPlaceholder_UsesShortRetryCadence()
    {
        var snapshot = new EpicCatalogSnapshot(
            [MakeOffer("mystery", NowUtc.AddMinutes(-1), NowUtc.AddHours(24), isMystery: true)],
            [],
            NowUtc);

        var first = AdaptiveScheduler.ComputeNextCheck(NowUtc, snapshot, 0, 0, DefaultSettings);
        var second = AdaptiveScheduler.ComputeNextCheck(NowUtc, snapshot, 0, 1, DefaultSettings);
        var third = AdaptiveScheduler.ComputeNextCheck(NowUtc, snapshot, 0, 2, DefaultSettings);

        Assert.True(first.IsRapidMode);
        Assert.Equal(TimeSpan.FromMinutes(2), first.Delay);
        Assert.Equal(TimeSpan.FromMinutes(3), second.Delay);
        Assert.Equal(TimeSpan.FromMinutes(5), third.Delay);
    }

    [Fact]
    public void ComputeNextCheck_ConsecutiveFailures_AppliesExponentialBackoff()
    {
        var expected = new[] { 1, 2, 5, 15, 30, 30 };

        for (var i = 0; i < expected.Length; i++)
        {
            var decision = AdaptiveScheduler.ComputeNextCheck(NowUtc, null, i + 1, 0, DefaultSettings);
            Assert.True(decision.IsRapidMode);
            Assert.Equal(TimeSpan.FromMinutes(expected[i]), decision.Delay);
        }
    }
}
