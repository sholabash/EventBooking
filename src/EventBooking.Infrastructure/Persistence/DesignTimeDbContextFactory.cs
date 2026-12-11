using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EventBooking.Infrastructure.Persistence;

/// <summary>
/// Used only by "dotnet ef migrations add". It builds the DbContext without starting the API,
/// so creating a migration needs neither the JWT key nor a running database.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=eventbooking;Username=postgres")
            .Options);
}
