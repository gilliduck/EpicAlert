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

public sealed class AppSettings
{
    public string? Country { get; set; }
    public string? Locale { get; set; }
    public int NormalPollMinutes { get; set; } = 30;
    public int RapidPollMinutes { get; set; } = 10;
    public int RolloverGraceMinutes { get; set; } = 2;
    public bool NotifyOnFirstRun { get; set; } = true;
}

public sealed class AppState
{
    public Dictionary<string, DateTimeOffset> NotifiedOffers { get; set; } = new(StringComparer.Ordinal);
    public DateTimeOffset? LastSuccessfulCheckUtc { get; set; }
}
