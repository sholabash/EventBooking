using System.Text;
using EventBooking.Api.Background;
using EventBooking.Api.ErrorHandling;
using EventBooking.Api.Security;
using EventBooking.Application;
using EventBooking.Application.Abstractions;
using EventBooking.Infrastructure;
using EventBooking.Infrastructure.Discover;
using EventBooking.Infrastructure.Payments;
using EventBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

// ---------------------------------------------------------------------------
// 1. Configuration (checked at startup, so mistakes fail fast)
// ---------------------------------------------------------------------------
var jwt = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
jwt.Validate();

var connectionString = configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("Connection string 'Default' is missing.");

var booking = configuration.GetSection("Booking").Get<BookingSettings>() ?? new BookingSettings();
var payments = configuration.GetSection("Payments").Get<PaymentSettings>() ?? new PaymentSettings();
var discover = configuration.GetSection("Discover").Get<DiscoverSettings>() ?? new DiscoverSettings();
var email = configuration.GetSection("Email").Get<EventBooking.Infrastructure.Email.EmailSettings>() ?? new();
var google = configuration.GetSection("Google").Get<GoogleSettings>() ?? new GoogleSettings();
var googleWallet = configuration.GetSection("GoogleWallet").Get<GoogleWalletSettings>() ?? new GoogleWalletSettings();

// ---------------------------------------------------------------------------
// 2. Services
// ---------------------------------------------------------------------------
builder.Services.AddApplication(booking);
builder.Services.AddInfrastructure(connectionString, payments, discover, email); // picks Simulated or Paystack
builder.Services.AddSingleton(google);
builder.Services.AddSingleton<IGoogleTokenValidator, GoogleTokenValidator>();
builder.Services.AddSingleton(googleWallet);
builder.Services.AddSingleton<IWalletPassIssuer, GoogleWalletIssuer>();

builder.Services.AddSingleton(jwt);
builder.Services.AddSingleton<ITokenService, JwtTokenService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false; // keep "sub" and "role" as they are
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            RoleClaimType = AuthPolicies.RoleClaim
        };
    });

builder.Services.AddAuthorizationBuilder()
    // Every signed-in user can host events (the policy name is kept so the controllers don't change).
    .AddPolicy(AuthPolicies.Organizer, p => p.RequireAuthenticatedUser())
    .AddPolicy(AuthPolicies.Admin, p => p.RequireAuthenticatedUser().RequireClaim(AuthPolicies.RoleClaim, "Admin"));

var authPermitLimit = configuration.GetValue("RateLimiting:AuthPermitLimit", 10);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter(RateLimitPolicies.Auth, w =>
    {
        w.PermitLimit = authPermitLimit;
        w.Window = TimeSpan.FromMinutes(1);
        w.QueueLimit = 0;
    });
    // Partner API: 120 requests a minute per caller IP.
    options.AddPolicy(RateLimitPolicies.Partner, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

var allowedOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddPolicy(CorsPolicies.WebApp, p => p
    .WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddControllers();
builder.Services.AddOpenApi();

if (configuration.GetValue("Workers:HoldExpiryEnabled", true))
    builder.Services.AddHostedService<HoldExpiryWorker>();

var app = builder.Build();

// ---------------------------------------------------------------------------
// 3. Database schema (Development and tests)
// ---------------------------------------------------------------------------
if (configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

// Demo accounts + sample events for the hosted demo (Demo:Enabled = true, Demo:Password set).
if (configuration.GetValue<bool>("Demo:Enabled"))
    await EventBooking.Api.Demo.DemoDataSeeder.SeedAsync(app.Services, configuration, app.Logger);

// Promote the accounts listed in "Admin:Emails" (user-secrets locally, Admin__Emails__0 when hosted).
await EventBooking.Api.Admin.AdminBootstrapper.PromoteAsync(app.Services, configuration, app.Logger);

app.Logger.LogInformation("Payment provider: {Provider}", payments.Provider);
app.Logger.LogInformation("Google Wallet passes: {State}", googleWallet.IsComplete ? "configured" : "off - set GoogleWallet:IssuerId, ServiceAccountEmail and PrivateKey to enable");
app.Logger.LogInformation("Sign in with Google: {State}", google.ClientId is { Length: > 0 } ? "on" : "off - set Google:ClientId to enable");
app.Logger.LogInformation("Email: {State}", email.Enabled ? $"SMTP via {email.Host}" : "off - set Email:Host to send password reset emails");
app.Logger.LogInformation("Discover (SerpApi events): {State}", discover.Enabled ? "on" : "off - set Discover:SerpApiKey to enable");

// ---------------------------------------------------------------------------
// 4. HTTP pipeline
// ---------------------------------------------------------------------------
app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
    app.MapOpenApi();
app.UseHttpsRedirection();
app.UseCors(CorsPolicies.WebApp);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

app.Run();

public partial class Program { }
