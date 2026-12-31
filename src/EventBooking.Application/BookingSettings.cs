namespace EventBooking.Application;

/// <summary>Timings for holds and offers. Bound from the "Booking" section of appsettings.json.</summary>
public sealed class BookingSettings
{
    /// <summary>How long tickets are held while a buyer pays.</summary>
    public int HoldMinutes { get; set; } = 10;

    /// <summary>How long a waitlist offer is kept for the person at the front of the queue.</summary>
    public int WaitlistOfferMinutes { get; set; } = 60;

    /// <summary>Squad tickets: how long friends have to claim and pay their share.</summary>
    public int SquadHoldMinutes { get; set; } = 60;

    /// <summary>
    /// All-in pricing: the price buyers see IS the price they pay. Our fee is taken out of the
    /// organizer's payout, never added at checkout.
    /// </summary>
    public decimal ServiceFeePercent { get; set; } = 5m;

    /// <summary>Host referrals: share of each referred host's ticket revenue, and the most one referrer can earn.</summary>
    public decimal ReferralRewardPercent { get; set; } = 1m;
    public decimal ReferralRewardCap { get; set; } = 100_000m;

    public TimeSpan Squad => TimeSpan.FromMinutes(SquadHoldMinutes);
    public TimeSpan Hold => TimeSpan.FromMinutes(HoldMinutes);
    public TimeSpan WaitlistOffer => TimeSpan.FromMinutes(WaitlistOfferMinutes);
}
