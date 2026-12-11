using EventBooking.Domain.Common;

namespace EventBooking.Domain.Waitlist;

public enum WaitlistStatus
{
    Waiting = 1,   // in the queue
    Offered = 2,   // tickets are held for them in a Pending order until OfferExpiresAtUtc
    Converted = 3, // they paid - done
    Expired = 4,   // didn't pay in time - the next person gets the offer
    Left = 5       // they left the queue
}

/// <summary>
/// A place in the queue for a sold-out tier. When tickets come back (refund or expired
/// checkout), the first Waiting entry gets an OFFER: the tickets are held in an order
/// for them, and they have a limited time to pay.
/// </summary>
public sealed class WaitlistEntry
{
    public const int MaxQuantity = 4;

    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public Guid TierId { get; private set; }
    public Guid UserId { get; private set; }
    public int Quantity { get; private set; }
    public WaitlistStatus Status { get; private set; }
    public DateTime JoinedAtUtc { get; private set; }
    public DateTime? OfferedAtUtc { get; private set; }
    public DateTime? OfferExpiresAtUtc { get; private set; }
    public Guid? OfferOrderId { get; private set; }
    public uint Version { get; private set; }

    private WaitlistEntry() { } // for EF Core

    public static WaitlistEntry Join(Guid eventId, Guid tierId, Guid userId, int quantity, DateTime nowUtc)
    {
        if (quantity is < 1 or > MaxQuantity)
            throw new DomainException($"You can wait for 1-{MaxQuantity} tickets.");

        return new WaitlistEntry
        {
            Id = Guid.CreateVersion7(),
            EventId = eventId,
            TierId = tierId,
            UserId = userId,
            Quantity = quantity,
            Status = WaitlistStatus.Waiting,
            JoinedAtUtc = nowUtc
        };
    }

    public bool IsActive => Status is WaitlistStatus.Waiting or WaitlistStatus.Offered;

    public void Offer(Guid orderId, DateTime offerExpiresAtUtc, DateTime nowUtc)
    {
        if (Status != WaitlistStatus.Waiting)
            throw new DomainException("Only a waiting entry can receive an offer.");
        Status = WaitlistStatus.Offered;
        OfferOrderId = orderId;
        OfferedAtUtc = nowUtc;
        OfferExpiresAtUtc = offerExpiresAtUtc;
    }

    public void Convert()
    {
        if (Status != WaitlistStatus.Offered)
            throw new DomainException("Only an offered entry can be converted.");
        Status = WaitlistStatus.Converted;
    }

    public void ExpireOffer()
    {
        if (Status != WaitlistStatus.Offered)
            throw new DomainException("Only an offered entry can expire.");
        Status = WaitlistStatus.Expired;
    }

    public void Leave()
    {
        if (!IsActive)
            throw new DomainException("You're no longer on this waitlist.");
        Status = WaitlistStatus.Left;
    }
}
