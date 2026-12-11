namespace EventBooking.Domain.Orders;

public enum OrderStatus
{
    Pending = 1,   // tickets/seats are HELD until ExpiresAtUtc while the buyer pays
    Paid = 2,      // tickets issued
    Expired = 3,   // didn't pay in time - holds released
    Cancelled = 4, // buyer abandoned checkout - holds released
    Refunded = 5   // money returned - tickets void, inventory back on sale
}
