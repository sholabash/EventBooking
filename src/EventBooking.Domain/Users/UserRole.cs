namespace EventBooking.Domain.Users;

public enum UserRole
{
    Attendee = 1,   // buys tickets
    Organizer = 2,  // creates events, sees sales, checks people in
    Admin = 3
}
