using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;

namespace EventBooking.IntegrationTests;

/// <summary>A throw-away PostgreSQL in Docker + the real API in memory. Simulated payments, no background job.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();

    public async Task InitializeAsync()
    {
        await _database.StartAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", _database.GetConnectionString());
        Environment.SetEnvironmentVariable("Jwt__Key", "integration-tests-only-signing-key-0123456789");
        Environment.SetEnvironmentVariable("Database__MigrateOnStartup", "true");
        Environment.SetEnvironmentVariable("RateLimiting__AuthPermitLimit", "1000");
        Environment.SetEnvironmentVariable("Payments__Provider", "Simulated");
        // Tests run the expiry job themselves, at a chosen time.
        Environment.SetEnvironmentVariable("Workers__HoldExpiryEnabled", "false");
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }
}
