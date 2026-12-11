namespace EventBooking.Application;

/// <summary>Timings for holds and offers. Bound from the "Booking" section of appsettings.json.</summary>
public sealed class BookingSettings
{
    /// <summary>How long tickets are held while a buyer pays.</summary>
    public int HoldMinutes { get; set; } = 10;

    /// <summary>How long a waitlist offer is kept for the person at the front of the queue.</summary>
    public int WaitlistOfferMinutes { get; set; } = 60;

    public TimeSpan Hold => TimeSpan.FromMinutes(HoldMinutes);
    public TimeSpan WaitlistOffer => TimeSpan.FromMinutes(WaitlistOfferMinutes);
}
