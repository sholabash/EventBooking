namespace EventBooking.Web.Services;

/// <summary>Tells the admin bell to clear its count when the activity feed is opened.</summary>
public static class AdminActivity
{
    public static event Action? Seen;
    public static void MarkSeen() => Seen?.Invoke();
}
