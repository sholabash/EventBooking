using System.Net.Http.Headers;
using EventBooking.Application.Abstractions;
using EventBooking.Infrastructure.Payments;
using EventBooking.Infrastructure.Persistence;
using EventBooking.Infrastructure.Persistence.Repositories;
using EventBooking.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EventBooking.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Plugs the real implementations (PostgreSQL, payment provider, QR) into the Application's interfaces.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString, PaymentSettings payments)
    {
        payments.Validate();
        services.AddSingleton(payments);

        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IEventRepository, EventRepository>();
        services.AddScoped<IInventory, Inventory>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<ITicketRepository, TicketRepository>();
        services.AddScoped<IWaitlistRepository, WaitlistRepository>();
        services.AddScoped<IDashboardQueries, DashboardQueries>();

        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<IQrCodeGenerator, QrCodeGenerator>();
        services.AddSingleton(TimeProvider.System);

        // ONE switch decides the payment provider; nothing else in the app changes.
        services.AddSingleton<SimulatedPaymentStore>();
        if (payments.UsesPaystack)
        {
            // Typed HttpClient: pooled connections, base URL and secret key set once here.
            services.AddHttpClient<IPaymentGateway, PaystackPaymentGateway>(client =>
            {
                client.BaseAddress = new Uri(payments.PaystackBaseUrl);
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", payments.PaystackSecretKey);
                client.Timeout = TimeSpan.FromSeconds(20);
            });
        }
        else
        {
            services.AddScoped<IPaymentGateway, SimulatedPaymentGateway>();
        }

        return services;
    }
}
