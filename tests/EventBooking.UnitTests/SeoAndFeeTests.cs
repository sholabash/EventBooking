using EventBooking.Application;
using EventBooking.Application.DTOs;
using EventBooking.Application.Services;

namespace EventBooking.UnitTests;

/// <summary>Readable URLs, landing pages and how Bash Event earns.</summary>
public class SeoAndFeeTests
{
    private static readonly BookingSettings Settings = new();

    [Fact]
    public void Slug_IsReadable_AndDropsAccentsAndSymbols() =>
        Assert.Equal("afrobeats-night-cafe-live-lagos-2027-01-21",
            EventSlug.For("Afrobeats Night: Café LIVE!", "Lagos", new DateTime(2027, 1, 21, 19, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public void Slug_IsCapped()
    {
        var slug = EventSlug.For(new string('a', 200), "Lagos", DateTime.UtcNow);
        Assert.True(slug.Length <= 90);
        Assert.False(slug.EndsWith('-'));
    }

    [Fact]
    public void EventPath_StartsWithTheId()
    {
        var id = Guid.NewGuid();
        Assert.StartsWith($"events/{id}/", EventSlug.Path(id, "Party", "Lagos", DateTime.UtcNow));
    }

    [Fact]
    public void LandingPages_AreFoundBySlug_AndUnique()
    {
        Assert.Equal("Music", LandingPages.Find("concerts")?.Category);
        Assert.Null(LandingPages.Find("nope"));
        Assert.Equal(LandingPages.All.Count, LandingPages.All.Select(t => t.Slug).Distinct().Count());
    }

    [Fact]
    public void ServiceFee_IsFivePercentPlusHundredNairaPerPaidTicket() =>
        // 10 tickets at ₦5,000 = ₦50,000 → 5% = ₦2,500, plus 10 × ₦100 = ₦3,500
        Assert.Equal(3_500m, Fees.Service(50_000m, 10, Settings));

    [Fact]
    public void ServiceFee_IsZero_ForFreeEvents() =>
        Assert.Equal(0m, Fees.Service(0m, 0, Settings));

    [Fact]
    public void ServiceFee_NeverExceedsRevenue() =>
        Assert.Equal(150m, Fees.Service(150m, 3, Settings));

    [Fact]
    public void Reseller_GetsFaceValueMinusFivePercent() =>
        Assert.Equal(9_500m, ResaleService.SellerPayout(10_000m, Settings));
}
