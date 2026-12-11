using EventBooking.Web;
using EventBooking.Web.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

// The website runs INSIDE the browser (WebAssembly). It has no database and no secrets:
// it only talks to the Event Booking API over HTTPS.
var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var apiBaseUrl = builder.Configuration["ApiBaseUrl"] ?? "https://localhost:7190/";
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(apiBaseUrl) });
builder.Services.AddSingleton<AuthState>();
builder.Services.AddScoped<ApiClient>();

var host = builder.Build();
await host.Services.GetRequiredService<AuthState>().LoadAsync(); // stay logged in after a refresh
await host.RunAsync();
