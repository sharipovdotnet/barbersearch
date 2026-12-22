using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Ключи локального кэша: префиксы, общие ресурсы и формат ключей экранов.
/// </summary>
public sealed class CacheKeysTests
{
    [Fact]
    public void Public_AddsPublicPrefix() =>
        Assert.Equal("public:catalog", CacheKeys.Public("catalog"));

    [Fact]
    public void User_AddsUserPrefix() =>
        Assert.Equal("user:bookings:upcoming", CacheKeys.User("bookings:upcoming"));

    [Fact]
    public void BarberProfile_FormatsGuidWithD()
    {
        var id = Guid.Parse("8f5f0c2e-3a4b-4c5d-8e6f-7a8b9c0d1e2f");

        Assert.Equal($"barber:{id:D}", CacheKeys.BarberProfile(id));
    }

    [Fact]
    public void BarberReviews_FormatsGuidAndReviewsSuffix()
    {
        var id = Guid.Parse("8f5f0c2e-3a4b-4c5d-8e6f-7a8b9c0d1e2f");

        Assert.Equal($"barber:{id:D}:reviews", CacheKeys.BarberReviews(id));
    }

    [Fact]
    public void SharedConstants_UseAgreedNames()
    {
        Assert.Equal("public:", CacheKeys.PublicPrefix);
        Assert.Equal("user:", CacheKeys.UserPrefix);
        Assert.Equal("catalog:specializations", CacheKeys.Specializations);
        Assert.Equal("catalog:hair-services", CacheKeys.HairServices);
        Assert.Equal("auth-me", CacheKeys.AuthMe);
        Assert.Equal("me", CacheKeys.Me);
        Assert.Equal("favorites", CacheKeys.Favorites);
        Assert.Equal("admin-summary", CacheKeys.AdminSummary);
        Assert.Equal("barber-request", CacheKeys.BarberRequestMine);
        Assert.Equal("support-unread", CacheKeys.SupportUnread);
        Assert.Equal("barber-notifications-unread", CacheKeys.BarberNotificationsUnread);
    }

    [Fact]
    public void CacheDurations_UseAgreedTtl()
    {
        Assert.Equal(TimeSpan.FromHours(24), CacheDurations.SearchResults);
        Assert.Equal(TimeSpan.FromDays(7), CacheDurations.Catalog);
        Assert.Equal(TimeSpan.FromDays(7), CacheDurations.PublicCard);
        Assert.Equal(TimeSpan.FromDays(30), CacheDurations.UserData);
    }
}
