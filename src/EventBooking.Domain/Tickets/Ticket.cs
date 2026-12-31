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

    // ---- Name on the ticket ----
    public const int MaxGuestNameLength = 60;
    /// <summary>Who will use this ticket, e.g. "Tunde Bakare". Shown at the door (and on Wallet passes).</summary>
    public string? GuestName { get; private set; }

    // ---- Send to a friend ----
    /// <summary>SHA-256 of the secret in the share link, while a link is open. Only one link per ticket.</summary>
    public string? ShareTokenHash { get; private set; }
    public DateTime? ShareStartedAtUtc { get; private set; }
    /// <summary>Who sent this ticket to the current holder (null if they bought it).</summary>
    public Guid? ReceivedFromUserId { get; private set; }
    public DateTime? ReceivedAtUtc { get; private set; }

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
        CloseShareLink(); // a listed ticket can't also be sent to a friend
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

    // ------------------------------------------------------------------
    // Send to a friend: free hand-over to someone else's account
    // ------------------------------------------------------------------

    public const int ShareTokenLength = 26;

    /// <summary>
    /// Makes a share link for this ticket. Opening a new link closes any older one.
    /// Returns the secret for the link (shown once; only its hash is stored).
    /// </summary>
    public string OpenShareLink(Guid byUserId, DateTime eventStartsUtc, DateTime nowUtc)
    {
        if (byUserId != HolderUserId)
            throw new DomainException("Only the ticket's holder can send it.");
        if (Status != TicketStatus.Valid)
            throw new DomainException(Status == TicketStatus.Listed
                ? "This ticket is listed for resale. Unlist it first."
                : "Only an unused ticket can be sent to a friend.");
        if (eventStartsUtc <= nowUtc)
            throw new DomainException("The event has started, so tickets can't be sent any more.");

        const string alphabet = "0123456789abcdefghjkmnpqrstvwxyz";
        var chars = new char[ShareTokenLength];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        var token = new string(chars);

        ShareTokenHash = HashShareToken(token);
        ShareStartedAtUtc = nowUtc;
        return token;
    }

    public void CloseShareLink()
    {
        ShareTokenHash = null;
        ShareStartedAtUtc = null;
    }

    /// <summary>
    /// The friend accepted: the ticket moves to their account with a NEW code, so the old QR
    /// (screenshots, forwards) stops working. They can send it on again the same way.
    /// </summary>
    public void HandOver(Guid toUserId, string? toName, DateTime eventStartsUtc, DateTime nowUtc)
    {
        if (ShareTokenHash is null)
            throw new DomainException("This share link was cancelled.");
        if (Status != TicketStatus.Valid)
            throw new DomainException("This ticket can't be claimed any more (used, refunded or listed for resale).");
        if (eventStartsUtc <= nowUtc)
            throw new DomainException("The event has started, so this ticket can't change hands any more.");
        if (toUserId == HolderUserId)
            throw new DomainException("This is already your ticket.");

        ReceivedFromUserId = HolderUserId;
        ReceivedAtUtc = nowUtc;
        HolderUserId = toUserId;
        Code = NewCode();
        GuestName = CleanName(toName); // the new holder's own name; they can change it
        CloseShareLink();
    }

    // ------------------------------------------------------------------
    // Name on the ticket
    // ------------------------------------------------------------------

    /// <summary>
    /// Sets (or clears, with an empty name) who will use this ticket. Only the holder, only before
    /// the event. After <paramref name="namesLockAtUtc"/> a name that's already there can't change,
    /// but an empty ticket can still get one.
    /// </summary>
    public void SetGuestName(Guid byUserId, string? name, DateTime namesLockAtUtc, DateTime eventStartsUtc, DateTime nowUtc)
    {
        if (byUserId != HolderUserId)
            throw new DomainException("Only the ticket's holder can name it.");
        if (Status is TicketStatus.Void or TicketStatus.CheckedIn)
            throw new DomainException("This ticket can't be changed any more.");
        if (eventStartsUtc <= nowUtc)
            throw new DomainException("The event has started, so names can't be changed.");

        var clean = CleanName(name);
        if (clean is not null && clean.Length < 2)
            throw new DomainException("Enter the guest's name (at least 2 letters).");
        if (GuestName is not null && nowUtc >= namesLockAtUtc && clean != GuestName)
            throw new DomainException("Names on tickets for this event are locked in the last 24 hours before it starts.");

        GuestName = clean;
    }

    private static string? CleanName(string? name)
    {
        var clean = string.Join(' ', (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > MaxGuestNameLength) clean = clean[..MaxGuestNameLength].TrimEnd();
        return clean.Length == 0 ? null : clean;
    }

    public static string HashShareToken(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token?.Trim().ToLowerInvariant() ?? "")));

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
