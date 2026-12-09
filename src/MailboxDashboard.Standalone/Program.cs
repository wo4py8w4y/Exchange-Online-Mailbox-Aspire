using MailboxDashboard.Core.Services;
using MailboxDashboard.Infrastructure.Data;
using MailboxDashboard.Infrastructure.Services;
using MailboxDashboard.Standalone.Components;
using MailboxDashboard.Web.Ui.Services;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Resolve ContentRootPath relative to the executable directory so appsettings.json,
// wwwroot, and SQLite data/ work identically when double-clicked or run as a Windows Service.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.Host.UseWindowsService(options =>
{
    options.ServiceName = "MailboxDashboard";
});

builder.AddServiceDefaults();
builder.AddMailboxDashboardInfrastructure();

if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("cache")))
{
    builder.AddRedisDistributedCache("cache");
}
else
{
    builder.Services.AddDistributedMemoryCache();
}

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddScoped<DashboardUiState>();
builder.Services.AddScoped<IMailboxDashboardClient, DirectMailboxDashboardClient>();
builder.Services.AddHostedService<MailboxCollectorBackgroundService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseAntiforgery();

await app.Services.InitializeMailboxDatabaseAsync();
await app.Services.SeedInitialDemoDataIfEmptyAsync();

// Health endpoints available in all environments for Windows Service / load balancer probes
app.MapHealthChecks("/health");
app.MapHealthChecks("/alive", new HealthCheckOptions
{
    Predicate = r => r.Tags.Contains("live")
});

app.MapOpenApi();
app.MapMailboxDashboardApi();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(DashboardUiState).Assembly);

var storageInfo = app.Services.GetRequiredService<StorageProviderInfo>();
app.Logger.LogInformation(
    "Exchange Control Center (Standalone Host) starting. Storage={Provider} ({Summary}). BaseDir={BaseDir}",
    storageInfo.ProviderName, storageInfo.ConnectionSummary, AppContext.BaseDirectory);

app.Run();
