using System.Diagnostics;
using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using MailboxDashboard.Core.Services;
using MailboxDashboard.Infrastructure.Collectors;
using MailboxDashboard.Infrastructure.Data;
using MailboxDashboard.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Infrastructure.Services;

public sealed class CollectionOrchestrator(
    MailboxDbContext db,
    IEnumerable<IMailboxCollector> collectors,
    AlertNotificationService alertService,
    IDistributedCache cache,
    IOptionsSnapshot<MailboxDashboardOptions> options,
    ILogger<CollectionOrchestrator> logger)
{
    public const string CacheVersionKey = "mailbox-dashboard:cache-version";

    public IReadOnlyList<CollectorReadinessDto> GetCollectorsReadiness()
        => collectors.Select(c => c.GetReadiness()).ToList();

    public async Task<CollectionRunDto> RunCollectionAsync(
        CollectionExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        using var activity = MailboxTelemetry.ActivitySource.StartActivity("RunMailboxCollection");
        activity?.SetTag("collector.kind", request.Collector.ToString());
        activity?.SetTag("collector.whatIf", request.WhatIf);

        var collector = collectors.FirstOrDefault(c => c.Kind == request.Collector)
            ?? throw new InvalidOperationException($"No collector registered for '{request.Collector}'.");

        var cfg = options.Value;
        var startedUtc = DateTimeOffset.UtcNow;
        var totalSw = Stopwatch.StartNew();

        var run = new CollectionRun
        {
            RunId = Guid.NewGuid(),
            Collector = request.Collector,
            Status = CollectionRunStatus.Running,
            StartedUtc = startedUtc,
            StaleAfterMinutes = Math.Max(1, cfg.Monitoring.StaleAfterMinutes),
            IsTestData = request.Collector == CollectorKind.Demo,
            NotificationEnabled = cfg.Notifications.Enabled
        };

        if (!request.WhatIf)
        {
            db.CollectionRuns.Add(run);
            await db.SaveChangesAsync(cancellationToken);
        }

        var stepOrder = 1;
        try
        {
            // Step 1: Collect
            var stepSw = Stopwatch.StartNew();
            var payload = await collector.CollectAsync(request, cancellationToken);
            stepSw.Stop();

            run.AuthenticationMode = payload.AuthenticationMode;
            run.IsTestData = payload.IsTestData;
            run.PartialCollection = payload.PartialCollection;
            run.Steps.Add(new CollectionStep
            {
                RunId = run.RunId,
                Order = stepOrder++,
                Name = $"Collect ({request.Collector})",
                Status = "OK",
                DurationSeconds = Math.Round(stepSw.Elapsed.TotalSeconds, 3),
                Detail = $"Collected {payload.Mailboxes.Count} mailbox record(s)."
            });

            // Step 2: Validate collected payload
            stepSw.Restart();
            var validation = MailboxValidationEngine.Validate(
                payload.Mailboxes,
                repair: true,
                cull: false,
                maxHistorySamples: cfg.Collection.MaxHistorySamples);
            stepSw.Stop();

            run.Steps.Add(new CollectionStep
            {
                RunId = run.RunId,
                Order = stepOrder++,
                Name = "Validate payload",
                Status = validation.IsValid ? "OK" : "FAILED",
                DurationSeconds = Math.Round(stepSw.Elapsed.TotalSeconds, 3),
                Detail = $"{validation.ErrorCount} error(s), {validation.WarningCount} warning(s), {validation.RepairedCount} repaired."
            });

            // Step 3: Persist & merge by ExchangeGuid
            var samplesAdded = 0;
            if (!request.WhatIf)
            {
                stepSw.Restart();
                samplesAdded = await MergePayloadIntoDatabaseAsync(payload, request.ReplaceExistingData, cfg.Collection.MaxHistorySamples, cancellationToken);
                stepSw.Stop();

                run.Steps.Add(new CollectionStep
                {
                    RunId = run.RunId,
                    Order = stepOrder++,
                    Name = "Persist & merge history",
                    Status = "OK",
                    DurationSeconds = Math.Round(stepSw.Elapsed.TotalSeconds, 3),
                    Detail = $"Merged {payload.Mailboxes.Count} mailbox(es), added {samplesAdded} sample(s)."
                });
            }

            // Step 4: Evaluate alert transitions
            stepSw.Restart();
            var alertOutcome = await alertService.EvaluateAndNotifyAsync(payload.IsTestData, request.WhatIf, cancellationToken);
            stepSw.Stop();

            run.NotificationEnabled = alertOutcome.Enabled;
            run.NotificationDeliveryStatus = alertOutcome.DeliveryStatus;
            run.NotificationTransitionCount = alertOutcome.TransitionCount;
            run.NotificationErrorSummary = alertOutcome.ErrorSummary;

            run.Steps.Add(new CollectionStep
            {
                RunId = run.RunId,
                Order = stepOrder++,
                Name = "Evaluate alert transitions",
                Status = alertOutcome.DeliveryStatus == NotificationDeliveryStatus.Failed ? "FAILED" : "OK",
                DurationSeconds = Math.Round(stepSw.Elapsed.TotalSeconds, 3),
                Detail = $"{alertOutcome.TransitionCount} transition(s) — {alertOutcome.DeliveryStatus}."
            });

            totalSw.Stop();
            run.MailboxesProcessed = payload.Mailboxes.Count;
            run.SamplesAdded = samplesAdded;
            run.CompletedUtc = DateTimeOffset.UtcNow;
            run.DurationSeconds = Math.Round(totalSw.Elapsed.TotalSeconds, 3);
            run.Status = payload.PartialCollection ? CollectionRunStatus.Partial : CollectionRunStatus.Succeeded;
            run.FailureSummary = payload.Warnings.Count > 0 ? string.Join(" | ", payload.Warnings.Take(5)) : null;

            if (!request.WhatIf)
            {
                await db.SaveChangesAsync(cancellationToken);
                await InvalidateCacheAsync(cancellationToken);
            }

            MailboxTelemetry.CollectionRunsTotal.Add(1,
                new KeyValuePair<string, object?>("collector", request.Collector.ToString()),
                new KeyValuePair<string, object?>("status", run.Status.ToString()));
            MailboxTelemetry.CollectionDurationSeconds.Record(run.DurationSeconds,
                new KeyValuePair<string, object?>("collector", request.Collector.ToString()));
            MailboxTelemetry.MailboxesCollectedTotal.Add(payload.Mailboxes.Count,
                new KeyValuePair<string, object?>("collector", request.Collector.ToString()));

            logger.LogInformation(
                "Collection run {RunId} ({Collector}) finished with {Status}: {Mailboxes} mailboxes, {Samples} samples in {Duration}s.",
                run.RunId, run.Collector, run.Status, run.MailboxesProcessed, run.SamplesAdded, run.DurationSeconds);
        }
        catch (Exception ex)
        {
            totalSw.Stop();
            run.Status = CollectionRunStatus.Failed;
            run.CompletedUtc = DateTimeOffset.UtcNow;
            run.DurationSeconds = Math.Round(totalSw.Elapsed.TotalSeconds, 3);
            run.FailureSummary = ex.Message;
            run.Steps.Add(new CollectionStep
            {
                RunId = run.RunId,
                Order = stepOrder,
                Name = "Collection failure",
                Status = "FAILED",
                DurationSeconds = 0,
                Detail = ex.Message
            });

            if (!request.WhatIf)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            MailboxTelemetry.CollectionRunsTotal.Add(1,
                new KeyValuePair<string, object?>("collector", request.Collector.ToString()),
                new KeyValuePair<string, object?>("status", "Failed"));

            logger.LogError(ex, "Collection run {RunId} ({Collector}) failed.", run.RunId, run.Collector);
        }

        return MapRun(run);
    }

    public async Task<LegacyImportResultDto> ImportLegacyJsonAsync(string jsonContent, CancellationToken cancellationToken = default)
    {
        var (sourceKind, mailboxes, warnings) = LegacyJsonMapper.ParseLegacyJson(jsonContent);
        var started = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();

        var payload = new CollectionPayload(
            CollectorKind.LegacyJsonImport,
            "FileImport",
            IsTestData: false,
            PartialCollection: warnings.Count > 0,
            mailboxes,
            [],
            warnings);

        var samplesAdded = await MergePayloadIntoDatabaseAsync(
            payload,
            replaceExisting: false,
            options.Value.Collection.MaxHistorySamples,
            cancellationToken);

        var alertOutcome = await alertService.EvaluateAndNotifyAsync(isTestData: false, whatIf: false, cancellationToken);
        sw.Stop();

        var run = new CollectionRun
        {
            RunId = Guid.NewGuid(),
            Collector = CollectorKind.LegacyJsonImport,
            Status = warnings.Count > 0 ? CollectionRunStatus.Partial : CollectionRunStatus.Succeeded,
            StartedUtc = started,
            CompletedUtc = DateTimeOffset.UtcNow,
            DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 3),
            AuthenticationMode = $"Import ({sourceKind})",
            IsTestData = false,
            PartialCollection = warnings.Count > 0,
            StaleAfterMinutes = Math.Max(1, options.Value.Monitoring.StaleAfterMinutes),
            MailboxesProcessed = mailboxes.Count,
            SamplesAdded = samplesAdded,
            FailureSummary = warnings.Count > 0 ? string.Join(" | ", warnings.Take(5)) : null,
            NotificationEnabled = alertOutcome.Enabled,
            NotificationDeliveryStatus = alertOutcome.DeliveryStatus,
            NotificationTransitionCount = alertOutcome.TransitionCount,
            Steps =
            [
                new CollectionStep
                {
                    Order = 1,
                    Name = $"Import legacy {sourceKind}",
                    Status = "OK",
                    DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 3),
                    Detail = $"Imported {mailboxes.Count} mailbox(es) and {samplesAdded} new sample(s)."
                }
            ]
        };

        db.CollectionRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken);
        await InvalidateCacheAsync(cancellationToken);

        var permCount = mailboxes.Sum(m => m.Permissions.Count);
        return new LegacyImportResultDto(run.RunId, sourceKind, mailboxes.Count, samplesAdded, permCount, warnings);
    }

    public async Task InvalidateCacheAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await cache.SetStringAsync(
                CacheVersionKey,
                Guid.NewGuid().ToString("N"),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1) },
                cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not update distributed cache version key.");
        }
    }

    private async Task<int> MergePayloadIntoDatabaseAsync(
        CollectionPayload payload,
        bool replaceExisting,
        int maxHistorySamples,
        CancellationToken cancellationToken)
    {
        if (replaceExisting)
        {
            await db.MailboxSamples.ExecuteDeleteAsync(cancellationToken);
            await db.MailboxPermissions.ExecuteDeleteAsync(cancellationToken);
            await db.RetentionPolicyChanges.ExecuteDeleteAsync(cancellationToken);
            await db.LicenseAssignmentChanges.ExecuteDeleteAsync(cancellationToken);
            await db.Mailboxes.ExecuteDeleteAsync(cancellationToken);
            await db.RetentionPolicies.ExecuteDeleteAsync(cancellationToken);
        }

        var existingMailboxes = await db.Mailboxes
            .Include(m => m.Samples)
            .Include(m => m.Permissions)
            .AsSplitQuery()
            .ToDictionaryAsync(m => m.ExchangeGuid, cancellationToken);

        var samplesAdded = 0;

        foreach (var incoming in payload.Mailboxes)
        {
            if (!existingMailboxes.TryGetValue(incoming.ExchangeGuid, out var existing))
            {
                db.Mailboxes.Add(incoming);
                existingMailboxes[incoming.ExchangeGuid] = incoming;
                samplesAdded += incoming.Samples.Count;
                continue;
            }

            // Durable merge keyed on ExchangeGuid; newer sample wins for snapshot metrics
            var existingTimestamps = existing.Samples.Select(s => s.TimestampUtc.UtcTicks).ToHashSet();
            foreach (var sample in incoming.Samples)
            {
                if (existingTimestamps.Add(sample.TimestampUtc.UtcTicks))
                {
                    sample.ExchangeGuid = existing.ExchangeGuid;
                    existing.Samples.Add(sample);
                    samplesAdded++;
                }
            }

            // Enforce MaxHistorySamples retention window
            if (existing.Samples.Count > maxHistorySamples)
            {
                var toRemove = existing.Samples
                    .OrderBy(s => s.TimestampUtc)
                    .Take(existing.Samples.Count - maxHistorySamples)
                    .ToList();
                foreach (var old in toRemove)
                {
                    existing.Samples.Remove(old);
                    db.MailboxSamples.Remove(old);
                }
            }

            // Track policy / license change history
            if (!string.IsNullOrWhiteSpace(incoming.RetentionPolicy) &&
                !string.Equals(existing.RetentionPolicy, incoming.RetentionPolicy, StringComparison.OrdinalIgnoreCase))
            {
                db.RetentionPolicyChanges.Add(new RetentionPolicyChange
                {
                    ExchangeGuid = existing.ExchangeGuid,
                    TimestampUtc = incoming.LatestSampleUtc ?? DateTimeOffset.UtcNow,
                    RetentionPolicy = incoming.RetentionPolicy
                });
            }

            if (incoming.HasLicense.HasValue && existing.HasLicense != incoming.HasLicense)
            {
                db.LicenseAssignmentChanges.Add(new LicenseAssignmentChange
                {
                    ExchangeGuid = existing.ExchangeGuid,
                    TimestampUtc = incoming.LatestSampleUtc ?? DateTimeOffset.UtcNow,
                    HasLicense = incoming.HasLicense,
                    LicenseRequired = incoming.LicenseRequired,
                    LicenseType = incoming.LicenseType
                });
            }

            // Update identity & metadata
            existing.PrimarySmtpAddress = incoming.PrimarySmtpAddress;
            existing.DisplayName = incoming.DisplayName;
            existing.Alias = incoming.Alias ?? existing.Alias;
            existing.RecipientTypeDetails = incoming.RecipientTypeDetails ?? existing.RecipientTypeDetails;
            existing.CreatedUtc = incoming.CreatedUtc ?? existing.CreatedUtc;

            // Only replace snapshot current metrics if the incoming sample is at least as recent as existing
            if (existing.LatestSampleUtc is null ||
                (incoming.LatestSampleUtc is not null && incoming.LatestSampleUtc >= existing.LatestSampleUtc))
            {
                existing.LatestSampleUtc = incoming.LatestSampleUtc;
                existing.TotalGb = incoming.TotalGb;
                existing.ItemCount = incoming.ItemCount;
                existing.QuotaGb = incoming.QuotaGb;
                existing.UsagePercent = incoming.UsagePercent;
                existing.LastLogonTime = incoming.LastLogonTime ?? existing.LastLogonTime;
                existing.LastActivityDate = incoming.LastActivityDate ?? existing.LastActivityDate;
                existing.ArchiveEnabled = incoming.ArchiveEnabled ?? existing.ArchiveEnabled;
                existing.ArchiveSizeGb = incoming.ArchiveSizeGb ?? existing.ArchiveSizeGb;
                existing.ArchiveItemCount = incoming.ArchiveItemCount ?? existing.ArchiveItemCount;
                existing.DataSource = incoming.DataSource;
                existing.ReportRefreshDate = incoming.ReportRefreshDate;
                existing.UnavailableFieldsJson = incoming.UnavailableFieldsJson;
            }

            // Update licensing/retention if supplied by collector
            if (incoming.DataSource != "MicrosoftGraph")
            {
                existing.IsSharedMailbox = incoming.IsSharedMailbox ?? existing.IsSharedMailbox;
                existing.SkuAssigned = incoming.SkuAssigned ?? existing.SkuAssigned;
                existing.LicenseRequired = incoming.LicenseRequired ?? existing.LicenseRequired;
                existing.HasLicense = incoming.HasLicense ?? existing.HasLicense;
                existing.LicenseType = incoming.LicenseType ?? existing.LicenseType;
                existing.IsLicenseCompliant = incoming.IsLicenseCompliant ?? existing.IsLicenseCompliant;
                existing.LicenseRequirementReason = incoming.LicenseRequirementReason ?? existing.LicenseRequirementReason;
                existing.RetentionPolicy = incoming.RetentionPolicy ?? existing.RetentionPolicy;
                existing.RetentionHoldEnabled = incoming.RetentionHoldEnabled ?? existing.RetentionHoldEnabled;
                existing.LitigationHoldEnabled = incoming.LitigationHoldEnabled ?? existing.LitigationHoldEnabled;
                existing.LitigationHoldDurationDays = incoming.LitigationHoldDurationDays ?? existing.LitigationHoldDurationDays;
                existing.SingleItemRecoveryEnabled = incoming.SingleItemRecoveryEnabled ?? existing.SingleItemRecoveryEnabled;
                existing.RetainDeletedItemsFor = incoming.RetainDeletedItemsFor ?? existing.RetainDeletedItemsFor;

                // Replace permissions snapshot for live Exchange/Demo runs
                db.MailboxPermissions.RemoveRange(existing.Permissions);
                existing.Permissions.Clear();
                foreach (var perm in incoming.Permissions)
                {
                    perm.ExchangeGuid = existing.ExchangeGuid;
                    existing.Permissions.Add(perm);
                }
            }
        }

        // Refresh retention policy catalog
        var policyCounts = existingMailboxes.Values
            .Where(m => !string.IsNullOrWhiteSpace(m.RetentionPolicy))
            .GroupBy(m => m.RetentionPolicy!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var existingPolicies = await db.RetentionPolicies.ToDictionaryAsync(p => p.Name, StringComparer.OrdinalIgnoreCase, cancellationToken);
        foreach (var incomingPolicy in payload.RetentionPolicies)
        {
            if (existingPolicies.TryGetValue(incomingPolicy.Name, out var ep))
            {
                ep.MailboxCount = policyCounts.GetValueOrDefault(incomingPolicy.Name, incomingPolicy.MailboxCount);
                ep.IsDefaultPolicy = incomingPolicy.IsDefaultPolicy ?? ep.IsDefaultPolicy;
                ep.TagCount = incomingPolicy.TagCount ?? ep.TagCount;
                ep.Comment = incomingPolicy.Comment ?? ep.Comment;
            }
            else
            {
                db.RetentionPolicies.Add(incomingPolicy);
                existingPolicies[incomingPolicy.Name] = incomingPolicy;
            }
        }

        foreach (var kv in policyCounts)
        {
            if (!existingPolicies.ContainsKey(kv.Key))
            {
                db.RetentionPolicies.Add(new RetentionPolicyCatalogEntry
                {
                    Name = kv.Key,
                    MailboxCount = kv.Value,
                    IsKnownPolicy = false
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return samplesAdded;
    }

    public static CollectionRunDto MapRun(CollectionRun run) => new(
        run.RunId,
        run.Collector.ToString(),
        run.Status.ToString(),
        run.StartedUtc,
        run.CompletedUtc,
        run.DurationSeconds,
        run.AuthenticationMode,
        run.IsTestData,
        run.PartialCollection,
        run.StaleAfterMinutes,
        run.MailboxesProcessed,
        run.SamplesAdded,
        run.FailureSummary,
        run.NotificationEnabled,
        run.NotificationDeliveryStatus.ToString(),
        run.NotificationTransitionCount,
        run.NotificationErrorSummary,
        run.Steps.OrderBy(s => s.Order)
            .Select(s => new CollectionStepDto(s.Name, s.Status, s.DurationSeconds, s.Detail))
            .ToList());
}
