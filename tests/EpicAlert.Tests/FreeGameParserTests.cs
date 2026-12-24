using EpicAlert.Core.Services;
using Xunit;

namespace EpicAlert.Tests;

public sealed class FreeGameParserTests
{
    private static readonly DateTimeOffset NowUtc = DateTimeOffset.Parse("2026-12-24T13:00:00Z");

    [Fact]
    public void Parse_ActiveWeeklyFreeGame_ReturnsExpectedOfferAndUrls()
    {
        const string json = """
        {
          "data": {
            "Catalog": {
              "searchStore": {
                "elements": [
                  {
                    "id": "offer-123",
                    "namespace": "ns-abc",
                    "title": "Celestial Drift",
                    "description": "An atmospheric sci-fi adventure.",
                    "offerType": "BASE_GAME",
                    "productSlug": "celestial-drift/home",
                    "urlSlug": "celestial-drift-fallback",
                    "catalogNs": {
                      "mappings": [
                        { "pageSlug": "celestial-drift", "pageType": "productHome" }
                      ]
                    },
                    "keyImages": [
                      { "type": "DieselGameBox", "url": "https://cdn.example.com/box.jpg" },
                      { "type": "OfferImageWide", "url": "https://cdn.example.com/wide.jpg" }
                    ],
                    "price": {
                      "totalPrice": {
                        "discountPrice": 0,
                        "originalPrice": 2999,
                        "currencyCode": "USD",
                        "fmtPrice": { "originalPrice": "$29.99", "discountPrice": "0" }
                      }
                    },
                    "promotions": {
                      "promotionalOffers": [
                        {
                          "promotionalOffers": [
                            {
                              "startDate": "2026-12-24T10:00:00.000Z",
                              "endDate": "2026-12-31T16:00:00.000Z",
                              "discountSetting": { "discountType": "PERCENTAGE", "discountPercentage": 0 }
                            }
                          ]
                        }
                      ],
                      "upcomingPromotionalOffers": []
                    }
                  }
                ]
              }
            }
          }
        }
        """;

        var snapshot = FreeGameParser.Parse(json, NowUtc, "en-US");

        var offer = Assert.Single(snapshot.ActiveOffers);
        Assert.Empty(snapshot.UpcomingOffers);
        Assert.Equal("offer-123", offer.Id);
        Assert.Equal("Celestial Drift", offer.Title);
        Assert.Equal("$29.99", offer.OriginalPriceFormatted);
        Assert.Equal("https://store.epicgames.com/en-US/p/celestial-drift", offer.WebUrl);
        Assert.Equal("com.epicgames.launcher://store/p/celestial-drift", offer.LauncherUrl);
        Assert.Equal("https://cdn.example.com/wide.jpg", offer.ImageUrl);
        Assert.False(offer.IsMysteryPlaceholder);
    }

    [Fact]
    public void Parse_ExcludesFreeToPlayAndPartialDiscounts()
    {
        const string json = """
        {
          "data": {
            "Catalog": {
              "searchStore": {
                "elements": [
                  {
                    "id": "f2p-1",
                    "title": "Forever Free Arena",
                    "price": { "totalPrice": { "discountPrice": 0, "originalPrice": 0 } },
                    "promotions": null
                  },
                  {
                    "id": "sale-50",
                    "title": "Half Off Game",
                    "price": { "totalPrice": { "discountPrice": 999, "originalPrice": 1999 } },
                    "promotions": {
                      "promotionalOffers": [
                        {
                          "promotionalOffers": [
                            {
                              "startDate": "2026-12-20T16:00:00.000Z",
                              "endDate": "2026-12-31T16:00:00.000Z",
                              "discountSetting": { "discountType": "PERCENTAGE", "discountPercentage": 50 }
                            }
                          ]
                        }
                      ]
                    }
                  }
                ]
              }
            }
          }
        }
        """;

        var snapshot = FreeGameParser.Parse(json, NowUtc);

        Assert.Empty(snapshot.ActiveOffers);
        Assert.Empty(snapshot.UpcomingOffers);
    }

    [Fact]
    public void Parse_MysteryGamePlaceholders_FlaggedAndDatesPreserved()
    {
        const string json = """
        {
          "data": {
            "Catalog": {
              "searchStore": {
                "elements": [
                  {
                    "id": "mystery-active",
                    "title": "Mystery Game",
                    "promotions": {
                      "promotionalOffers": [
                        {
                          "promotionalOffers": [
                            {
                              "startDate": "2026-12-24T12:00:00.000Z",
                              "endDate": "2026-12-25T16:00:00.000Z",
                              "discountSetting": { "discountType": "PERCENTAGE", "discountPercentage": 0 }
                            }
                          ]
                        }
                      ]
                    }
                  },
                  {
                    "id": "mystery-next",
                    "title": "Mystery Game 9",
                    "promotions": {
                      "upcomingPromotionalOffers": [
                        {
                          "promotionalOffers": [
                            {
                              "startDate": "2026-12-25T16:00:00.000Z",
                              "endDate": "2026-12-26T16:00:00.000Z",
                              "discountSetting": { "discountType": "PERCENTAGE", "discountPercentage": 0 }
                            }
                          ]
                        }
                      ]
                    }
                  }
                ]
              }
            }
          }
        }
        """;

        var snapshot = FreeGameParser.Parse(json, NowUtc);

        var active = Assert.Single(snapshot.ActiveOffers);
        Assert.True(active.IsMysteryPlaceholder);
        Assert.Equal(DateTimeOffset.Parse("2026-12-25T16:00:00Z"), active.EndDateUtc);

        var upcoming = Assert.Single(snapshot.UpcomingOffers);
        Assert.True(upcoming.IsMysteryPlaceholder);
        Assert.Equal(DateTimeOffset.Parse("2026-12-25T16:00:00Z"), upcoming.StartDateUtc);
    }

    [Fact]
    public void Parse_BundleOffer_UsesBundlesRoute()
    {
        const string json = """
        {
          "data": {
            "Catalog": {
              "searchStore": {
                "elements": [
                  {
                    "id": "bundle-1",
                    "title": "Holiday Classic Bundle",
                    "offerType": "BUNDLE",
                    "productSlug": "holiday-classic-bundle",
                    "promotions": {
                      "promotionalOffers": [
                        {
                          "promotionalOffers": [
                            {
                              "startDate": "2026-12-24T00:00:00.000Z",
                              "endDate": "2026-12-25T00:00:00.000Z",
                              "discountSetting": { "discountType": "PERCENTAGE", "discountPercentage": 0 }
                            }
                          ]
                        }
                      ]
                    }
                  }
                ]
              }
            }
          }
        }
        """;

        var snapshot = FreeGameParser.Parse(json, NowUtc, "en-GB");
        var offer = Assert.Single(snapshot.ActiveOffers);

        Assert.Equal("https://store.epicgames.com/en-GB/bundles/holiday-classic-bundle", offer.WebUrl);
        Assert.Equal("com.epicgames.launcher://store/bundles/holiday-classic-bundle", offer.LauncherUrl);
    }

    [Fact]
    public void Parse_SlugFallbackHierarchy_ResolvesOfferMappingsProductSlugUrlSlugAndFreeGames()
    {
        const string json = """
        {
          "data": {
            "Catalog": {
              "searchStore": {
                "elements": [
                  {
                    "id": "s1",
                    "title": "From OfferMappings",
                    "offerMappings": [{ "pageSlug": "from-offer-mapping", "pageType": "productHome" }],
                    "productSlug": "should-not-use",
                    "urlSlug": "should-not-use-either",
                    "promotions": { "promotionalOffers": [{ "promotionalOffers": [{ "startDate": "2026-12-24T00:00:00Z", "endDate": "2026-12-30T00:00:00Z", "discountSetting": { "discountPercentage": 0 } }] }] }
                  },
                  {
                    "id": "s2",
                    "title": "From ProductSlug",
                    "productSlug": "clean-product/home",
                    "urlSlug": "fallback-url",
                    "promotions": { "promotionalOffers": [{ "promotionalOffers": [{ "startDate": "2026-12-24T00:00:00Z", "endDate": "2026-12-30T00:00:00Z", "discountSetting": { "discountPercentage": 0 } }] }] }
                  },
                  {
                    "id": "s3",
                    "title": "From UrlSlug",
                    "productSlug": "[]",
                    "urlSlug": "only-url-slug",
                    "promotions": { "promotionalOffers": [{ "promotionalOffers": [{ "startDate": "2026-12-24T00:00:00Z", "endDate": "2026-12-30T00:00:00Z", "discountSetting": { "discountPercentage": 0 } }] }] }
                  },
                  {
                    "id": "s4",
                    "title": "No Slug",
                    "productSlug": "[]",
                    "urlSlug": "",
                    "promotions": { "promotionalOffers": [{ "promotionalOffers": [{ "startDate": "2026-12-24T00:00:00Z", "endDate": "2026-12-30T00:00:00Z", "discountSetting": { "discountPercentage": 0 } }] }] }
                  }
                ]
              }
            }
          }
        }
        """;

        var snapshot = FreeGameParser.Parse(json, NowUtc, "en-US");
        var byId = snapshot.ActiveOffers.ToDictionary(o => o.Id);

        Assert.Equal("https://store.epicgames.com/en-US/p/from-offer-mapping", byId["s1"].WebUrl);
        Assert.Equal("https://store.epicgames.com/en-US/p/clean-product", byId["s2"].WebUrl);
        Assert.Equal("https://store.epicgames.com/en-US/p/only-url-slug", byId["s3"].WebUrl);
        Assert.Equal("https://store.epicgames.com/en-US/free-games", byId["s4"].WebUrl);
        Assert.Equal("com.epicgames.launcher://store/free-games", byId["s4"].LauncherUrl);
    }

    [Fact]
    public void Parse_OverlappingPromotions_SelectsFreeWindow()
    {
        const string json = """
        {
          "data": {
            "Catalog": {
              "searchStore": {
                "elements": [
                  {
                    "id": "overlap-1",
                    "title": "Dual Promo Game",
                    "productSlug": "dual-promo",
                    "promotions": {
                      "promotionalOffers": [
                        {
                          "promotionalOffers": [
                            {
                              "startDate": "2026-12-20T00:00:00Z",
                              "endDate": "2026-12-30T00:00:00Z",
                              "discountSetting": { "discountPercentage": 50 }
                            },
                            {
                              "startDate": "2026-12-24T12:00:00Z",
                              "endDate": "2026-12-25T12:00:00Z",
                              "discountSetting": { "discountPercentage": 0 }
                            }
                          ]
                        }
                      ]
                    }
                  }
                ]
              }
            }
          }
        }
        """;

        var snapshot = FreeGameParser.Parse(json, NowUtc);
        var offer = Assert.Single(snapshot.ActiveOffers);

        Assert.Equal(DateTimeOffset.Parse("2026-12-24T12:00:00Z"), offer.StartDateUtc);
        Assert.Equal(DateTimeOffset.Parse("2026-12-25T12:00:00Z"), offer.EndDateUtc);
    }
}
