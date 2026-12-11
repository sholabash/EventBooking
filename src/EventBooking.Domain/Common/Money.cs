namespace EventBooking.Domain.Common;

/// <summary>Rules for prices. Prices may be 0 (free events), never negative, at most 2 decimals.</summary>
public static class Money
{
    public const decimal MaxPrice = 10_000_000m;

    public static void EnsureValidPrice(decimal price)
    {
        if (price < 0)
            throw new DomainException("Price can't be negative.");
        if (price > MaxPrice)
            throw new DomainException($"Price can't be more than {MaxPrice:N0}.");
        if (decimal.Round(price, 2) != price)
            throw new DomainException("Price can have at most 2 decimal places.");
    }

    /// <summary>Paystack (and most gateways) work in the smallest unit: ₦1.50 = 150 kobo.</summary>
    public static long ToMinorUnits(decimal amount) => (long)decimal.Round(amount * 100m, 0);
}
