using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailboxDashboard.Core.Models;

namespace MailboxDashboard.Core.Services;

public sealed record TabularReport(
    string ReportType,
    string Title,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>
/// Builds capacity, activity, licensing, permissions, and retention reports in CSV or JSON
/// with SHA-256 verification hashes, matching Web/modern/reporting.js.
/// </summary>
public static class ReportBuilder
{
    public static TabularReport Build(
        string reportType,
        IEnumerable<MailboxRecord> mailboxes,
        double warningPercent = MailboxStatusCalculator.DefaultWarningPercent,
        double criticalPercent = MailboxStatusCalculator.DefaultCriticalPercent,
        DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var list = mailboxes.ToList();

        return reportType.ToLowerInvariant() switch
        {
            "capacity" => new TabularReport(
                "capacity",
                "Mailbox capacity",
                ["Mailbox", "SMTP address", "Type", "Primary GB", "Archive GB", "Quota GB", "Usage percent", "Status"],
                list.OrderByDescending(m => m.UsagePercent ?? -1)
                    .Select(m => (IReadOnlyList<string>)
                    [
                        m.DisplayName,
                        m.PrimarySmtpAddress,
                        m.RecipientTypeDetails ?? "Unknown",
                        m.TotalGb.ToString("F2", CultureInfo.InvariantCulture),
                        m.ArchiveSizeGb?.ToString("F2", CultureInfo.InvariantCulture) ?? "",
                        m.QuotaGb?.ToString("F2", CultureInfo.InvariantCulture) ?? "",
                        m.UsagePercent?.ToString("F2", CultureInfo.InvariantCulture) ?? "",
                        MailboxStatusCalculator.CalculateHealthStatus(m.QuotaGb, m.UsagePercent, warningPercent, criticalPercent).ToString()
                    ])
                    .ToList()),

            "activity" => new TabularReport(
                "activity",
                "Mailbox activity",
                ["Mailbox", "SMTP address", "Last logon UTC", "Days inactive", "Status"],
                list.OrderByDescending(m => MailboxStatusCalculator.DaysSince(m.LastLogonTime, now) ?? int.MaxValue)
                    .Select(m =>
                    {
                        var days = MailboxStatusCalculator.DaysSince(m.LastLogonTime, now);
                        return (IReadOnlyList<string>)
                        [
                            m.DisplayName,
                            m.PrimarySmtpAddress,
                            m.LastLogonTime?.ToString("O", CultureInfo.InvariantCulture) ?? "",
                            days?.ToString(CultureInfo.InvariantCulture) ?? "",
                            MailboxStatusCalculator.CalculateHealthStatus(m.QuotaGb, m.UsagePercent, warningPercent, criticalPercent).ToString()
                        ];
                    })
                    .ToList()),

            "licensing" => new TabularReport(
                "licensing",
                "Mailbox licensing",
                ["Mailbox", "SMTP address", "Mailbox type", "License required", "License assigned", "License type", "Compliance"],
                list.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .Select(m =>
                    {
                        var compliance = m.LicenseRequired == true && m.HasLicense == false
                            ? "Gap"
                            : m.LicenseRequired == false || m.HasLicense == true
                                ? "Compliant"
                                : "Unknown";
                        return (IReadOnlyList<string>)
                        [
                            m.DisplayName,
                            m.PrimarySmtpAddress,
                            m.RecipientTypeDetails ?? "Unknown",
                            m.LicenseRequired?.ToString() ?? "Unknown",
                            m.HasLicense?.ToString() ?? "Unknown",
                            m.LicenseType ?? "",
                            compliance
                        ];
                    })
                    .ToList()),

            "permissions" => new TabularReport(
                "permissions",
                "Mailbox permissions",
                ["Mailbox", "SMTP address", "Delegate", "Permission kind", "Access rights", "Inherited", "Deny"],
                list.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(m => m.Permissions.Select(p => (IReadOnlyList<string>)
                    [
                        m.DisplayName,
                        m.PrimarySmtpAddress,
                        p.DelegateUser,
                        p.PermissionKind.ToString(),
                        string.Join("; ", DeserializeStringList(p.AccessRightsJson)),
                        p.IsInherited.ToString(),
                        p.Deny.ToString()
                    ]))
                    .ToList()),

            "retention" => new TabularReport(
                "retention",
                "Retention and holds",
                ["Mailbox", "SMTP address", "Retention policy", "Litigation hold", "Retention hold", "Single item recovery"],
                list.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .Select(m => (IReadOnlyList<string>)
                    [
                        m.DisplayName,
                        m.PrimarySmtpAddress,
                        m.RetentionPolicy ?? "",
                        m.LitigationHoldEnabled?.ToString() ?? "Unknown",
                        m.RetentionHoldEnabled?.ToString() ?? "Unknown",
                        m.SingleItemRecoveryEnabled?.ToString() ?? "Unknown"
                    ])
                    .ToList()),

            _ => throw new ArgumentOutOfRangeException(nameof(reportType), $"Unknown report type '{reportType}'.")
        };
    }

    public static DataExportResultDto ExportCsv(TabularReport report, string scopeId)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", report.Headers.Select(QuoteCsv)));
        foreach (var row in report.Rows)
        {
            sb.AppendLine(string.Join(",", row.Select(QuoteCsv)));
        }

        var content = sb.ToString();
        return WrapResult($"mailbox-{report.ReportType}-{scopeId}.csv", "text/csv; charset=utf-8", content);
    }

    public static DataExportResultDto ExportJson(TabularReport report, string scopeId)
    {
        var objects = report.Rows.Select(row =>
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < report.Headers.Count && i < row.Count; i++)
            {
                dict[report.Headers[i]] = row[i];
            }
            return dict;
        }).ToList();

        var payload = new
        {
            generatedUtc = DateTimeOffset.UtcNow,
            reportType = report.ReportType,
            title = report.Title,
            scope = scopeId,
            rowCount = objects.Count,
            rows = objects
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        return WrapResult($"mailbox-{report.ReportType}-{scopeId}.json", "application/json; charset=utf-8", json);
    }

    public static DataExportResultDto WrapResult(string fileName, string contentType, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return new DataExportResultDto(fileName, contentType, hash, bytes.LongLength, content);
    }

    private static string QuoteCsv(string? value)
    {
        var text = value ?? string.Empty;
        return $"\"{text.Replace("\"", "\"\"")}\"";
    }

    public static IReadOnlyList<string> DeserializeStringList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
