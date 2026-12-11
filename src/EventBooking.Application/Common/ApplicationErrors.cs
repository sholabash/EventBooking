namespace EventBooking.Application.Common;

// Each exception maps to one HTTP status code in the API's GlobalExceptionHandler.

/// <summary>404 - doesn't exist, or belongs to someone else (we don't reveal which).</summary>
public sealed class NotFoundException(string resource, object id) : Exception($"{resource} '{id}' was not found.");

/// <summary>401 - wrong email or password.</summary>
public sealed class AuthenticationFailedException() : Exception("Invalid email or password.");

/// <summary>403 - logged in but not allowed (e.g. an attendee trying to create an event).</summary>
public sealed class ForbiddenException(string message) : Exception(message);

/// <summary>409 - clashes with the current state (email taken, seat just taken by someone else...).</summary>
public class ConflictException : Exception
{
    public ConflictException(string message) : base(message) { }
    public ConflictException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>409 - two requests changed the same row at the same moment.</summary>
public sealed class ConcurrencyConflictException(Exception inner)
    : ConflictException("The data was changed by another request. Please try again.", inner);

/// <summary>409 - a unique database rule was broken.</summary>
public sealed class DuplicateKeyException(Exception inner)
    : ConflictException("A record with the same unique value already exists.", inner);

/// <summary>502 - the payment provider failed or said no.</summary>
public sealed class PaymentProviderException(string message) : Exception(message);
