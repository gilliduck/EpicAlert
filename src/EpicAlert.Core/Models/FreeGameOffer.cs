namespace EpicAlert.Core.Models;

public sealed record FreeGameOffer(
    string Id,
    string Namespace,
    string Title,
    string Description,
    string OfferType,
    string WebUrl,
    string LauncherUrl,
    string? ImageUrl,
    string? OriginalPriceFormatted,
    DateTimeOffset StartDateUtc,
    DateTimeOffset EndDateUtc,
    bool IsMysteryPlaceholder)
{
    public string NotificationKey => $"{Id}::{StartDateUtc.ToUniversalTime():O}";
    public TimeSpan Duration => EndDateUtc - StartDateUtc;
}

public sealed record EpicCatalogSnapshot(
    IReadOnlyList<FreeGameOffer> ActiveOffers,
    IReadOnlyList<FreeGameOffer> UpcomingOffers,
    DateTimeOffset FetchedAtUtc);

public sealed class PendingAlert
{
    public string NotificationKey { get; set; } = string.Empty;
    public string OfferId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string WebUrl { get; set; } = string.Empty;
    public string LauncherUrl { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string? LocalImagePath { get; set; }
    public string? OriginalPriceFormatted { get; set; }
    public DateTimeOffset StartDateUtc { get; set; }
    public DateTimeOffset EndDateUtc { get; set; }
    public DateTimeOffset FirstAlertedUtc { get; set; }
    public DateTimeOffset? SnoozedUntilUtc { get; set; }
}

public sealed class AppSettings
{
    public string? Country { get; set; }
    public string? Locale { get; set; }
    public int NormalPollMinutes { get; set; } = 30;
    public int RapidPollMinutes { get; set; } = 10;
    public int RolloverGraceMinutes { get; set; } = 2;
    public bool NotifyOnFirstRun { get; set; } = true;
    public bool DeferDuringFullscreen { get; set; } = true;
    public bool DismissOnClaim { get; set; } = true;
    public int DefaultSnoozeMinutes { get; set; } = 60;
}

public sealed class AppState
{
    public Dictionary<string, DateTimeOffset> NotifiedOffers { get; set; } = new(StringComparer.Ordinal);
    public List<PendingAlert> PendingAlerts { get; set; } = [];
    public DateTimeOffset? LastSuccessfulCheckUtc { get; set; }
}
