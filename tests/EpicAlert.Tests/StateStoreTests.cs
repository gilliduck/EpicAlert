using EpicAlert.Core.Models;
using EpicAlert.Core.Services;
using Xunit;

namespace EpicAlert.Tests;

public sealed class StateStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly StateStore _store;

    public StateStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"EpicAlertTests_{Guid.NewGuid():N}");
        _store = new StateStore(_tempDir);
    }

    [Fact]
    public void DeduplicatesNotifiedOffersAcrossReload_AndRenotifiesNewStartDate()
    {
        var start1 = DateTimeOffset.Parse("2026-12-24T16:00:00Z");
        var offer1 = MakeOffer("game-1", start1, start1.AddDays(1));
        var snapshot1 = new EpicCatalogSnapshot([offer1], [], start1);

        var state = _store.LoadState();
        var firstBatch = StateStore.GetUnnotifiedActiveOffers(snapshot1, state);
        Assert.Single(firstBatch);

        StateStore.MarkNotified(state, firstBatch, start1);
        _store.SaveState(state);

        // Reload from disk and verify duplicate is suppressed.
        var reloaded = _store.LoadState();
        Assert.Empty(StateStore.GetUnnotifiedActiveOffers(snapshot1, reloaded));

        // Same offer ID returning in a later giveaway window MUST notify again.
        var start2 = start1.AddMonths(3);
        var repeatOffer = MakeOffer("game-1", start2, start2.AddDays(7));
        var snapshot2 = new EpicCatalogSnapshot([repeatOffer], [], start2);

        var repeatBatch = StateStore.GetUnnotifiedActiveOffers(snapshot2, reloaded);
        Assert.Single(repeatBatch);
    }

    [Fact]
    public void GetUnnotifiedActiveOffers_SkipsMysteryPlaceholders()
    {
        var now = DateTimeOffset.Parse("2026-12-24T16:00:00Z");
        var mystery = MakeOffer("m1", now, now.AddHours(24), isMystery: true);
        var real = MakeOffer("r1", now, now.AddHours(24), isMystery: false);
        var snapshot = new EpicCatalogSnapshot([mystery, real], [], now);

        var state = new AppState();
        var unnotified = StateStore.GetUnnotifiedActiveOffers(snapshot, state);

        var only = Assert.Single(unnotified);
        Assert.Equal("r1", only.Id);
    }

    [Fact]
    public void PruneExpiredEntries_RemovesEntriesOlderThan180Days()
    {
        var now = DateTimeOffset.Parse("2026-12-24T16:00:00Z");
        var state = new AppState
        {
            NotifiedOffers =
            {
                ["old::2026-01-01T00:00:00.0000000+00:00"] = now.AddDays(-181),
                ["recent::2026-12-01T00:00:00.0000000+00:00"] = now.AddDays(-23)
            }
        };

        var removed = StateStore.PruneExpiredEntries(state, now);

        Assert.Equal(1, removed);
        Assert.Single(state.NotifiedOffers);
        Assert.True(state.NotifiedOffers.ContainsKey("recent::2026-12-01T00:00:00.0000000+00:00"));
    }

    [Fact]
    public void Settings_SaveAndLoadRoundTrip_AndRegionResolution()
    {
        var custom = new AppSettings
        {
            Country = "NL",
            Locale = "en-GB",
            NormalPollMinutes = 45,
            RapidPollMinutes = 5,
            RolloverGraceMinutes = 3,
            NotifyOnFirstRun = false
        };

        _store.SaveSettings(custom);
        var loaded = _store.LoadSettings();

        Assert.Equal("NL", loaded.Country);
        Assert.Equal("en-GB", loaded.Locale);
        Assert.Equal(45, loaded.NormalPollMinutes);
        Assert.Equal(5, loaded.RapidPollMinutes);
        Assert.Equal(3, loaded.RolloverGraceMinutes);
        Assert.False(loaded.NotifyOnFirstRun);

        var (country, locale) = EpicStoreClient.ResolveRegionAndLocale(loaded);
        Assert.Equal("NL", country);
        Assert.Equal("en-GB", locale);

        var (autoCountry, autoLocale) = EpicStoreClient.ResolveRegionAndLocale(new AppSettings());
        Assert.Equal(2, autoCountry.Length);
        Assert.False(string.IsNullOrWhiteSpace(autoLocale));
    }

    private static FreeGameOffer MakeOffer(string id, DateTimeOffset start, DateTimeOffset end, bool isMystery = false) => new(
        id,
        "ns",
        isMystery ? "Mystery Game" : id,
        "",
        "BASE_GAME",
        $"https://store.epicgames.com/en-US/p/{id}",
        $"com.epicgames.launcher://store/p/{id}",
        null,
        "$29.99",
        start,
        end,
        isMystery);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup errors.
        }
    }
}
