namespace EventBooking.Domain.Events;

/// <summary>What guests get: a concert sells tickets, a house party gives passes, a wedding sends invites.</summary>
public enum AdmissionType
{
    Ticket = 1,
    Pass = 2,
    Invite = 3
}

public enum EventStatus
{
    Draft = 1,      // only the organizer can see it; tiers and seats can still change
    Published = 2,  // on sale
    Cancelled = 3   // all paid orders are refunded
}

public enum SeatingMode
{
    Tiered = 1,   // general admission: "VIP x 2" - no specific seat
    Reserved = 2  // seat map: "Row C, seat 7"
}

public enum SeatStatus
{
    Available = 1,
    Held = 2,   // in someone's checkout (or waitlist offer) - released if they don't pay in time
    Sold = 3
}

/// <summary>What kind of night it is - powers the category chips on the home page.</summary>
public enum EventCategory
{
    Other = 0,
    Music,
    Party,
    Tech,
    Business,
    Comedy,
    Arts,
    Sports,
    FoodAndDrink,
    Wellness,
    Community
}
