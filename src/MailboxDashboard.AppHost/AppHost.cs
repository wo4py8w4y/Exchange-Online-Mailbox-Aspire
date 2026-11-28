var builder = DistributedApplication.CreateBuilder(args);

// Supports containerless local development via:
//   dotnet run --project src/MailboxDashboard.AppHost -- --UseSqliteFallback=true
var useSqliteFallback = builder.Configuration["UseSqliteFallback"]
    ?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;

var apiService = builder.AddProject<Projects.MailboxDashboard_ApiService>("apiservice")
    .WithHttpHealthCheck("/health");

var collectorWorker = builder.AddProject<Projects.MailboxDashboard_CollectorWorker>("collectorworker");

var webFrontend = builder.AddProject<Projects.MailboxDashboard_Web>("webfrontend")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(apiService)
    .WaitFor(apiService);

if (!useSqliteFallback)
{
    var postgres = builder.AddPostgres("postgres")
        .WithDataVolume("mailbox-dashboard-pgdata")
        .WithLifetime(ContainerLifetime.Persistent);

    var mailboxDb = postgres.AddDatabase("mailboxdb");

    var cache = builder.AddRedis("cache")
        .WithDataVolume("mailbox-dashboard-redis")
        .WithLifetime(ContainerLifetime.Persistent);

    apiService
        .WithReference(mailboxDb)
        .WaitFor(mailboxDb)
        .WithReference(cache)
        .WaitFor(cache);

    collectorWorker
        .WithReference(mailboxDb)
        .WaitFor(mailboxDb)
        .WithReference(cache)
        .WaitFor(cache);

    webFrontend
        .WithReference(cache)
        .WaitFor(cache);
}
else
{
    // Shared SQLite path across ApiService & CollectorWorker for containerless dev
    var sharedSqlitePath = Path.GetFullPath(
        Path.Combine(builder.AppHostDirectory, "..", "..", "data", "mailbox-dashboard.db"));

    apiService
        .WithEnvironment("MailboxDashboard__StorageMode", "Sqlite")
        .WithEnvironment("MailboxDashboard__SqlitePath", sharedSqlitePath);

    collectorWorker
        .WithEnvironment("MailboxDashboard__StorageMode", "Sqlite")
        .WithEnvironment("MailboxDashboard__SqlitePath", sharedSqlitePath);
}

builder.Build().Run();
