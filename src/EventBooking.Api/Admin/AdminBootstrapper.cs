using EventBooking.Domain.Users;
using EventBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EventBooking.Api.Admin;

/// <summary>
/// Nobody can sign up as an admin. Instead, list emails under "Admin:Emails" in configuration
/// (user-secrets locally, Admin__Emails__0 on the host) and the matching accounts are promoted
/// when the API starts. Register the account first, then restart the API.
/// </summary>
public static class AdminBootstrapper
{
    public static async Task PromoteAsync(IServiceProvider root, IConfiguration configuration, ILogger logger)
    {
        var emails = (configuration.GetSection("Admin:Emails").Get<string[]>() ?? [])
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim().ToLowerInvariant())
            .Distinct()
            .ToArray();
        if (emails.Length == 0) return;

        await using var scope = root.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var users = await db.Users.Where(u => emails.Contains(u.Email) && u.Role != UserRole.Admin).ToListAsync();
        foreach (var user in users)
            user.PromoteToAdmin();
        if (users.Count > 0)
        {
            await db.SaveChangesAsync();
            logger.LogInformation("Promoted to admin: {Emails}", string.Join(", ", users.Select(u => u.Email)));
        }

        var missing = emails.Except(await db.Users.Where(u => emails.Contains(u.Email)).Select(u => u.Email).ToListAsync()).ToList();
        if (missing.Count > 0)
            logger.LogWarning("Admin:Emails lists accounts that don't exist yet (register them, then restart): {Emails}", string.Join(", ", missing));
    }
}
