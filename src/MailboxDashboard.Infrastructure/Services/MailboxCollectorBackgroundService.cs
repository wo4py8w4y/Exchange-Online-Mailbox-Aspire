using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using MailboxDashboard.Infrastructure.Collectors;
using MailboxDashboard.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Infrastructure.Services;

public sealed class MailboxCollectorBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<MailboxDashboardOptions> options,
    ILogger<MailboxCollectorBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var cfg = options.Value.Collection;
        logger.LogInformation(
            "MailboxDashboard background collector started (DefaultCollector={Collector}, Scheduled={Enabled}, Interval={Interval}m).",
            cfg.DefaultCollector, cfg.EnableScheduledCollection, cfg.IntervalMinutes);

        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        await EnsureSeededIfEmptyAsync(stoppingToken);

        if (!cfg.EnableScheduledCollection)
        {
            logger.LogInformation("Scheduled collection is disabled. Collector worker standing by.");
            await Task.Delay(Timeout.Infinite, stoppingToken);
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, cfg.IntervalMinutes));
        using var timer = new PeriodicTimer(interval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunScheduledCollectionAsync(stoppingToken);
        }
    }

    private async Task EnsureSeededIfEmptyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MailboxDbContext>();
            var cfg = options.Value.Collection;

            if (cfg.SeedDemoDataOnStartup && !await db.Mailboxes.AnyAsync(cancellationToken))
            {
                logger.LogInformation("Database is empty; running initial demo mailbox seed...");
                var orchestrator = scope.ServiceProvider.GetRequiredService<CollectionOrchestrator>();
                await orchestrator.RunCollectionAsync(new CollectionExecutionRequest(CollectorKind.Demo), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Error during initial startup mailbox seed check.");
        }
    }

    private async Task RunScheduledCollectionAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var orchestrator = scope.ServiceProvider.GetRequiredService<CollectionOrchestrator>();
            var cfg = options.Value.Collection;

            if (!Enum.TryParse<CollectorKind>(cfg.DefaultCollector, ignoreCase: true, out var collectorKind))
            {
                collectorKind = CollectorKind.Demo;
            }

            logger.LogInformation("Starting scheduled collection using {Collector}...", collectorKind);
            var run = await orchestrator.RunCollectionAsync(new CollectionExecutionRequest(collectorKind), cancellationToken);
            logger.LogInformation("Scheduled collection {RunId} finished: {Status} ({Count} mailboxes).",
                run.RunId, run.Status, run.MailboxesProcessed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Scheduled mailbox collection cycle failed.");
        }
    }
}
