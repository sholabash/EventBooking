using System.Net.Http.Headers;
using EventBooking.Application.Abstractions;
using EventBooking.Infrastructure.Discover;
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
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString,
        PaymentSettings payments, DiscoverSettings? discover = null, Email.EmailSettings? email = null)
    {
        email ??= new Email.EmailSettings();
        services.AddSingleton(email);
        if (email.Enabled) services.AddSingleton<IEmailSender, Email.SmtpEmailSender>();
        else services.AddSingleton<IEmailSender, Email.LogOnlyEmailSender>();

        payments.Validate();
        services.AddSingleton(payments);

        // Neon/Postgres here never uses Kerberos. Without this, Npgsql tries GSS encryption on every
        // connection and logs "Cannot load library libgssapi_krb5.so.2" on slim Linux images.
        var csb = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
        if (!connectionString.Contains("Gss", StringComparison.OrdinalIgnoreCase))
            csb.GssEncryptionMode = Npgsql.GssEncryptionMode.Disable;
        var finalConnectionString = csb.ConnectionString;
        // Every save also writes the admins' activity feed (see ActivityRecorder).
        services.AddScoped<ActivityRecorder>();
        services.AddDbContext<AppDbContext>((sp, o) => o.UseNpgsql(finalConnectionString)
            .AddInterceptors(sp.GetRequiredService<ActivityRecorder>()));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IEventRepository, EventRepository>();
        services.AddScoped<IInventory, Inventory>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<ITicketRepository, TicketRepository>();
        services.AddScoped<IWaitlistRepository, WaitlistRepository>();
        services.AddScoped<IDashboardQueries, DashboardQueries>();
        services.AddScoped<ICommunityRepository, CommunityRepository>();
        services.AddScoped<IAdminQueries, AdminQueries>();
        services.AddScoped<IScannerLinkRepository, ScannerLinkRepository>();
        services.AddScoped<IActivityLog, ActivityLog>();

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

        // "Happening in Lagos": real events from SerpApi (Google Events) - only if a key is configured.
        discover ??= new DiscoverSettings();
        services.AddSingleton(discover);
        services.AddSingleton<ExternalEventsCache>();
        if (discover.Enabled)
        {
            services.AddHttpClient<IExternalEventsProvider, SerpApiEventsProvider>(client =>
            {
                client.BaseAddress = new Uri("https://serpapi.com/");
                client.Timeout = TimeSpan.FromSeconds(15);
            });
        }
        else
        {
            services.AddSingleton<IExternalEventsProvider, DisabledExternalEventsProvider>();
        }

        return services;
    }
}
