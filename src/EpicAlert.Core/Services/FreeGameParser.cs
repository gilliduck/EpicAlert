using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using EpicAlert.Core.Models;

namespace EpicAlert.Core.Services;

public static partial class FreeGameParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] PreferredImageTypes =
    [
        "OfferImageWide",
        "DieselStoreFrontWide",
        "Thumbnail",
        "DieselGameBoxWide",
        "DieselGameBox"
    ];

    public static EpicCatalogSnapshot Parse(string json, DateTimeOffset nowUtc, string locale = "en-US")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        var utcNow = nowUtc.ToUniversalTime();
        var normalizedLocale = NormalizeLocale(locale);

        var response = JsonSerializer.Deserialize<EpicFreeGamesResponse>(json, JsonOptions);
        var elements = response?.Data?.Catalog?.SearchStore?.Elements ?? [];

        var activeMap = new Dictionary<string, FreeGameOffer>(StringComparer.Ordinal);
        var upcomingMap = new Dictionary<string, FreeGameOffer>(StringComparer.Ordinal);

        foreach (var element in elements)
        {
            if (element.Promotions is null || string.IsNullOrWhiteSpace(element.Id))
            {
                continue;
            }

            var activePromo = FindMatchingOffer(
                element.Promotions.PromotionalOffers,
                (start, end) => start <= utcNow && utcNow < end);

            if (activePromo is not null)
            {
                var offer = BuildOffer(element, activePromo.Value.StartUtc, activePromo.Value.EndUtc, normalizedLocale);
                activeMap.TryAdd(offer.NotificationKey, offer);
            }

            var upcomingPromo = FindMatchingOffer(
                element.Promotions.UpcomingPromotionalOffers,
                (start, end) => start > utcNow && end > start);

            if (upcomingPromo is not null)
            {
                var offer = BuildOffer(element, upcomingPromo.Value.StartUtc, upcomingPromo.Value.EndUtc, normalizedLocale);
                upcomingMap.TryAdd(offer.NotificationKey, offer);
            }
        }

        var activeOffers = activeMap.Values
            .OrderBy(o => o.EndDateUtc)
            .ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var upcomingOffers = upcomingMap.Values
            .OrderBy(o => o.StartDateUtc)
            .ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new EpicCatalogSnapshot(activeOffers, upcomingOffers, utcNow);
    }

    private static (DateTimeOffset StartUtc, DateTimeOffset EndUtc)? FindMatchingOffer(
        List<EpicPromotionGroup>? groups,
        Func<DateTimeOffset, DateTimeOffset, bool> windowPredicate)
    {
        if (groups is null || groups.Count == 0)
        {
            return null;
        }

        (DateTimeOffset StartUtc, DateTimeOffset EndUtc)? best = null;

        foreach (var group in groups)
        {
            if (group.PromotionalOffers is null)
            {
                continue;
            }

            foreach (var offer in group.PromotionalOffers)
            {
                // Epic encodes 100% off (free) as discountPercentage == 0 (0% of original price remaining).
                if (offer.DiscountSetting?.DiscountPercentage != 0)
                {
                    continue;
                }

                if (!TryParseUtcTimestamp(offer.StartDate, out var startUtc) ||
                    !TryParseUtcTimestamp(offer.EndDate, out var endUtc))
                {
                    continue;
                }

                if (endUtc <= startUtc || !windowPredicate(startUtc, endUtc))
                {
                    continue;
                }

                if (best is null || startUtc < best.Value.StartUtc)
                {
                    best = (startUtc, endUtc);
                }
            }
        }

        return best;
    }

    private static FreeGameOffer BuildOffer(
        EpicElement element,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        string locale)
    {
        var title = string.IsNullOrWhiteSpace(element.Title) ? "Mystery Game" : element.Title.Trim();
        var isMystery = string.IsNullOrWhiteSpace(element.Title) || MysteryGameRegex().IsMatch(title);
        var offerType = string.IsNullOrWhiteSpace(element.OfferType) ? "BASE_GAME" : element.OfferType.Trim();

        var (webUrl, launcherUrl) = ResolveUrls(element, offerType, locale);
        var imageUrl = SelectBestImageUrl(element.KeyImages);
        var originalPrice = ResolveOriginalPrice(element.Price?.TotalPrice);

        return new FreeGameOffer(
            Id: element.Id!.Trim(),
            Namespace: element.Namespace?.Trim() ?? string.Empty,
            Title: title,
            Description: element.Description?.Trim() ?? string.Empty,
            OfferType: offerType,
            WebUrl: webUrl,
            LauncherUrl: launcherUrl,
            ImageUrl: imageUrl,
            OriginalPriceFormatted: originalPrice,
            StartDateUtc: startUtc,
            EndDateUtc: endUtc,
            IsMysteryPlaceholder: isMystery);
    }

    private static (string WebUrl, string LauncherUrl) ResolveUrls(EpicElement element, string offerType, string locale)
    {
        var isBundle = string.Equals(offerType, "BUNDLE", StringComparison.OrdinalIgnoreCase);
        string? slug = null;

        var catalogMappings = element.CatalogNs?.Mappings;
        if (catalogMappings is { Count: > 0 })
        {
            var productHome = catalogMappings.FirstOrDefault(m =>
                string.Equals(m.PageType, "productHome", StringComparison.OrdinalIgnoreCase) &&
                IsValidSlug(m.PageSlug));

            if (productHome is not null)
            {
                slug = productHome.PageSlug;
            }
            else
            {
                var firstMapping = catalogMappings.FirstOrDefault(m => IsValidSlug(m.PageSlug));
                if (firstMapping is not null)
                {
                    slug = firstMapping.PageSlug;
                    if (string.Equals(firstMapping.PageType, "bundle", StringComparison.OrdinalIgnoreCase))
                    {
                        isBundle = true;
                    }
                }
            }
        }

        if (!IsValidSlug(slug) && element.OfferMappings is { Count: > 0 })
        {
            var firstOfferMapping = element.OfferMappings.FirstOrDefault(m => IsValidSlug(m.PageSlug));
            if (firstOfferMapping is not null)
            {
                slug = firstOfferMapping.PageSlug;
                if (string.Equals(firstOfferMapping.PageType, "bundle", StringComparison.OrdinalIgnoreCase))
                {
                    isBundle = true;
                }
            }
        }

        if (!IsValidSlug(slug) && IsValidSlug(element.ProductSlug))
        {
            slug = StripHomeSuffix(element.ProductSlug!);
        }

        if (!IsValidSlug(slug) && IsValidSlug(element.UrlSlug))
        {
            slug = element.UrlSlug;
        }

        var cleanedSlug = CleanSlug(slug);
        if (cleanedSlug is null)
        {
            return (
                $"https://store.epicgames.com/{locale}/free-games",
                "com.epicgames.launcher://store/free-games");
        }

        var segment = isBundle ? "bundles" : "p";
        return (
            $"https://store.epicgames.com/{locale}/{segment}/{cleanedSlug}",
            $"com.epicgames.launcher://store/{segment}/{cleanedSlug}");
    }

    private static string? SelectBestImageUrl(List<EpicKeyImage>? keyImages)
    {
        if (keyImages is null || keyImages.Count == 0)
        {
            return null;
        }

        foreach (var preferredType in PreferredImageTypes)
        {
            var match = keyImages.FirstOrDefault(img =>
                string.Equals(img.Type, preferredType, StringComparison.OrdinalIgnoreCase) &&
                IsValidHttpUrl(img.Url));

            if (match is not null)
            {
                return match.Url!.Trim();
            }
        }

        return keyImages.FirstOrDefault(img => IsValidHttpUrl(img.Url))?.Url?.Trim();
    }

    private static string? ResolveOriginalPrice(EpicTotalPrice? totalPrice)
    {
        if (totalPrice is null)
        {
            return null;
        }

        var formatted = totalPrice.FmtPrice?.OriginalPrice?.Trim();
        if (!string.IsNullOrEmpty(formatted) && formatted != "0")
        {
            return formatted;
        }

        if (totalPrice.OriginalPrice is > 0)
        {
            var amount = totalPrice.OriginalPrice.Value / 100m;
            var code = totalPrice.CurrencyCode?.Trim();
            return string.IsNullOrEmpty(code)
                ? amount.ToString("0.00", CultureInfo.InvariantCulture)
                : $"{amount.ToString("0.00", CultureInfo.InvariantCulture)} {code}";
        }

        return null;
    }

    private static bool TryParseUtcTimestamp(string? raw, out DateTimeOffset utc)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out utc))
        {
            return true;
        }

        utc = default;
        return false;
    }

    private static string StripHomeSuffix(string slug)
    {
        var trimmed = slug.Trim();
        return trimmed.EndsWith("/home", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^5]
            : trimmed;
    }

    private static bool IsValidSlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return false;
        }

        var trimmed = slug.Trim().Trim('/');
        return trimmed.Length > 0 && trimmed != "[]";
    }

    private static string? CleanSlug(string? slug)
    {
        if (!IsValidSlug(slug))
        {
            return null;
        }

        var cleaned = StripHomeSuffix(slug!).Trim('/');
        return cleaned.Length > 0 && cleaned != "[]" ? cleaned : null;
    }

    private static bool IsValidHttpUrl(string? raw)
    {
        return !string.IsNullOrWhiteSpace(raw) &&
               Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public static string NormalizeLocale(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return "en-US";
        }

        return locale.Trim().Replace('_', '-');
    }

    [GeneratedRegex(@"^mystery\s+game\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MysteryGameRegex();
}
