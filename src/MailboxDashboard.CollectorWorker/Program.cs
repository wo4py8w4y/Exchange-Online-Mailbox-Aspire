using MailboxDashboard.CollectorWorker;
using MailboxDashboard.Infrastructure.Data;
using MailboxDashboard.Infrastructure.Services;

var builder = Host.CreateApplicationBuilder(args);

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

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
await host.Services.InitializeMailboxDatabaseAsync();
host.Run();
