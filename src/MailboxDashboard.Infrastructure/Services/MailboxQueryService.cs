using System.Text.Json;
using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using MailboxDashboard.Core.Services;
using MailboxDashboard.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Infrastructure.Services;

public sealed class MailboxQueryService(
    MailboxDbContext db,
    IDistributedCache cache,
    StorageProviderInfo storageProvider,
    IOptionsSnapshot<MailboxDashboardOptions> options)
{
    private static readonly JsonSerializerOptions CacheJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ScopeDefinition>> GetScopesAsync(CancellationToken cancellationToken = default)
    {
        var entities = await db.Scopes.AsNoTracking().OrderBy(s => s.IsBuiltIn ? 0 : 1).ThenBy(s => s.Name).ToListAsync(cancellationToken);
        if (entities.Count == 0)
            return ScopeEvaluationEngine.DefaultScopes;

        return entities.Select(e => e.ToDefinition()).ToList();
    }

    public async Task<ScopeDefinition> UpsertScopeAsync(ScopeDefinition definition, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(definition.Id))
            throw new ArgumentException("Scope Id is required.");
        if (string.IsNullOrWhiteSpace(definition.Name))
            throw new ArgumentException("Scope Name is required.");

        var existing = await db.Scopes.FindAsync([definition.Id], cancellationToken);
        if (existing is null)
        {
            db.Scopes.Add(ScopeEntity.FromDefinition(definition));
        }
        else
        {
            existing.Name = definition.Name;
            existing.Description = definition.Description;
            existing.RulesJson = JsonSerializer.Serialize(definition.Rules);
        }

        await db.SaveChangesAsync(cancellationToken);
        return definition;
    }

    public async Task<OverviewResponse> GetOverviewAsync(
        string? scopeId,
        string? searchQuery,
        CancellationToken cancellationToken = default)
    {
        var effectiveScopeId = string.IsNullOrWhiteSpace(scopeId) ? "all" : scopeId.Trim();
        var cacheVersion = await GetCacheVersionAsync(cancellationToken);
        var cacheKey = $"overview:{cacheVersion}:{effectiveScopeId}:{searchQuery?.Trim() ?? ""}";

        var cached = await TryGetCachedAsync<OverviewResponse>(cacheKey, cancellationToken);
        if (cached is not null)
            return cached;

        var cfg = options.Value;
        var warn = cfg.Thresholds.WarningPercent;
        var crit = cfg.Thresholds.CriticalPercent;
        var now = DateTimeOffset.UtcNow;

        var scope = await ResolveScopeAsync(effectiveScopeId, cancellationToken);
        var allMailboxes = await db.Mailboxes
            .AsNoTracking()
            .Include(m => m.Permissions)
            .ToListAsync(cancellationToken);

        var filtered = allMailboxes
            .Where(m => ScopeEvaluationEngine.MatchesScope(m, scope) && ScopeEvaluationEngine.MatchesSearch(m, searchQuery))
            .ToList();

        var filteredGuids = filtered.Select(m => m.ExchangeGuid).ToHashSet();

        // Storage trend across collection history days
        var samples = await db.MailboxSamples
            .AsNoTracking()
            .Where(s => filteredGuids.Contains(s.ExchangeGuid))
            .Select(s => new { s.TimestampUtc, s.SizeGb, s.ArchiveSizeGb, s.ExchangeGuid })
            .ToListAsync(cancellationToken);

        var trend = samples
            .GroupBy(s => DateOnly.FromDateTime(s.TimestampUtc.UtcDateTime))
            .OrderBy(g => g.Key)
            .TakeLast(60)
            .Select(g =>
            {
                // Latest sample per mailbox per day
                var perMailbox = g.GroupBy(x => x.ExchangeGuid)
                    .Select(mg => mg.OrderByDescending(x => x.TimestampUtc).First())
                    .ToList();

                return new StorageTrendPointDto(
                    g.Key,
                    Math.Round(perMailbox.Sum(x => x.SizeGb), 2),
                    Math.Round(perMailbox.Sum(x => x.ArchiveSizeGb ?? 0), 2),
                    perMailbox.Count);
            })
            .ToList();

        int healthy = 0, warning = 0, critical = 0, overQuota = 0, unlimited = 0;
        int inactive90 = 0, licenseGaps = 0, noPolicy = 0, archiveCount = 0, totalDelegations = 0;
        double primaryGb = 0, archiveGb = 0;

        int b0 = 0, b50 = 0, b75 = 0, b85 = 0, b94 = 0, b100 = 0, bUnl = 0;
        int act7 = 0, act30 = 0, act90 = 0, actOld = 0, actUnknown = 0;

        foreach (var mb in filtered)
        {
            var status = MailboxStatusCalculator.CalculateHealthStatus(mb.QuotaGb, mb.UsagePercent, warn, crit);
            switch (status)
            {
                case MailboxHealthStatus.Healthy: healthy++; break;
                case MailboxHealthStatus.Warning: warning++; break;
                case MailboxHealthStatus.Critical: critical++; break;
                case MailboxHealthStatus.OverQuota: overQuota++; break;
                case MailboxHealthStatus.Unlimited: unlimited++; break;
            }

            primaryGb += mb.TotalGb;
            archiveGb += mb.ArchiveSizeGb ?? 0;
            if (mb.ArchiveEnabled == true) archiveCount++;
            totalDelegations += mb.Permissions.Count;

            if (mb.LicenseRequired == true && mb.HasLicense == false) licenseGaps++;
            if (string.IsNullOrWhiteSpace(mb.RetentionPolicy)) noPolicy++;

            // Quota distribution
            if (mb.QuotaGb is null || mb.QuotaGb <= 0) bUnl++;
            else if ((mb.UsagePercent ?? 0) >= 100) b100++;
            else if ((mb.UsagePercent ?? 0) >= crit) b94++;
            else if ((mb.UsagePercent ?? 0) >= warn) b85++;
            else if ((mb.UsagePercent ?? 0) >= 75) b75++;
            else if ((mb.UsagePercent ?? 0) >= 50) b50++;
            else b0++;

            // Logon activity
            var days = MailboxStatusCalculator.DaysSince(mb.LastLogonTime ?? mb.LastActivityDate, now);
            if (days is null) { actUnknown++; inactive90++; }
            else if (days <= 7) act7++;
            else if (days <= 30) act30++;
            else if (days < 90) act90++;
            else { actOld++; inactive90++; }
        }

        var topConsumers = filtered
            .OrderByDescending(m => m.TotalGb)
            .Take(8)
            .Select(m => new TopConsumerDto(
                m.ExchangeGuid,
                m.DisplayName,
                m.PrimarySmtpAddress,
                Math.Round(m.TotalGb, 2),
                m.QuotaGb,
                m.UsagePercent,
                MailboxStatusCalculator.CalculateHealthStatus(m.QuotaGb, m.UsagePercent, warn, crit).ToString()))
            .ToList();

        var collectionHealth = await GetCollectionHealthAsync(cancellationToken);

        var signals = new List<OperationalSignalDto>();
        if (overQuota > 0)
            signals.Add(new OperationalSignalDto("Over-quota mailboxes", $"{overQuota} mailbox(es) exceed 100% quota and may stop receiving mail.", "crit", "/thresholds"));
        if (critical > 0)
            signals.Add(new OperationalSignalDto("Critical quota pressure", $"{critical} mailbox(es) are at or above {crit:F0}% quota usage.", "crit", "/thresholds"));
        if (licenseGaps > 0)
            signals.Add(new OperationalSignalDto("Licensing gaps", $"{licenseGaps} mailbox(es) require a license but have none assigned.", "warn", "/licensing"));
        if (noPolicy > 0)
            signals.Add(new OperationalSignalDto("Missing retention policy", $"{noPolicy} mailbox(es) have no MRM retention policy assigned.", "warn", "/retention"));
        if (inactive90 > 0)
            signals.Add(new OperationalSignalDto("Dormant mailboxes (90+ days)", $"{inactive90} mailbox(es) have no recorded logon/activity in 90+ days.", "info", "/reports"));
        if (signals.Count == 0)
            signals.Add(new OperationalSignalDto("All operational checks healthy", "No critical quota, licensing, or retention gaps detected in this scope.", "ok", null));

        var response = new OverviewResponse(
            now,
            scope?.Id ?? "all",
            scope?.Name ?? "All Mailboxes",
            warn,
            crit,
            collectionHealth,
            new OverviewKpisDto(
                filtered.Count,
                Math.Round(primaryGb, 2),
                Math.Round(archiveGb, 2),
                Math.Round(primaryGb + archiveGb, 2),
                archiveCount,
                warning + critical + overQuota,
                warning,
                critical,
                overQuota,
                unlimited,
                inactive90,
                licenseGaps,
                noPolicy,
                totalDelegations,
                trend.TakeLast(14).Select(t => Math.Round(t.PrimaryGb + t.ArchiveGb, 2)).ToList()),
            new HealthBreakdownDto(healthy, warning, critical, overQuota, unlimited),
            trend,
            [
                new BucketCountDto("0-49%", b0, "ok"),
                new BucketCountDto("50-74%", b50, "ok"),
                new BucketCountDto("75-84%", b75, "info"),
                new BucketCountDto($"85-{crit - 1:F0}%", b85, "warn"),
                new BucketCountDto($"{crit:F0}-99%", b94, "crit"),
                new BucketCountDto("100%+", b100, "over"),
                new BucketCountDto("Unlimited", bUnl, "unl")
            ],
            topConsumers,
            [
                new BucketCountDto("<= 7 days", act7, "ok"),
                new BucketCountDto("8-30 days", act30, "info"),
                new BucketCountDto("31-89 days", act90, "warn"),
                new BucketCountDto("90+ days", actOld, "crit"),
                new BucketCountDto("Unknown", actUnknown, "muted")
            ],
            signals,
            storageProvider.ProviderName);

        await TrySetCachedAsync(cacheKey, response, TimeSpan.FromMinutes(2), cancellationToken);
        return response;
    }

    public async Task<PagedResponse<MailboxSummaryDto>> GetMailboxesAsync(
        string? scopeId,
        string? searchQuery,
        string? statusFilter,
        string? sortBy,
        string? sortDir,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 5, 250);

        var cfg = options.Value;
        var scope = await ResolveScopeAsync(scopeId, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        var records = await db.Mailboxes
            .AsNoTracking()
            .Include(m => m.Permissions)
            .ToListAsync(cancellationToken);

        var summaries = records
            .Where(m => ScopeEvaluationEngine.MatchesScope(m, scope) && ScopeEvaluationEngine.MatchesSearch(m, searchQuery))
            .Select(m => MapSummary(m, cfg.Thresholds.WarningPercent, cfg.Thresholds.CriticalPercent, now))
            .ToList();

        if (!string.IsNullOrWhiteSpace(statusFilter) && !statusFilter.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            summaries = summaries
                .Where(s => s.HealthStatus.Equals(statusFilter, StringComparison.OrdinalIgnoreCase) ||
                            (statusFilter.Equals("attention", StringComparison.OrdinalIgnoreCase) &&
                             s.HealthStatus is "Warning" or "Critical" or "OverQuota"))
                .ToList();
        }

        var descending = string.Equals(sortDir, "desc", StringComparison.OrdinalIgnoreCase);
        IEnumerable<MailboxSummaryDto> sorted = (sortBy?.ToLowerInvariant()) switch
        {
            "name" or "displayname" => descending
                ? summaries.OrderByDescending(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
                : summaries.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase),
            "smtp" or "primarysmtpaddress" => descending
                ? summaries.OrderByDescending(m => m.PrimarySmtpAddress, StringComparer.OrdinalIgnoreCase)
                : summaries.OrderBy(m => m.PrimarySmtpAddress, StringComparer.OrdinalIgnoreCase),
            "size" or "totalgb" => descending
                ? summaries.OrderByDescending(m => m.TotalGb)
                : summaries.OrderBy(m => m.TotalGb),
            "items" or "itemcount" => descending
                ? summaries.OrderByDescending(m => m.ItemCount)
                : summaries.OrderBy(m => m.ItemCount),
            "archive" or "archivesizegb" => descending
                ? summaries.OrderByDescending(m => m.ArchiveSizeGb ?? -1)
                : summaries.OrderBy(m => m.ArchiveSizeGb ?? double.MaxValue),
            "inactive" or "daysinactive" => descending
                ? summaries.OrderByDescending(m => m.DaysInactive ?? -1)
                : summaries.OrderBy(m => m.DaysInactive ?? int.MaxValue),
            "permissions" => descending
                ? summaries.OrderByDescending(m => m.PermissionCount)
                : summaries.OrderBy(m => m.PermissionCount),
            _ => descending
                ? summaries.OrderByDescending(m => m.UsagePercent ?? -1).ThenByDescending(m => m.TotalGb)
                : summaries.OrderBy(m => m.UsagePercent ?? double.MaxValue).ThenBy(m => m.TotalGb)
        };

        var orderedList = sorted.ToList();
        var total = orderedList.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        var paged = orderedList.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return new PagedResponse<MailboxSummaryDto>(paged, total, page, pageSize, totalPages);
    }

    public async Task<MailboxDetailDto?> GetMailboxDetailAsync(Guid exchangeGuid, CancellationToken cancellationToken = default)
    {
        var mb = await db.Mailboxes
            .AsNoTracking()
            .Include(m => m.Samples)
            .Include(m => m.Permissions)
            .Include(m => m.RetentionPolicyHistory)
            .Include(m => m.LicenseAssignmentHistory)
            .AsSplitQuery()
            .FirstOrDefaultAsync(m => m.ExchangeGuid == exchangeGuid, cancellationToken);

        if (mb is null)
            return null;

        var cfg = options.Value;
        var summary = MapSummary(mb, cfg.Thresholds.WarningPercent, cfg.Thresholds.CriticalPercent, DateTimeOffset.UtcNow);

        var licensing = new MailboxLicensingDto(
            mb.RecipientTypeDetails,
            mb.IsSharedMailbox,
            mb.SkuAssigned,
            ReportBuilder.DeserializeStringList(mb.PersistedCapabilitiesJson),
            mb.ArchiveStatus,
            mb.IsInactiveMailbox,
            mb.LicenseRequired,
            mb.HasLicense,
            mb.LicenseType,
            ReportBuilder.DeserializeStringList(mb.LicenseTypesJson),
            mb.IsLicenseCompliant,
            mb.LicenseRequirementReason);

        var retention = new MailboxRetentionDto(
            mb.RetentionPolicy,
            mb.RetentionHoldEnabled,
            mb.LitigationHoldEnabled,
            mb.LitigationHoldDurationDays,
            ReportBuilder.DeserializeStringList(mb.InPlaceHoldsJson),
            mb.SingleItemRecoveryEnabled,
            mb.RetainDeletedItemsFor);

        var maintenance = mb.CleanupStatus is not null || mb.LastCleanupSuccessUtc is not null
            ? new MailboxMaintenanceDto(
                mb.LastCleanupAttemptUtc,
                mb.LastCleanupSuccessUtc,
                mb.CleanupStatus,
                mb.DaysSinceSuccessfulCleanup,
                mb.CleanupVersion,
                mb.LastProcessedBy,
                mb.CorrelationId,
                mb.MaintenanceNotes)
            : null;

        var samples = mb.Samples
            .OrderBy(s => s.TimestampUtc)
            .Select(s => new MailboxSampleDto(
                s.TimestampUtc, s.SizeGb, s.ItemCount, s.QuotaGb, s.UsagePercent,
                s.LastLogonTime, s.LastActivityDate, s.ArchiveEnabled, s.ArchiveSizeGb,
                s.ArchiveItemCount, s.PermissionCount, s.DataSource))
            .ToList();

        var permissions = mb.Permissions
            .OrderBy(p => p.DelegateUser, StringComparer.OrdinalIgnoreCase)
            .Select(p => new MailboxPermissionDto(
                mb.ExchangeGuid, mb.DisplayName, mb.PrimarySmtpAddress, p.DelegateUser,
                p.PermissionKind.ToString(), ReportBuilder.DeserializeStringList(p.AccessRightsJson),
                p.IsInherited, p.Deny))
            .ToList();

        var policyChanges = mb.RetentionPolicyHistory
            .OrderByDescending(r => r.TimestampUtc)
            .Select(r => new RetentionPolicyChangeDto(r.TimestampUtc, r.RetentionPolicy))
            .ToList();

        var licenseChanges = mb.LicenseAssignmentHistory
            .OrderByDescending(l => l.TimestampUtc)
            .Select(l => new LicenseAssignmentChangeDto(l.TimestampUtc, l.HasLicense, l.LicenseRequired, l.LicenseType))
            .ToList();

        return new MailboxDetailDto(summary, licensing, retention, maintenance, samples, permissions, policyChanges, licenseChanges);
    }

    public async Task<IReadOnlyList<MailboxPermissionDto>> GetPermissionsAsync(
        string? scopeId,
        string? searchQuery,
        CancellationToken cancellationToken = default)
    {
        var scope = await ResolveScopeAsync(scopeId, cancellationToken);
        var mailboxes = await db.Mailboxes
            .AsNoTracking()
            .Include(m => m.Permissions)
            .ToListAsync(cancellationToken);

        var rows = new List<MailboxPermissionDto>();
        foreach (var mb in mailboxes.Where(m => ScopeEvaluationEngine.MatchesScope(m, scope)))
        {
            foreach (var p in mb.Permissions)
            {
                if (!string.IsNullOrWhiteSpace(searchQuery))
                {
                    var matchMailbox = ScopeEvaluationEngine.MatchesSearch(mb, searchQuery);
                    var matchDelegate = searchQuery.Contains('*') || searchQuery.Contains('?') || searchQuery.StartsWith("re:", StringComparison.OrdinalIgnoreCase)
                        ? ScopeEvaluationEngine.MatchesPattern(p.DelegateUser, searchQuery)
                        : p.DelegateUser.Contains(searchQuery.Trim(), StringComparison.OrdinalIgnoreCase);

                    if (!matchMailbox && !matchDelegate)
                        continue;
                }

                rows.Add(new MailboxPermissionDto(
                    mb.ExchangeGuid,
                    mb.DisplayName,
                    mb.PrimarySmtpAddress,
                    p.DelegateUser,
                    p.PermissionKind.ToString(),
                    ReportBuilder.DeserializeStringList(p.AccessRightsJson),
                    p.IsInherited,
                    p.Deny));
            }
        }

        return rows.OrderBy(r => r.DelegateUser, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.MailboxDisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<AccessMapResponse> GetAccessMapAsync(
        string? scopeId,
        string? searchQuery,
        CancellationToken cancellationToken = default)
    {
        var permissions = await GetPermissionsAsync(scopeId, searchQuery, cancellationToken);
        var mailboxesByGuid = await db.Mailboxes.AsNoTracking().ToDictionaryAsync(m => m.ExchangeGuid, cancellationToken);

        var principals = permissions
            .GroupBy(p => p.DelegateUser, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var links = g.GroupBy(x => x.ExchangeGuid)
                    .Select(mg =>
                    {
                        var first = mg.First();
                        mailboxesByGuid.TryGetValue(mg.Key, out var mb);
                        return new AccessMapLinkDto(
                            mg.Key,
                            first.MailboxDisplayName,
                            first.MailboxSmtpAddress,
                            mb?.Alias,
                            mg.Select(x => x.PermissionKind).Distinct().ToList(),
                            mg.SelectMany(x => x.AccessRights).Distinct().ToList());
                    })
                    .OrderBy(l => l.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return new AccessMapPrincipalDto(
                    g.Key,
                    links.Count,
                    g.Count(x => x.PermissionKind == nameof(PermissionKind.FullAccess)),
                    g.Count(x => x.PermissionKind == nameof(PermissionKind.SendAs)),
                    g.Count(x => x.PermissionKind == nameof(PermissionKind.SendOnBehalf)),
                    links);
            })
            .OrderByDescending(p => p.MailboxCount)
            .ThenBy(p => p.DelegateUser, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var distinctMailboxes = permissions.Select(p => p.ExchangeGuid).Distinct().Count();
        return new AccessMapResponse(principals.Count, permissions.Count, distinctMailboxes, principals);
    }

    public async Task<ThresholdReportResponse> GetThresholdsAsync(
        string? scopeId,
        double? warningOverride,
        double? criticalOverride,
        CancellationToken cancellationToken = default)
    {
        var cfg = options.Value;
        var warn = warningOverride ?? cfg.Thresholds.WarningPercent;
        var crit = criticalOverride ?? cfg.Thresholds.CriticalPercent;
        var scope = await ResolveScopeAsync(scopeId, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        var records = await db.Mailboxes.AsNoTracking().Include(m => m.Permissions).ToListAsync(cancellationToken);
        var summaries = records
            .Where(m => ScopeEvaluationEngine.MatchesScope(m, scope))
            .Select(m => MapSummary(m, warn, crit, now))
            .Where(s => s.HealthStatus is "Warning" or "Critical" or "OverQuota")
            .OrderByDescending(s => s.UsagePercent ?? 0)
            .ToList();

        var alertStates = await db.AlertStates
            .AsNoTracking()
            .OrderByDescending(a => a.LastTransitionUtc)
            .Take(100)
            .Select(a => new AlertStateDto(
                a.ExchangeGuid, a.DisplayName, a.PrimarySmtpAddress,
                a.LastSeverity.ToString(), a.LastUsagePercent, a.LastTransitionUtc, a.LastEvaluatedUtc))
            .ToListAsync(cancellationToken);

        return new ThresholdReportResponse(
            warn,
            crit,
            summaries.Count(s => s.HealthStatus == "OverQuota"),
            summaries.Count(s => s.HealthStatus == "Critical"),
            summaries.Count(s => s.HealthStatus == "Warning"),
            summaries,
            alertStates);
    }

    public async Task<LicensingReportResponse> GetLicensingAsync(string? scopeId, CancellationToken cancellationToken = default)
    {
        var cfg = options.Value;
        var scope = await ResolveScopeAsync(scopeId, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        var records = await db.Mailboxes.AsNoTracking().Include(m => m.Permissions).ToListAsync(cancellationToken);
        var filtered = records.Where(m => ScopeEvaluationEngine.MatchesScope(m, scope)).ToList();
        var summaries = filtered
            .Select(m => MapSummary(m, cfg.Thresholds.WarningPercent, cfg.Thresholds.CriticalPercent, now))
            .OrderBy(s => s.IsLicenseCompliant == false ? 0 : s.IsLicenseCompliant is null ? 1 : 2)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var gaps = filtered.Count(m => m.LicenseRequired == true && m.HasLicense == false);
        var compliant = filtered.Count(m => m.LicenseRequired == false || m.HasLicense == true);
        var unknown = filtered.Count - gaps - compliant;
        var shared = filtered.Count(m => m.IsSharedMailbox == true);
        var licensed = filtered.Count(m => m.HasLicense == true);

        return new LicensingReportResponse(
            filtered.Count,
            compliant,
            gaps,
            unknown,
            shared,
            licensed,
            [
                new BucketCountDto("Compliant", compliant, "ok"),
                new BucketCountDto("License Gap", gaps, "crit"),
                new BucketCountDto("Unknown (Graph/Legacy)", unknown, "muted")
            ],
            summaries);
    }

    public async Task<RetentionReportResponse> GetRetentionAsync(string? scopeId, CancellationToken cancellationToken = default)
    {
        var cfg = options.Value;
        var scope = await ResolveScopeAsync(scopeId, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        var records = await db.Mailboxes.AsNoTracking().Include(m => m.Permissions).ToListAsync(cancellationToken);
        var filtered = records.Where(m => ScopeEvaluationEngine.MatchesScope(m, scope)).ToList();
        var summaries = filtered
            .Select(m => MapSummary(m, cfg.Thresholds.WarningPercent, cfg.Thresholds.CriticalPercent, now))
            .OrderBy(s => string.IsNullOrWhiteSpace(s.RetentionPolicy) ? 0 : 1)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var catalog = await db.RetentionPolicies.AsNoTracking().ToDictionaryAsync(p => p.Name, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var policies = filtered
            .Where(m => !string.IsNullOrWhiteSpace(m.RetentionPolicy))
            .GroupBy(m => m.RetentionPolicy!, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                catalog.TryGetValue(g.Key, out var entry);
                return new RetentionPolicySummaryDto(
                    g.Key,
                    g.Count(),
                    entry?.IsKnownPolicy,
                    entry?.IsDefaultPolicy,
                    entry?.RetentionId,
                    entry?.TagCount,
                    entry?.Comment);
            })
            .OrderByDescending(p => p.MailboxCount)
            .ToList();

        return new RetentionReportResponse(
            filtered.Count,
            filtered.Count(m => m.LitigationHoldEnabled == true),
            filtered.Count(m => m.RetentionHoldEnabled == true),
            filtered.Count(m => m.SingleItemRecoveryEnabled == true),
            filtered.Count(m => string.IsNullOrWhiteSpace(m.RetentionPolicy)),
            policies,
            summaries);
    }

    public async Task<IReadOnlyList<CollectionRunDto>> GetCollectionRunsAsync(int limit = 25, CancellationToken cancellationToken = default)
    {
        var runs = await db.CollectionRuns
            .AsNoTracking()
            .Include(r => r.Steps)
            .OrderByDescending(r => r.StartedUtc)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken);

        return runs.Select(CollectionOrchestrator.MapRun).ToList();
    }

    public async Task<CollectionHealthDto> GetCollectionHealthAsync(CancellationToken cancellationToken = default)
    {
        var latest = await db.CollectionRuns
            .AsNoTracking()
            .Include(r => r.Steps)
            .OrderByDescending(r => r.StartedUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var staleThreshold = Math.Max(1, latest?.StaleAfterMinutes ?? options.Value.Monitoring.StaleAfterMinutes);
        if (latest is null)
        {
            return new CollectionHealthDto(
                "Unavailable", null, null, null, null, null, null,
                false, false, staleThreshold, 0, null, null, []);
        }

        var referenceTime = latest.CompletedUtc ?? latest.StartedUtc;
        var isStale = latest.Status is CollectionRunStatus.Succeeded or CollectionRunStatus.Partial &&
                      (DateTimeOffset.UtcNow - referenceTime).TotalMinutes > staleThreshold;

        var state = latest.Status switch
        {
            CollectionRunStatus.Running => "Running",
            CollectionRunStatus.Failed => "Failed",
            CollectionRunStatus.Partial => "Partial",
            _ => isStale ? "Stale" : "Fresh"
        };

        return new CollectionHealthDto(
            state,
            latest.RunId,
            latest.Collector.ToString(),
            latest.Status.ToString(),
            latest.StartedUtc,
            latest.CompletedUtc,
            latest.DurationSeconds,
            latest.IsTestData,
            isStale,
            staleThreshold,
            latest.MailboxesProcessed,
            latest.FailureSummary,
            latest.NotificationDeliveryStatus.ToString(),
            latest.Steps.OrderBy(s => s.Order)
                .Select(s => new CollectionStepDto(s.Name, s.Status, s.DurationSeconds, s.Detail))
                .ToList());
    }

    public async Task<ValidationReportDto> ValidateDataAsync(bool repair, bool cull, CancellationToken cancellationToken = default)
    {
        var query = repair || cull
            ? db.Mailboxes.Include(m => m.Samples)
            : db.Mailboxes.AsNoTracking().Include(m => m.Samples);

        var list = await query.ToListAsync(cancellationToken);
        var originalGuids = list.Select(m => m.ExchangeGuid).ToHashSet();

        var report = MailboxValidationEngine.Validate(
            list,
            repair: repair,
            cull: cull,
            maxHistorySamples: options.Value.Collection.MaxHistorySamples);

        if (repair || cull)
        {
            if (cull)
            {
                var remainingGuids = list.Select(m => m.ExchangeGuid).ToHashSet();
                var removedGuids = originalGuids.Except(remainingGuids).ToList();
                if (removedGuids.Count > 0)
                {
                    await db.Mailboxes.Where(m => removedGuids.Contains(m.ExchangeGuid)).ExecuteDeleteAsync(cancellationToken);
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        return report;
    }

    public async Task<DataExportResultDto> ExportReportAsync(
        string reportType,
        string format,
        string? scopeId,
        CancellationToken cancellationToken = default)
    {
        var effectiveScopeId = string.IsNullOrWhiteSpace(scopeId) ? "all" : scopeId.Trim();
        var scope = await ResolveScopeAsync(effectiveScopeId, cancellationToken);
        var cfg = options.Value;

        if (reportType.Equals("legacy-data", StringComparison.OrdinalIgnoreCase))
        {
            var mailboxes = (await db.Mailboxes.AsNoTracking().Include(m => m.Permissions).ToListAsync(cancellationToken))
                .Where(m => ScopeEvaluationEngine.MatchesScope(m, scope));
            var policies = await db.RetentionPolicies.AsNoTracking().ToListAsync(cancellationToken);
            return LegacyJsonMapper.ExportLegacyDataJson(mailboxes, policies);
        }

        if (reportType.Equals("legacy-history", StringComparison.OrdinalIgnoreCase))
        {
            var mailboxes = (await db.Mailboxes.AsNoTracking().Include(m => m.Permissions).Include(m => m.Samples).AsSplitQuery().ToListAsync(cancellationToken))
                .Where(m => ScopeEvaluationEngine.MatchesScope(m, scope));
            return LegacyJsonMapper.ExportLegacyHistoryJson(mailboxes);
        }

        var all = await db.Mailboxes.AsNoTracking().Include(m => m.Permissions).ToListAsync(cancellationToken);
        var filtered = all.Where(m => ScopeEvaluationEngine.MatchesScope(m, scope));
        var report = ReportBuilder.Build(reportType, filtered, cfg.Thresholds.WarningPercent, cfg.Thresholds.CriticalPercent);

        return format.Equals("json", StringComparison.OrdinalIgnoreCase)
            ? ReportBuilder.ExportJson(report, effectiveScopeId)
            : ReportBuilder.ExportCsv(report, effectiveScopeId);
    }

    private async Task<ScopeDefinition?> ResolveScopeAsync(string? scopeId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(scopeId) || scopeId.Equals("all", StringComparison.OrdinalIgnoreCase))
            return ScopeEvaluationEngine.DefaultScopes[0];

        var entity = await db.Scopes.AsNoTracking().FirstOrDefaultAsync(s => s.Id == scopeId, cancellationToken);
        if (entity is not null)
            return entity.ToDefinition();

        return ScopeEvaluationEngine.DefaultScopes
            .FirstOrDefault(s => s.Id.Equals(scopeId, StringComparison.OrdinalIgnoreCase));
    }

    private static MailboxSummaryDto MapSummary(MailboxRecord m, double warn, double crit, DateTimeOffset now)
    {
        var health = MailboxStatusCalculator.CalculateHealthStatus(m.QuotaGb, m.UsagePercent, warn, crit);
        var daysInactive = MailboxStatusCalculator.DaysSince(m.LastLogonTime ?? m.LastActivityDate, now);
        var lifetimeRate = MailboxStatusCalculator.CalculateLifetimeGbPerDay(m.TotalGb, m.ArchiveSizeGb, m.CreatedUtc, m.LatestSampleUtc);

        return new MailboxSummaryDto(
            m.ExchangeGuid,
            m.DisplayName,
            m.PrimarySmtpAddress,
            m.Alias,
            m.RecipientTypeDetails,
            Math.Round(m.TotalGb, 2),
            m.ItemCount,
            m.QuotaGb,
            m.UsagePercent,
            health.ToString(),
            m.ArchiveEnabled,
            m.ArchiveSizeGb,
            m.ArchiveItemCount,
            m.LastLogonTime,
            m.LastActivityDate,
            daysInactive,
            m.CreatedUtc,
            m.LatestSampleUtc,
            lifetimeRate,
            m.Permissions.Count,
            m.LicenseRequired,
            m.HasLicense,
            m.LicenseType,
            m.IsLicenseCompliant,
            m.RetentionPolicy,
            m.LitigationHoldEnabled,
            m.DataSource,
            m.ReportRefreshDate,
            ReportBuilder.DeserializeStringList(m.UnavailableFieldsJson));
    }

    private async Task<string> GetCacheVersionAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await cache.GetStringAsync(CollectionOrchestrator.CacheVersionKey, cancellationToken) ?? "v0";
        }
        catch
        {
            return "v0";
        }
    }

    private async Task<T?> TryGetCachedAsync<T>(string key, CancellationToken cancellationToken)
    {
        try
        {
            var json = await cache.GetStringAsync(key, cancellationToken);
            return string.IsNullOrEmpty(json) ? default : JsonSerializer.Deserialize<T>(json, CacheJsonOptions);
        }
        catch
        {
            return default;
        }
    }

    private async Task TrySetCachedAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        try
        {
            var json = JsonSerializer.Serialize(value, CacheJsonOptions);
            await cache.SetStringAsync(key, json, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, cancellationToken);
        }
        catch
        {
            // Cache write failures are non-fatal
        }
    }
}
