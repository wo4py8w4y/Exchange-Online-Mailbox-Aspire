using MailboxDashboard.Core.Services;
using MailboxDashboard.Web.Components;
using MailboxDashboard.Web.Ui.Services;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("cache")))
{
    builder.AddRedisOutputCache("cache");
}
else
{
    builder.Services.AddOutputCache();
}

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddScoped<DashboardUiState>();

builder.Services.AddHttpClient<IMailboxDashboardClient, MailboxApiClient>(client =>
{
    // Resolved via Aspire Service Discovery ("apiservice")
    client.BaseAddress = new Uri("https+http://apiservice");
    client.Timeout = TimeSpan.FromSeconds(120);
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();
app.UseOutputCache();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(DashboardUiState).Assembly);

app.MapDefaultEndpoints();

app.Run();
