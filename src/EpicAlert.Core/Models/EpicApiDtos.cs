using System.Text.Json.Serialization;

namespace EpicAlert.Core.Models;

public sealed class EpicFreeGamesResponse
{
    [JsonPropertyName("data")]
    public EpicData? Data { get; set; }
}

public sealed class EpicData
{
    [JsonPropertyName("Catalog")]
    public EpicCatalog? Catalog { get; set; }
}

public sealed class EpicCatalog
{
    [JsonPropertyName("searchStore")]
    public EpicSearchStore? SearchStore { get; set; }
}

public sealed class EpicSearchStore
{
    [JsonPropertyName("elements")]
    public List<EpicElement>? Elements { get; set; }
}

public sealed class EpicElement
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("namespace")]
    public string? Namespace { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("offerType")]
    public string? OfferType { get; set; }

    [JsonPropertyName("productSlug")]
    public string? ProductSlug { get; set; }

    [JsonPropertyName("urlSlug")]
    public string? UrlSlug { get; set; }

    [JsonPropertyName("keyImages")]
    public List<EpicKeyImage>? KeyImages { get; set; }

    [JsonPropertyName("price")]
    public EpicPrice? Price { get; set; }

    [JsonPropertyName("catalogNs")]
    public EpicCatalogNs? CatalogNs { get; set; }

    [JsonPropertyName("offerMappings")]
    public List<EpicOfferMapping>? OfferMappings { get; set; }

    [JsonPropertyName("promotions")]
    public EpicPromotions? Promotions { get; set; }
}

public sealed class EpicKeyImage
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }
}

public sealed class EpicPrice
{
    [JsonPropertyName("totalPrice")]
    public EpicTotalPrice? TotalPrice { get; set; }
}

public sealed class EpicTotalPrice
{
    [JsonPropertyName("discountPrice")]
    public int? DiscountPrice { get; set; }

    [JsonPropertyName("originalPrice")]
    public int? OriginalPrice { get; set; }

    [JsonPropertyName("discount")]
    public int? Discount { get; set; }

    [JsonPropertyName("currencyCode")]
    public string? CurrencyCode { get; set; }

    [JsonPropertyName("fmtPrice")]
    public EpicFormattedPrice? FmtPrice { get; set; }
}

public sealed class EpicFormattedPrice
{
    [JsonPropertyName("originalPrice")]
    public string? OriginalPrice { get; set; }

    [JsonPropertyName("discountPrice")]
    public string? DiscountPrice { get; set; }
}

public sealed class EpicCatalogNs
{
    [JsonPropertyName("mappings")]
    public List<EpicOfferMapping>? Mappings { get; set; }
}

public sealed class EpicOfferMapping
{
    [JsonPropertyName("pageSlug")]
    public string? PageSlug { get; set; }

    [JsonPropertyName("pageType")]
    public string? PageType { get; set; }
}

public sealed class EpicPromotions
{
    [JsonPropertyName("promotionalOffers")]
    public List<EpicPromotionGroup>? PromotionalOffers { get; set; }

    [JsonPropertyName("upcomingPromotionalOffers")]
    public List<EpicPromotionGroup>? UpcomingPromotionalOffers { get; set; }
}

public sealed class EpicPromotionGroup
{
    [JsonPropertyName("promotionalOffers")]
    public List<EpicPromotionalOffer>? PromotionalOffers { get; set; }
}

public sealed class EpicPromotionalOffer
{
    [JsonPropertyName("startDate")]
    public string? StartDate { get; set; }

    [JsonPropertyName("endDate")]
    public string? EndDate { get; set; }

    [JsonPropertyName("discountSetting")]
    public EpicDiscountSetting? DiscountSetting { get; set; }
}

public sealed class EpicDiscountSetting
{
    [JsonPropertyName("discountType")]
    public string? DiscountType { get; set; }

    [JsonPropertyName("discountPercentage")]
    public int? DiscountPercentage { get; set; }
}
