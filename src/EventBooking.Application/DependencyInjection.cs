using EventBooking.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EventBooking.Application;

public static class DependencyInjection
{
    /// <summary>Registers the use-case services ("scoped" = one per HTTP request).</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, BookingSettings settings)
    {
        services.AddSingleton(settings);
        services.AddScoped<AuthService>();
        services.AddScoped<CatalogService>();
        services.AddScoped<InventoryReleaser>();
        services.AddScoped<OrderService>();
        services.AddScoped<SquadService>();
        services.AddScoped<ResaleService>();
        services.AddScoped<ResalePayouts>();
        services.AddScoped<CommunityService>();
        services.AddScoped<HostToolsService>();
        services.AddScoped<PartnerService>();
        services.AddScoped<AdminService>();
        services.AddScoped<SeoService>();
        services.AddScoped<ScannerService>();
        services.AddScoped<OrganizerService>();
        services.AddScoped<TicketService>();
        services.AddScoped<WaitlistService>();
        return services;
    }
}
