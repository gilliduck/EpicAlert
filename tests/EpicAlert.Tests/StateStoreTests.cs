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
            NotifyOnFirstRun = false,
            DeferDuringFullscreen = false,
            DismissOnClaim = false,
            DefaultSnoozeMinutes = 240
        };

        _store.SaveSettings(custom);
        var loaded = _store.LoadSettings();

        Assert.Equal("NL", loaded.Country);
        Assert.Equal("en-GB", loaded.Locale);
        Assert.Equal(45, loaded.NormalPollMinutes);
        Assert.Equal(5, loaded.RapidPollMinutes);
        Assert.Equal(3, loaded.RolloverGraceMinutes);
        Assert.False(loaded.NotifyOnFirstRun);
        Assert.False(loaded.DeferDuringFullscreen);
        Assert.False(loaded.DismissOnClaim);
        Assert.Equal(240, loaded.DefaultSnoozeMinutes);

        var (country, locale) = EpicStoreClient.ResolveRegionAndLocale(loaded);
        Assert.Equal("NL", country);
        Assert.Equal("en-GB", locale);

        var (autoCountry, autoLocale) = EpicStoreClient.ResolveRegionAndLocale(new AppSettings());
        Assert.Equal(2, autoCountry.Length);
        Assert.False(string.IsNullOrWhiteSpace(autoLocale));
    }

    [Fact]
    public void PendingAlerts_PersistAcrossReload_AndPreventDuplicateDetection()
    {
        var start = DateTimeOffset.Parse("2026-12-24T16:00:00Z");
        var offer = MakeOffer("game-pending", start, start.AddDays(1));
        var snapshot = new EpicCatalogSnapshot([offer], [], start);

        var state = _store.LoadState();
        var imageMap = new Dictionary<string, string?> { [offer.NotificationKey] = @"C:\cache\hero.jpg" };
        var added = StateStore.UpsertPendingAlerts(state, [offer], imageMap, start);
        Assert.Equal(1, added);
        _store.SaveState(state);

        // Reload and verify pending alert persisted and is excluded from unnotified detection.
        var reloaded = _store.LoadState();
        var pending = Assert.Single(reloaded.PendingAlerts);
        Assert.Equal(offer.NotificationKey, pending.NotificationKey);
        Assert.Equal(@"C:\cache\hero.jpg", pending.LocalImagePath);
        Assert.Empty(StateStore.GetUnnotifiedActiveOffers(snapshot, reloaded));

        // Upserting again does not duplicate or reset FirstAlertedUtc / SnoozedUntilUtc.
        var snoozeUntil = start.AddHours(2);
        pending.SnoozedUntilUtc = snoozeUntil;
        var addedAgain = StateStore.UpsertPendingAlerts(reloaded, [offer], null, start.AddMinutes(10));
        Assert.Equal(0, addedAgain);
        Assert.Single(reloaded.PendingAlerts);
        Assert.Equal(start, reloaded.PendingAlerts[0].FirstAlertedUtc);
        Assert.Equal(snoozeUntil, reloaded.PendingAlerts[0].SnoozedUntilUtc);
        Assert.Equal(@"C:\cache\hero.jpg", reloaded.PendingAlerts[0].LocalImagePath);
    }

    [Fact]
    public void AcknowledgeAlert_MovesFromPendingToNotified()
    {
        var start1 = DateTimeOffset.Parse("2026-12-24T16:00:00Z");
        var offer1 = MakeOffer("game-ack", start1, start1.AddDays(1));
        var state = new AppState();

        Assert.Equal(1, StateStore.UpsertPendingAlerts(state, [offer1], null, start1));
        Assert.True(StateStore.AcknowledgeAlert(state, offer1.NotificationKey, start1.AddMinutes(30)));

        Assert.Empty(state.PendingAlerts);
        Assert.True(state.NotifiedOffers.ContainsKey(offer1.NotificationKey));

        // Same window will not re-enter PendingAlerts.
        Assert.Equal(0, StateStore.UpsertPendingAlerts(state, [offer1], null, start1.AddHours(1)));
        Assert.Empty(state.PendingAlerts);

        // Later giveaway window alerts again.
        var start2 = start1.AddMonths(2);
        var repeatOffer = MakeOffer("game-ack", start2, start2.AddDays(7));
        Assert.Equal(1, StateStore.UpsertPendingAlerts(state, [repeatOffer], null, start2));
        Assert.Single(state.PendingAlerts);
    }

    [Fact]
    public void SnoozeAlert_HidesUntilSnoozeExpiry_ThenReturnsDue()
    {
        var start = DateTimeOffset.Parse("2026-12-24T16:00:00Z");
        var offer = MakeOffer("game-snooze", start, start.AddDays(1));
        var state = new AppState();
        StateStore.UpsertPendingAlerts(state, [offer], null, start);

        var snoozeUntil = start.AddHours(4);
        Assert.True(StateStore.SnoozeAlert(state, offer.NotificationKey, snoozeUntil));

        Assert.Empty(StateStore.GetDuePendingAlerts(state, start.AddHours(3).AddMinutes(59)));
        var dueAtExpiry = StateStore.GetDuePendingAlerts(state, snoozeUntil);
        Assert.Single(dueAtExpiry);
    }

    [Fact]
    public void PruneExpiredPendingAlerts_RemovesEndedOffers()
    {
        var now = DateTimeOffset.Parse("2026-12-24T16:00:00Z");
        var expired = MakeOffer("expired", now.AddDays(-2), now);
        var active = MakeOffer("active", now.AddHours(-1), now.AddHours(5));

        var state = new AppState();
        StateStore.UpsertPendingAlerts(state, [expired], null, now.AddDays(-2));
        StateStore.UpsertPendingAlerts(state, [active], null, now.AddHours(-1));
        Assert.Equal(2, state.PendingAlerts.Count);

        var removed = StateStore.PruneExpiredPendingAlerts(state, now);
        Assert.Equal(1, removed);
        var remaining = Assert.Single(state.PendingAlerts);
        Assert.Equal("active", remaining.OfferId);
    }

    [Fact]
    public void UpdateState_AtomicallyMutatesAndPersists()
    {
        var now = DateTimeOffset.Parse("2026-12-24T16:00:00Z");
        var offer = MakeOffer("game-atomic", now, now.AddDays(1));

        var added = _store.UpdateState(state =>
        {
            state.LastSuccessfulCheckUtc = now;
            return StateStore.UpsertPendingAlerts(state, [offer], null, now);
        });

        Assert.Equal(1, added);

        var reloaded = _store.LoadState();
        Assert.Equal(now, reloaded.LastSuccessfulCheckUtc);
        Assert.Single(reloaded.PendingAlerts);
        Assert.Equal("game-atomic", reloaded.PendingAlerts[0].OfferId);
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
