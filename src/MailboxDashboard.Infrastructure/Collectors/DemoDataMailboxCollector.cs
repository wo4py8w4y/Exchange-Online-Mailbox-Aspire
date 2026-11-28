using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Infrastructure.Collectors;

/// <summary>
/// Deterministic synthetic mailbox generator ported from New-MailboxDashboardTestData.ps1.
/// Produces healthy, warning, critical, over-quota, unlimited, and dormant mailboxes with
/// realistic multi-day growth curves, archives, typed delegations, licensing gaps, and holds.
/// </summary>
public sealed class DemoDataMailboxCollector(IOptions<MailboxDashboardOptions> options) : IMailboxCollector
{
    private static readonly string[] Departments =
    [
        "Finance", "Payroll", "Facilities", "Procurement", "Legal", "Records",
        "Service Desk", "Infrastructure", "Housing", "Projects", "Communications", "Fleet"
    ];

    private static readonly string[] Teams =
    [
        "Admin", "Support", "Enquiries", "Reporting", "Operations", "Shared",
        "Approvals", "Intake", "Archive", "Coordination"
    ];

    private static readonly string[] Sites =
    [
        "Brisbane", "Cairns", "Townsville", "Toowoomba", "Rockhampton", "Mackay"
    ];

    private static readonly string[][] AccessRightsPool =
    [
        ["FullAccess"],
        ["SendAs"],
        ["ReadPermission"],
        ["SendOnBehalf"]
    ];

    private static readonly double[] QuotaPool = [50, 50, 50, 100, 100, 25];

    public CollectorKind Kind => CollectorKind.Demo;

    public CollectorReadinessDto GetReadiness()
    {
        var cfg = options.Value.Collection;
        return new CollectorReadinessDto(
            Kind.ToString(),
            true,
            $"Ready to synthesize {cfg.DemoMailboxCount} mailboxes across {cfg.DemoHistoryDays} days (seed {cfg.DemoSeed}).",
            ["No external credentials required", "Produces deterministic ExchangeGuid keys"]);
    }

    public Task<CollectionPayload> CollectAsync(CollectionExecutionRequest request, CancellationToken cancellationToken = default)
    {
        var cfg = options.Value.Collection;
        var mailboxCount = Math.Clamp(request.DemoMailboxCount ?? cfg.DemoMailboxCount, 1, 5000);
        var days = Math.Clamp(request.DemoHistoryDays ?? cfg.DemoHistoryDays, 1, 365);
        var seed = request.DemoSeed ?? cfg.DemoSeed;
        var domain = string.IsNullOrWhiteSpace(cfg.DemoDomain) ? "contoso.com" : cfg.DemoDomain;

        var rng = new Random(seed);
        var nowUtc = DateTimeOffset.UtcNow;
        var startDate = new DateTimeOffset(nowUtc.UtcDateTime.Date.AddDays(-(days - 1)), TimeSpan.Zero);

        var mailboxes = new List<MailboxRecord>(mailboxCount);

        for (var i = 1; i <= mailboxCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dept = Pick(rng, Departments);
            var team = Pick(rng, Teams);
            var site = Pick(rng, Sites);
            var displayName = $"{dept} {team} {site}";
            var localPart = $"{dept.Replace(" ", "")}.{team}{i:D3}".ToLowerInvariant();
            var smtp = $"{localPart}@{domain}";
            var guid = CreateDeterministicGuid(seed, i);

            var roll = rng.Next(0, 100);
            var profile = roll switch
            {
                < 4 => "over-quota",
                < 10 => "critical",
                < 20 => "warning",
                < 24 => "unlimited",
                < 30 => "dormant",
                _ => "healthy"
            };

            double? quotaGb = profile == "unlimited" ? null : Pick(rng, QuotaPool);
            var startUsage = profile switch
            {
                "over-quota" => NextDouble(rng, 1.02, 1.45),
                "critical" => NextDouble(rng, 0.90, 0.97),
                "warning" => NextDouble(rng, 0.78, 0.89),
                "dormant" => NextDouble(rng, 0.01, 0.05),
                "unlimited" => NextDouble(rng, 0.10, 0.60),
                _ => NextDouble(rng, 0.05, 0.70)
            };

            var refQuota = quotaGb ?? 100.0;
            var archiveEnabled = rng.Next(0, 100) < 45;
            var isShared = i % 5 == 0;
            var recipientType = isShared ? "SharedMailbox" : "UserMailbox";
            var licenseRequired = !isShared;
            var hasLicense = licenseRequired && (i % 7 != 0);

            var dailyGrowthFactor = profile switch
            {
                "dormant" => NextDouble(rng, 0.0, 0.0002),
                "over-quota" => NextDouble(rng, 0.0002, 0.0010),
                "critical" => NextDouble(rng, 0.0001, 0.0008),
                "warning" => NextDouble(rng, 0.0002, 0.0012),
                _ => NextDouble(rng, 0.0003, 0.0030)
            };

            var sizeGb = Math.Round(refQuota * startUsage, 2);
            var dailyGrowthGb = Math.Round(refQuota * dailyGrowthFactor, 3);
            long itemCount = rng.Next(500, 90000);
            var archiveSizeGb = archiveEnabled ? NextDouble(rng, 0.5, 40.0) : 0.0;
            long archiveItemCount = archiveEnabled ? rng.Next(1000, 200000) : 0;
            var lastLogonDays = profile == "dormant" ? rng.Next(120, 900) : rng.Next(0, 14);
            var createdUtc = nowUtc.AddDays(-rng.Next(365, 3650));

            var permissions = BuildPermissions(rng, guid, i, domain);
            var samples = new List<MailboxSample>(days);

            for (var day = 0; day < days; day++)
            {
                var timestamp = startDate.AddDays(day);
                var jitter = NextDouble(rng, -0.02, 0.02);
                sizeGb = Math.Max(0.01, sizeGb + dailyGrowthGb + jitter);
                itemCount = Math.Max(1, itemCount + rng.Next(-40, 260));

                if (archiveEnabled)
                {
                    archiveSizeGb = Math.Max(0, archiveSizeGb + NextDouble(rng, -0.02, 0.12));
                    archiveItemCount += rng.Next(0, 120);
                }

                var roundedSize = Math.Round(sizeGb, 2);
                var usagePercent = MailboxStatusCalculator.CalculateUsagePercent(roundedSize, quotaGb);
                var lastLogon = day == days - 1
                    ? timestamp.AddDays(-lastLogonDays)
                    : timestamp.AddDays(-1);

                samples.Add(new MailboxSample
                {
                    ExchangeGuid = guid,
                    TimestampUtc = timestamp,
                    SizeGb = roundedSize,
                    ItemCount = itemCount,
                    PermissionCount = permissions.Count,
                    QuotaGb = quotaGb,
                    UsagePercent = usagePercent,
                    LastLogonTime = lastLogon,
                    LastActivityDate = lastLogon,
                    ArchiveEnabled = archiveEnabled,
                    ArchiveSizeGb = Math.Round(archiveSizeGb, 2),
                    ArchiveItemCount = archiveItemCount,
                    DataSource = "Demo"
                });
            }

            var latest = samples[^1];
            var retentionPolicy = profile == "dormant"
                ? "Default MRM Policy"
                : i % 11 == 0
                    ? null
                    : "Standard MRM Policy";

            var record = new MailboxRecord
            {
                ExchangeGuid = guid,
                PrimarySmtpAddress = smtp,
                DisplayName = displayName,
                Alias = localPart,
                RecipientTypeDetails = recipientType,
                CreatedUtc = createdUtc,
                LatestSampleUtc = latest.TimestampUtc,
                TotalGb = latest.SizeGb,
                ItemCount = latest.ItemCount,
                QuotaGb = latest.QuotaGb,
                UsagePercent = latest.UsagePercent,
                LastLogonTime = latest.LastLogonTime,
                LastActivityDate = latest.LastActivityDate,
                ArchiveEnabled = latest.ArchiveEnabled,
                ArchiveSizeGb = latest.ArchiveSizeGb,
                ArchiveItemCount = latest.ArchiveItemCount,
                DataSource = "Demo",

                IsSharedMailbox = isShared,
                SkuAssigned = hasLicense,
                PersistedCapabilitiesJson = hasLicense ? "[\"EXO_P2\"]" : "[]",
                ArchiveStatus = archiveEnabled ? "Active" : "None",
                IsInactiveMailbox = false,
                LicenseRequired = licenseRequired,
                HasLicense = hasLicense,
                LicenseType = hasLicense ? "EXO_P2" : null,
                LicenseTypesJson = hasLicense ? "[\"EXO_P2\"]" : "[]",
                IsLicenseCompliant = !licenseRequired || hasLicense,
                LicenseRequirementReason = licenseRequired
                    ? "User mailbox requires Exchange Online license."
                    : "Shared mailbox under 50 GB does not require a license.",

                RetentionPolicy = retentionPolicy,
                RetentionHoldEnabled = i % 19 == 0,
                LitigationHoldEnabled = profile == "over-quota" || i % 13 == 0,
                LitigationHoldDurationDays = profile == "over-quota" || i % 13 == 0 ? 365 : null,
                InPlaceHoldsJson = profile == "over-quota" ? "[\"mbx-hold-legal-01\"]" : "[]",
                SingleItemRecoveryEnabled = true,
                RetainDeletedItemsFor = "14.00:00:00",

                LastCleanupAttemptUtc = nowUtc.AddDays(-rng.Next(1, 30)),
                LastCleanupSuccessUtc = nowUtc.AddDays(-rng.Next(1, 30)),
                CleanupStatus = "Healthy",
                DaysSinceSuccessfulCleanup = rng.Next(1, 30),
                CleanupVersion = "2.0",
                LastProcessedBy = "Aspire.DemoCollector",

                Samples = samples,
                Permissions = permissions,
                RetentionPolicyHistory = retentionPolicy is not null
                    ? [new RetentionPolicyChange { ExchangeGuid = guid, TimestampUtc = startDate, RetentionPolicy = retentionPolicy }]
                    : [],
                LicenseAssignmentHistory =
                [
                    new LicenseAssignmentChange
                    {
                        ExchangeGuid = guid,
                        TimestampUtc = startDate,
                        HasLicense = hasLicense,
                        LicenseRequired = licenseRequired,
                        LicenseType = hasLicense ? "EXO_P2" : null
                    }
                ]
            };

            mailboxes.Add(record);
        }

        var policies = mailboxes
            .Where(m => !string.IsNullOrWhiteSpace(m.RetentionPolicy))
            .GroupBy(m => m.RetentionPolicy!)
            .Select(g => new RetentionPolicyCatalogEntry
            {
                Name = g.Key,
                IsKnownPolicy = true,
                IsDefaultPolicy = g.Key == "Default MRM Policy",
                MailboxCount = g.Count(),
                RetentionId = CreateDeterministicGuid(seed, g.Key.GetHashCode()).ToString("D"),
                TagCount = g.Key == "Default MRM Policy" ? 8 : 5,
                RetentionPolicyTagLinksJson = "[\"Deleted Items (30 days)\",\"Default 2 Year Move to Archive\",\"Recoverable Items 14 Days\"]",
                Comment = g.Key == "Default MRM Policy"
                    ? "Built-in Exchange Online default MRM retention policy."
                    : "Standard organizational retention policy."
            })
            .ToList();

        var payload = new CollectionPayload(
            CollectorKind.Demo,
            "Synthetic",
            IsTestData: true,
            PartialCollection: false,
            mailboxes,
            policies,
            []);

        return Task.FromResult(payload);
    }

    private static List<MailboxPermission> BuildPermissions(Random rng, Guid mailboxGuid, int index, string domain)
    {
        var roll = rng.Next(0, 100);
        var count = roll < 45 ? 0 : roll < 80 ? rng.Next(1, 5) : rng.Next(5, 16);
        if (index == 1) count = Math.Max(count, 3);
        if (count == 0) return [];

        var list = new List<MailboxPermission>(count);
        for (var i = 1; i <= count; i++)
        {
            string[] rights = index == 1 && i <= 3
                ? i switch { 1 => ["FullAccess"], 2 => ["SendAs"], _ => ["SendOnBehalf"] }
                : Pick(rng, AccessRightsPool);

            var team = Pick(rng, Teams).ToLowerInvariant();
            list.Add(new MailboxPermission
            {
                ExchangeGuid = mailboxGuid,
                DelegateUser = $"delegate{i:D2}.{team}@{domain}",
                PermissionKind = MailboxStatusCalculator.ClassifyPermission(rights),
                AccessRightsJson = JsonSerializer.Serialize(rights),
                IsInherited = false,
                Deny = false
            });
        }
        return list;
    }

    private static T Pick<T>(Random rng, T[] items) => items[rng.Next(0, items.Length)];

    private static double NextDouble(Random rng, double min, double max) => min + rng.NextDouble() * (max - min);

    private static Guid CreateDeterministicGuid(int seed, int index)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"mailbox-dashboard-demo:{seed}:{index}"));
        var guidBytes = new byte[16];
        Array.Copy(bytes, guidBytes, 16);
        return new Guid(guidBytes);
    }
}
