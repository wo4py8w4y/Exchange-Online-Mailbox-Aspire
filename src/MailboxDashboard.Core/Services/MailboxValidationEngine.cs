using MailboxDashboard.Core.Models;

namespace MailboxDashboard.Core.Services;

/// <summary>
/// Validates and optionally repairs/culls mailbox records and samples, matching the rules of
/// Test-MailboxDashboardJSON.ps1: over-quota (>100%) is a warning (never clamped), unlimited
/// quota (null) is valid, and ExchangeGuid uniqueness & timestamp integrity are strictly enforced.
/// </summary>
public static class MailboxValidationEngine
{
    public static ValidationReportDto Validate(
        IEnumerable<MailboxRecord> mailboxes,
        bool repair = false,
        bool cull = false,
        int maxHistorySamples = 365)
    {
        var list = mailboxes.ToList();
        var issues = new List<ValidationIssueDto>();
        var seenGuids = new HashSet<Guid>();
        var repairedCount = 0;
        var culledCount = 0;
        var totalSamples = 0;

        for (var i = list.Count - 1; i >= 0; i--)
        {
            var mb = list[i];

            if (mb.ExchangeGuid == Guid.Empty)
            {
                issues.Add(new ValidationIssueDto("Error", "MISSING_GUID", null, mb.PrimarySmtpAddress,
                    "Mailbox has an empty ExchangeGuid.", false));
                if (cull)
                {
                    list.RemoveAt(i);
                    culledCount++;
                }
                continue;
            }

            if (!seenGuids.Add(mb.ExchangeGuid))
            {
                issues.Add(new ValidationIssueDto("Error", "DUPLICATE_GUID", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                    $"Duplicate ExchangeGuid {mb.ExchangeGuid:D} detected.", false));
                if (cull)
                {
                    list.RemoveAt(i);
                    culledCount++;
                }
                continue;
            }

            if (string.IsNullOrWhiteSpace(mb.PrimarySmtpAddress))
            {
                issues.Add(new ValidationIssueDto("Error", "MISSING_SMTP", mb.ExchangeGuid, null,
                    "PrimarySmtpAddress is missing.", false));
            }

            if (string.IsNullOrWhiteSpace(mb.DisplayName))
            {
                issues.Add(new ValidationIssueDto("Error", "EMPTY_DISPLAY_NAME", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                    "DisplayName is empty.", true));
                if (repair && !string.IsNullOrWhiteSpace(mb.PrimarySmtpAddress))
                {
                    mb.DisplayName = mb.PrimarySmtpAddress.Split('@')[0];
                    repairedCount++;
                }
            }

            if (mb.TotalGb < 0)
            {
                issues.Add(new ValidationIssueDto("Error", "NEGATIVE_SIZE", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                    $"TotalGb ({mb.TotalGb}) cannot be negative.", true));
                if (repair)
                {
                    mb.TotalGb = 0;
                    repairedCount++;
                }
            }

            if (mb.ItemCount < 0)
            {
                issues.Add(new ValidationIssueDto("Error", "NEGATIVE_ITEMS", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                    $"ItemCount ({mb.ItemCount}) cannot be negative.", true));
                if (repair)
                {
                    mb.ItemCount = 0;
                    repairedCount++;
                }
            }

            if (mb.QuotaGb is <= 0)
            {
                issues.Add(new ValidationIssueDto("Error", "ZERO_OR_NEGATIVE_QUOTA", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                    $"QuotaGb ({mb.QuotaGb}) must be positive or null (unlimited).", true));
                if (repair)
                {
                    mb.QuotaGb = null;
                    mb.UsagePercent = null;
                    repairedCount++;
                }
            }
            else if (mb.QuotaGb is > 0)
            {
                var expectedUsage = MailboxStatusCalculator.CalculateUsagePercent(mb.TotalGb, mb.QuotaGb);
                if (expectedUsage is not null &&
                    (mb.UsagePercent is null || Math.Abs(mb.UsagePercent.Value - expectedUsage.Value) > 0.5))
                {
                    issues.Add(new ValidationIssueDto("Error", "USAGE_DRIFT", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                        $"UsagePercent ({mb.UsagePercent}) disagrees with Size/Quota ({expectedUsage}%).", true));
                    if (repair)
                    {
                        mb.UsagePercent = expectedUsage;
                        repairedCount++;
                    }
                }

                // Deliberately reported as warning, never error or clamped
                if ((mb.UsagePercent ?? expectedUsage) >= 100.0)
                {
                    issues.Add(new ValidationIssueDto("Warning", "OVER_QUOTA", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                        $"Mailbox is over quota at {mb.UsagePercent ?? expectedUsage:F1}% ({mb.TotalGb:F2} GB / {mb.QuotaGb:F2} GB).", false));
                }
            }

            if (mb.Samples.Count == 0)
            {
                issues.Add(new ValidationIssueDto("Error", "NO_SAMPLES", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                    "Mailbox has no history samples.", false));
                if (cull)
                {
                    list.RemoveAt(i);
                    culledCount++;
                    continue;
                }
            }
            else
            {
                var seenTimestamps = new HashSet<long>();
                for (var s = mb.Samples.Count - 1; s >= 0; s--)
                {
                    var sample = mb.Samples[s];
                    if (sample.TimestampUtc == default)
                    {
                        issues.Add(new ValidationIssueDto("Error", "INVALID_SAMPLE_TIMESTAMP", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                            "Sample has an invalid TimestampUtc.", false));
                        if (cull)
                        {
                            mb.Samples.RemoveAt(s);
                            culledCount++;
                        }
                        continue;
                    }

                    if (!seenTimestamps.Add(sample.TimestampUtc.UtcTicks))
                    {
                        issues.Add(new ValidationIssueDto("Error", "DUPLICATE_SAMPLE_TIMESTAMP", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                            $"Duplicate sample timestamp {sample.TimestampUtc:O}.", true));
                        if (repair || cull)
                        {
                            mb.Samples.RemoveAt(s);
                            repairedCount++;
                        }
                        continue;
                    }

                    if (sample.SizeGb < 0)
                    {
                        issues.Add(new ValidationIssueDto("Error", "NEGATIVE_SAMPLE_SIZE", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                            $"Sample SizeGb ({sample.SizeGb}) is negative.", true));
                        if (repair)
                        {
                            sample.SizeGb = 0;
                            repairedCount++;
                        }
                    }

                    if (sample.QuotaGb is > 0)
                    {
                        var expectedSampleUsage = MailboxStatusCalculator.CalculateUsagePercent(sample.SizeGb, sample.QuotaGb);
                        if (expectedSampleUsage is not null &&
                            (sample.UsagePercent is null || Math.Abs(sample.UsagePercent.Value - expectedSampleUsage.Value) > 0.5))
                        {
                            issues.Add(new ValidationIssueDto("Error", "SAMPLE_USAGE_DRIFT", mb.ExchangeGuid, mb.PrimarySmtpAddress,
                                $"Sample UsagePercent ({sample.UsagePercent}) disagrees with calculated ({expectedSampleUsage}%).", true));
                            if (repair)
                            {
                                sample.UsagePercent = expectedSampleUsage;
                                repairedCount++;
                            }
                        }
                    }
                }

                if (repair && mb.Samples.Count > maxHistorySamples)
                {
                    mb.Samples = mb.Samples
                        .OrderBy(x => x.TimestampUtc)
                        .TakeLast(maxHistorySamples)
                        .ToList();
                    repairedCount++;
                }

                totalSamples += mb.Samples.Count;
            }
        }

        var errorCount = issues.Count(i => i.Severity == "Error");
        var warningCount = issues.Count(i => i.Severity == "Warning");

        return new ValidationReportDto(
            DateTimeOffset.UtcNow,
            list.Count,
            totalSamples,
            errorCount,
            warningCount,
            errorCount == 0,
            issues,
            repairedCount,
            culledCount);
    }
}
