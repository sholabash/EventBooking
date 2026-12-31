using System.Security.Cryptography;
using EventBooking.Domain.Common;

namespace EventBooking.Domain.Tickets;

public enum TicketStatus
{
    Valid = 1,
    CheckedIn = 2,  // scanned at the door - can't be used again
    Void = 3,       // refunded, resold or event cancelled
    Listed = 4      // offered for resale at face value - can't be used at the door until unlisted
}

/// <summary>
/// One admission. The QR code contains only <see cref="Code"/>: a random, unguessable string.
/// Nobody can make a valid ticket by guessing, and the database decides if it was already used.
/// </summary>
public sealed class Ticket
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid EventId { get; private set; }
    public Guid TierId { get; private set; }
    public string TierName { get; private set; } = string.Empty;
    public string? SeatLabel { get; private set; }
    public Guid HolderUserId { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public TicketStatus Status { get; private set; }
    public DateTime IssuedAtUtc { get; private set; }
    public DateTime? CheckedInAtUtc { get; private set; }
    public Guid? CheckedInByUserId { get; private set; }

    // ---- Fair resale ----
    public DateTime? ListedAtUtc { get; private set; }
    /// <summary>The buyer's Pending order while someone is paying for this listing.</summary>
    public Guid? ResaleOrderId { get; private set; }
    public DateTime? ResoldAtUtc { get; private set; }
    /// <summary>Set while the seller's payout is being sent (stops two workers paying twice).</summary>
    public DateTime? SellerPayoutStartedAtUtc { get; private set; }
    public DateTime? SellerPaidOutAtUtc { get; private set; }

    public uint Version { get; private set; }

    private Ticket() { } // for EF Core

    public static Ticket Issue(Guid orderId, Guid eventId, Guid tierId, string tierName, string? seatLabel,
        Guid holderUserId, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        OrderId = orderId,
        EventId = eventId,
        TierId = tierId,
        TierName = tierName,
        SeatLabel = seatLabel,
        HolderUserId = holderUserId,
        Code = NewCode(),
        Status = TicketStatus.Valid,
        IssuedAtUtc = nowUtc
    };

    // Crockford base32 alphabet: no I, L, O, U, so codes are easy to read out loud.
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>"EVT-7KQ2-M9XD-4HCF-PZ1B": 16 random characters = 80 bits, from a crypto RNG.</summary>
    public static string NewCode()
    {
        var chars = new char[16];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];

        var s = new string(chars);
        return $"EVT-{s[..4]}-{s[4..8]}-{s[8..12]}-{s[12..]}";
    }

    /// <summary>In-memory rule check (the API also does the check atomically in SQL).</summary>
    public void CheckIn(Guid staffUserId, DateTime nowUtc)
    {
        if (Status == TicketStatus.CheckedIn)
            throw new DomainException($"Already checked in at {CheckedInAtUtc:HH:mm} UTC.");
        if (Status == TicketStatus.Void)
            throw new DomainException("This ticket was refunded or the event was cancelled.");
        if (Status == TicketStatus.Listed)
            throw new DomainException("This ticket is listed for resale. Unlist it first.");

        Status = TicketStatus.CheckedIn;
        CheckedInAtUtc = nowUtc;
        CheckedInByUserId = staffUserId;
    }

    public void MakeVoid()
    {
        if (Status == TicketStatus.CheckedIn)
            throw new DomainException("A ticket that was already used can't be voided.");
        Status = TicketStatus.Void;
    }

    // ------------------------------------------------------------------
    // Fair resale
    // ------------------------------------------------------------------

    public void ListForResale(DateTime nowUtc)
    {
        if (Status != TicketStatus.Valid)
            throw new DomainException("Only an unused ticket can be listed for resale.");
        Status = TicketStatus.Listed;
        ListedAtUtc = nowUtc;
    }

    public void Unlist()
    {
        if (Status != TicketStatus.Listed)
            throw new DomainException("This ticket is not listed.");
        if (ResaleOrderId is not null)
            throw new DomainException("Someone is paying for this ticket right now. Try again in a few minutes.");
        Status = TicketStatus.Valid;
        ListedAtUtc = null;
    }

    public bool IsAvailableForResale => Status == TicketStatus.Listed && ResaleOrderId is null;

    public void ReserveForResale(Guid buyerOrderId)
    {
        if (!IsAvailableForResale)
            throw new DomainException("That resale ticket was just taken.");
        ResaleOrderId = buyerOrderId;
    }

    /// <summary>The buyer didn't pay (expired / cancelled): the listing is open again.</summary>
    public void ReleaseResaleReservation(Guid buyerOrderId)
    {
        if (ResaleOrderId == buyerOrderId)
            ResaleOrderId = null;
    }

    /// <summary>The buyer paid: this ticket stops working (the buyer gets a new code).</summary>
    public void MarkResold(Guid buyerOrderId, DateTime nowUtc)
    {
        if (Status != TicketStatus.Listed || ResaleOrderId != buyerOrderId)
            throw new DomainException("This ticket is not reserved for that resale order.");
        Status = TicketStatus.Void;
        ResoldAtUtc = nowUtc;
    }

    public void StartSellerPayout(DateTime nowUtc)
    {
        if (ResoldAtUtc is null || SellerPaidOutAtUtc is not null || SellerPayoutStartedAtUtc is not null)
            throw new DomainException("No payout is due for this ticket.");
        SellerPayoutStartedAtUtc = nowUtc;
    }

    public void FinishSellerPayout(bool succeeded, DateTime nowUtc)
    {
        if (SellerPayoutStartedAtUtc is null)
            throw new DomainException("The payout was not started.");
        if (succeeded) SellerPaidOutAtUtc = nowUtc;
        else SellerPayoutStartedAtUtc = null; // try again later
    }
}
