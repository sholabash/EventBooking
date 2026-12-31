using EventBooking.Application.Abstractions;
using EventBooking.Domain.Admin;

namespace EventBooking.Infrastructure.Persistence.Repositories;

internal sealed class ActivityLog(AppDbContext db) : IActivityLog
{
    public void Add(ActivityEntry entry) => db.ActivityEntries.Add(entry);
}
