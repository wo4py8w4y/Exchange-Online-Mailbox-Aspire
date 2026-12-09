using MailboxDashboard.Infrastructure.Data;
using MailboxDashboard.Infrastructure.Services;

var builder = WebApplication.CreateBuilder(args);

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

var app = builder.Build();

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

await app.Services.InitializeMailboxDatabaseAsync();
await app.Services.SeedInitialDemoDataIfEmptyAsync();

app.MapMailboxDashboardApi();
app.MapDefaultEndpoints();

app.Run();

public partial class Program;
