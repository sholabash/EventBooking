namespace EventBooking.Domain.Common;

/// <summary>A business rule was broken (e.g. "event is sold out"). The API turns it into HTTP 422.</summary>
public class DomainException(string message) : Exception(message);
