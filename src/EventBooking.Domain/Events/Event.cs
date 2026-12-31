using EventBooking.Domain.Common;

namespace EventBooking.Domain.Events;

/// <summary>
/// An event (concert, conference...). Life cycle: Draft -> Published -> (Cancelled).
/// Ticket tiers belong to the event. Seats are stored separately (there can be thousands).
/// </summary>
public sealed class Event
{
    public const int MaxTitleLength = 120;
    public const int MaxDescriptionLength = 4000;
    public const int MaxWhatToExpectLength = 2000;

    private readonly List<TicketTier> _tiers = [];

    public Guid Id { get; private set; }
    public Guid OrganizerId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public string Venue { get; private set; } = string.Empty;
    public string City { get; private set; } = string.Empty;
    public DateTime StartsAtUtc { get; private set; }
    public DateTime EndsAtUtc { get; private set; }
    public SeatingMode SeatingMode { get; private set; }
    public EventCategory Category { get; private set; } = EventCategory.Other;

    /// <summary>
    /// Editions of the same event share a series. The community (followers + chat) belongs to the
    /// series, so it carries over when the organizer runs the event again.
    /// </summary>
    public Guid SeriesId { get; private set; }
    public Guid? PreviousEditionId { get; private set; }

    /// <summary>Picked by an admin to show in the "Featured" row on the home page.</summary>
    public bool IsFeatured { get; private set; }

    public void SetFeatured(bool featured) => IsFeatured = featured;

    /// <summary>"What to expect": one highlight per line (line-up, dress code, parking...).</summary>
    public string WhatToExpect { get; private set; } = string.Empty;
    public EventStatus Status { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? PublishedAtUtc { get; private set; }

    /// <summary>Concurrency token (PostgreSQL xmin): stops two edits overwriting each other.</summary>
    public uint Version { get; private set; }

    public IReadOnlyList<TicketTier> Tiers => _tiers;

    private Event() { } // for EF Core

    public static Event Create(Guid organizerId, string title, string description, string venue, string city,
        DateTime startsAtUtc, DateTime endsAtUtc, SeatingMode seatingMode, DateTime nowUtc)
    {
        if (!Enum.IsDefined(seatingMode))
            throw new DomainException("Seating mode must be Tiered or Reserved.");

        var id = Guid.CreateVersion7();
        var e = new Event
        {
            Id = id,
            SeriesId = id,
            OrganizerId = organizerId,
            SeatingMode = seatingMode,
            Status = EventStatus.Draft,
            CreatedAtUtc = nowUtc
        };
        e.SetDetails(title, description, venue, city, startsAtUtc, endsAtUtc, nowUtc);
        return e;
    }

    public void UpdateDetails(string title, string description, string venue, string city,
        DateTime startsAtUtc, DateTime endsAtUtc, DateTime nowUtc)
    {
        if (Status == EventStatus.Cancelled)
            throw new DomainException("A cancelled event can't be edited.");

        // After publishing, buyers have already paid for a date and place - moving it is
        // allowed (it happens in real life) but the start must still be in the future.
        SetDetails(title, description, venue, city, startsAtUtc, endsAtUtc, nowUtc);
    }

    private void SetDetails(string title, string description, string venue, string city,
        DateTime startsAtUtc, DateTime endsAtUtc, DateTime nowUtc)
    {
        title = title?.Trim() ?? "";
        if (title.Length is < 3 or > MaxTitleLength)
            throw new DomainException($"Title must be 3-{MaxTitleLength} characters.");
        if ((description?.Length ?? 0) > MaxDescriptionLength)
            throw new DomainException($"Description can be at most {MaxDescriptionLength} characters.");
        if (string.IsNullOrWhiteSpace(venue) || string.IsNullOrWhiteSpace(city))
            throw new DomainException("Venue and city are required.");
        if (startsAtUtc <= nowUtc)
            throw new DomainException("The event must start in the future.");
        if (endsAtUtc <= startsAtUtc)
            throw new DomainException("The event must end after it starts.");

        Title = title;
        Description = description?.Trim() ?? "";
        Venue = venue.Trim();
        City = city.Trim();
        StartsAtUtc = startsAtUtc;
        EndsAtUtc = endsAtUtc;
    }

    /// <summary>
    /// Adds a ticket tier ("VIP", ₦50,000). For a Tiered event you give the number of tickets.
    /// For a Reserved event the capacity comes from the seats you add to the tier later.
    /// </summary>
    public TicketTier AddTier(string name, decimal price, int capacity)
    {
        EnsureDraft();
        name = name?.Trim() ?? "";
        if (name.Length is < 1 or > 40)
            throw new DomainException("Tier name must be 1-40 characters.");
        if (_tiers.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException($"There is already a tier called '{name}'.");
        if (_tiers.Count >= 10)
            throw new DomainException("An event can have at most 10 tiers.");

        Money.EnsureValidPrice(price);

        if (SeatingMode == SeatingMode.Tiered && capacity is < 1 or > 100_000)
            throw new DomainException("Capacity must be between 1 and 100,000.");

        var tier = new TicketTier(Id, name, price, SeatingMode == SeatingMode.Tiered ? capacity : 0, _tiers.Count);
        _tiers.Add(tier);
        return tier;
    }

    public void RemoveTier(Guid tierId)
    {
        EnsureDraft();
        var tier = FindTier(tierId);
        if (tier.Capacity > 0 && SeatingMode == SeatingMode.Reserved)
            throw new DomainException("Remove this tier's seats first.");
        _tiers.Remove(tier);
    }

    public TicketTier FindTier(Guid tierId) =>
        _tiers.FirstOrDefault(t => t.Id == tierId) ?? throw new DomainException("That ticket tier doesn't belong to this event.");

    /// <summary>Puts the event on sale. Everything about tiers and seats is fixed from now on.</summary>
    public void Publish(DateTime nowUtc)
    {
        EnsureDraft();
        if (_tiers.Count == 0)
            throw new DomainException("Add at least one ticket tier before publishing.");
        if (_tiers.Any(t => t.Capacity == 0))
            throw new DomainException(SeatingMode == SeatingMode.Reserved
                ? "Every tier needs seats before publishing."
                : "Every tier needs a capacity before publishing.");
        if (StartsAtUtc <= nowUtc)
            throw new DomainException("The event has already started.");

        Status = EventStatus.Published;
        PublishedAtUtc = nowUtc;
    }

    public void SetWhatToExpect(string? text)
    {
        text = text?.Trim() ?? "";
        if (text.Length > MaxWhatToExpectLength)
            throw new DomainException($"'What to expect' can be at most {MaxWhatToExpectLength} characters.");
        WhatToExpect = text;
    }

    /// <summary>
    /// Runs the event again: a new draft with the same details, category and ticket tiers, in the
    /// same series - so everyone who followed or chatted in the last edition is already there.
    /// Reserved events copy their tiers; the organizer adds the seat sections again.
    /// </summary>
    public static Event NextEditionOf(Event previous, DateTime startsAtUtc, DateTime endsAtUtc, DateTime nowUtc)
    {
        var next = Create(previous.OrganizerId, previous.Title, previous.Description, previous.Venue, previous.City,
            startsAtUtc, endsAtUtc, previous.SeatingMode, nowUtc);
        next.SeriesId = previous.SeriesId;
        next.PreviousEditionId = previous.Id;
        next.Category = previous.Category;
        next.WhatToExpect = previous.WhatToExpect;
        next.Currency = previous.Currency;

        foreach (var tier in previous.Tiers.OrderBy(t => t.SortOrder))
            next.AddTier(tier.Name, tier.Price, previous.SeatingMode == SeatingMode.Tiered ? tier.Capacity : 0);

        return next;
    }

    public void SetCategory(EventCategory category)
    {
        if (!Enum.IsDefined(category))
            throw new DomainException("Unknown category.");
        Category = category;
    }

    public void Cancel()
    {
        if (Status == EventStatus.Cancelled)
            throw new DomainException("The event is already cancelled.");
        Status = EventStatus.Cancelled;
    }

    /// <summary>Tickets can be bought only while published and before the start time.</summary>
    public bool IsOnSale(DateTime nowUtc) => Status == EventStatus.Published && StartsAtUtc > nowUtc;

    public void EnsureOnSale(DateTime nowUtc)
    {
        if (!IsOnSale(nowUtc))
            throw new DomainException("Tickets for this event are not on sale.");
    }

    private void EnsureDraft()
    {
        if (Status != EventStatus.Draft)
            throw new DomainException("Tiers and seats can only be changed while the event is a draft.");
    }
}
