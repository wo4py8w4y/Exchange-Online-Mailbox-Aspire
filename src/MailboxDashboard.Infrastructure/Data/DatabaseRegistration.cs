using MailboxDashboard.Core.Options;
using MailboxDashboard.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailboxDashboard.Infrastructure.Data;

public sealed record StorageProviderInfo(string ProviderName, string ConnectionSummary);

public static class DatabaseRegistration
{
    public static IHostApplicationBuilder AddMailboxDashboardStorage(this IHostApplicationBuilder builder)
    {
        var configFilePath = builder.Configuration[$"{MailboxDashboardOptions.SectionName}:ConfigFilePath"];
        if (string.IsNullOrWhiteSpace(configFilePath))
            configFilePath = "mailbox-dashboard.config.json";

        var resolvedConfigPath = Path.IsPathRooted(configFilePath)
            ? configFilePath
            : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, configFilePath));

        builder.Configuration.AddJsonFile(resolvedConfigPath, optional: true, reloadOnChange: true);

        builder.Services.Configure<MailboxDashboardOptions>(
            builder.Configuration.GetSection(MailboxDashboardOptions.SectionName));

        var options = builder.Configuration
            .GetSection(MailboxDashboardOptions.SectionName)
            .Get<MailboxDashboardOptions>() ?? new MailboxDashboardOptions();

        var postgresConn = builder.Configuration.GetConnectionString("mailboxdb");
        var usePostgres =
            string.Equals(options.StorageMode, "Postgres", StringComparison.OrdinalIgnoreCase) ||
            (string.Equals(options.StorageMode, "Auto", StringComparison.OrdinalIgnoreCase) &&
             !string.IsNullOrWhiteSpace(postgresConn));

        if (usePostgres && !string.IsNullOrWhiteSpace(postgresConn))
        {
            builder.AddNpgsqlDbContext<MailboxDbContext>("mailboxdb");
            builder.Services.AddSingleton(new StorageProviderInfo("PostgreSQL (Aspire)", "Aspire-managed PostgreSQL"));
        }
        else
        {
            var sqlitePath = options.SqlitePath;
            if (!Path.IsPathRooted(sqlitePath))
            {
                sqlitePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, sqlitePath));
            }

            var directory = Path.GetDirectoryName(sqlitePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var connectionString = $"Data Source={sqlitePath};Cache=Shared";
            builder.Services.AddDbContext<MailboxDbContext>(opt => opt.UseSqlite(connectionString));
            builder.Services.AddSingleton(new StorageProviderInfo("SQLite (Fallback)", sqlitePath));
        }

        return builder;
    }

    public static async Task InitializeMailboxDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MailboxDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("MailboxDatabaseInit");
        var provider = scope.ServiceProvider.GetService<StorageProviderInfo>();

        await db.Database.EnsureCreatedAsync(cancellationToken);

        if (db.Database.IsSqlite())
        {
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=ON;", cancellationToken);
        }

        // Seed default scopes if empty
        if (!await db.Scopes.AnyAsync(cancellationToken))
        {
            foreach (var defaultScope in ScopeEvaluationEngine.DefaultScopes)
            {
                db.Scopes.Add(ScopeEntity.FromDefinition(defaultScope));
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        logger.LogInformation("MailboxDashboard database initialized using {Provider}.", provider?.ProviderName ?? db.Database.ProviderName);
    }
}
