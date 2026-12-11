using System.Security.Cryptography;
using EventBooking.Domain.Common;

namespace EventBooking.Domain.Tickets;

public enum TicketStatus
{
    Valid = 1,
    CheckedIn = 2,  // scanned at the door - can't be used again
    Void = 3        // refunded or event cancelled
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
}
