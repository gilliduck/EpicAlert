using System.Globalization;
using EpicAlert.Core.Models;

namespace EpicAlert.Core.Services;

public interface IEpicStoreClient
{
    Task<EpicCatalogSnapshot> FetchFreeGamesAsync(string country, string locale, CancellationToken cancellationToken = default);
}

public sealed class EpicStoreClient : IEpicStoreClient
{
    private static readonly string[] BaseEndpoints =
    [
        "https://store-site-backend-static-ipv4.ak.epicgames.com/freeGamesPromotions",
        "https://store-site-backend-static.ak.epicgames.com/freeGamesPromotions"
    ];

    private readonly HttpClient _httpClient;

    public EpicStoreClient(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("EpicAlert/1.0 (+Windows)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    public static (string Country, string Locale) ResolveRegionAndLocale(AppSettings settings)
    {
        string country;
        if (!string.IsNullOrWhiteSpace(settings.Country))
        {
            country = settings.Country.Trim().ToUpperInvariant();
        }
        else
        {
            try
            {
                var region = RegionInfo.CurrentRegion.TwoLetterISORegionName;
                country = string.IsNullOrWhiteSpace(region) || region.Length != 2 ? "US" : region.ToUpperInvariant();
            }
            catch
            {
                country = "US";
            }
        }

        string locale;
        if (!string.IsNullOrWhiteSpace(settings.Locale))
        {
            locale = FreeGameParser.NormalizeLocale(settings.Locale);
        }
        else
        {
            try
            {
                var uiCulture = CultureInfo.CurrentUICulture.Name;
                locale = string.IsNullOrWhiteSpace(uiCulture) ? "en-US" : FreeGameParser.NormalizeLocale(uiCulture);
            }
            catch
            {
                locale = "en-US";
            }
        }

        return (country, locale);
    }

    public async Task<EpicCatalogSnapshot> FetchFreeGamesAsync(
        string country,
        string locale,
        CancellationToken cancellationToken = default)
    {
        var safeCountry = string.IsNullOrWhiteSpace(country) ? "US" : country.Trim().ToUpperInvariant();
        var safeLocale = FreeGameParser.NormalizeLocale(locale);

        Exception? lastError = null;

        foreach (var baseUrl in BaseEndpoints)
        {
            var url = $"{baseUrl}?locale={Uri.EscapeDataString(safeLocale)}&country={Uri.EscapeDataString(safeCountry)}&allowCountries={Uri.EscapeDataString(safeCountry)}";

            try
            {
                using var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return FreeGameParser.Parse(json, DateTimeOffset.UtcNow, safeLocale);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                lastError = ex;
            }
        }

        throw new HttpRequestException(
            $"Failed to fetch Epic free games promotions from all endpoints for country={safeCountry}, locale={safeLocale}.",
            lastError);
    }
}
