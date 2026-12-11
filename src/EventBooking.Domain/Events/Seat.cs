using EventBooking.Domain.Common;

namespace EventBooking.Domain.Events;

/// <summary>
/// One seat in a Reserved event: "C-7" = row C, seat 7. Its Status changes only through atomic
/// database updates (Available -> Held -> Sold), so two people can never hold the same seat.
/// </summary>
public sealed class Seat
{
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public Guid TierId { get; private set; }
    public string Row { get; private set; } = string.Empty;
    public int Number { get; private set; }
    public string Label { get; private set; } = string.Empty;
    public SeatStatus Status { get; private set; }

    /// <summary>The order that holds or bought this seat (null when available).</summary>
    public Guid? OrderId { get; private set; }

    private Seat() { } // for EF Core

    public const int MaxSeatsPerRow = 60;
    public const int MaxRowsPerSection = 26;

    /// <summary>
    /// Creates a block of seats, e.g. rows A-E with 20 seats each = 100 seats, all in one tier.
    /// Rows are single letters A-Z. The event must be a Reserved draft.
    /// </summary>
    public static IReadOnlyList<Seat> CreateSection(Event ev, Guid tierId, char firstRow, char lastRow,
        int seatsPerRow, IReadOnlySet<string> existingLabels)
    {
        if (ev.SeatingMode != SeatingMode.Reserved)
            throw new DomainException("Seats can only be added to a Reserved event.");
        if (ev.Status != EventStatus.Draft)
            throw new DomainException("Seats can only be added while the event is a draft.");

        firstRow = char.ToUpperInvariant(firstRow);
        lastRow = char.ToUpperInvariant(lastRow);
        if (firstRow is < 'A' or > 'Z' || lastRow is < 'A' or > 'Z' || lastRow < firstRow)
            throw new DomainException("Rows must be letters A-Z, e.g. from A to E.");
        if (seatsPerRow is < 1 or > MaxSeatsPerRow)
            throw new DomainException($"Seats per row must be between 1 and {MaxSeatsPerRow}.");

        var tier = ev.FindTier(tierId);
        var seats = new List<Seat>();

        for (var row = firstRow; row <= lastRow; row++)
        {
            for (var n = 1; n <= seatsPerRow; n++)
            {
                var label = $"{row}-{n}";
                if (existingLabels.Contains(label))
                    throw new DomainException($"Seat {label} already exists.");

                seats.Add(new Seat
                {
                    Id = Guid.CreateVersion7(),
                    EventId = ev.Id,
                    TierId = tier.Id,
                    Row = row.ToString(),
                    Number = n,
                    Label = label,
                    Status = SeatStatus.Available
                });
            }
        }

        tier.AddSeatCapacity(seats.Count);
        return seats;
    }
}
