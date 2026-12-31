namespace EventBooking.Application;

/// <summary>
/// How Bash Event earns: buyers pay the listed price (all-in). From that we keep
/// ServiceFeePercent of ticket sales plus ServiceFeePerTicket for every paid ticket.
/// Free and complimentary tickets cost the organizer nothing.
/// </summary>
public static class Fees
{
    public static decimal Service(decimal revenue, int paidTickets, BookingSettings settings)
    {
        var fee = Math.Round(revenue * settings.ServiceFeePercent / 100m, 2, MidpointRounding.AwayFromZero)
                  + settings.ServiceFeePerTicket * paidTickets;
        return Math.Min(fee, revenue); // never more than was taken
    }
}
