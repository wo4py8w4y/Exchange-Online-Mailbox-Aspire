namespace MailboxDashboard.Core.Models;

public enum MailboxHealthStatus
{
    Healthy,
    Warning,
    Critical,
    OverQuota,
    Unlimited
}

public enum CollectorKind
{
    Demo,
    MicrosoftGraph,
    ExchangeOnlinePowerShell,
    LegacyJsonImport
}

public enum CollectionRunStatus
{
    Running,
    Succeeded,
    Partial,
    Failed
}

public enum AlertSeverity
{
    Normal,
    Warning,
    Critical,
    OverQuota
}

public enum NotificationDeliveryStatus
{
    Disabled,
    Pending,
    SkippedTestData,
    NoChanges,
    WhatIf,
    Sent,
    Failed
}

public enum PermissionKind
{
    FullAccess,
    SendAs,
    SendOnBehalf,
    ReadPermission,
    Other
}

public static class MailboxStatusCalculator
{
    public const double DefaultWarningPercent = 85.0;
    public const double DefaultCriticalPercent = 94.0;

    public static MailboxHealthStatus CalculateHealthStatus(
        double? quotaGb,
        double? usagePercent,
        double warningPercent = DefaultWarningPercent,
        double criticalPercent = DefaultCriticalPercent)
    {
        if (quotaGb is null || quotaGb <= 0)
            return MailboxHealthStatus.Unlimited;

        var usage = usagePercent ?? 0;
        if (usage >= 100.0)
            return MailboxHealthStatus.OverQuota;
        if (usage >= criticalPercent)
            return MailboxHealthStatus.Critical;
        if (usage >= warningPercent)
            return MailboxHealthStatus.Warning;

        return MailboxHealthStatus.Healthy;
    }

    public static AlertSeverity ToAlertSeverity(MailboxHealthStatus status) => status switch
    {
        MailboxHealthStatus.OverQuota => AlertSeverity.OverQuota,
        MailboxHealthStatus.Critical => AlertSeverity.Critical,
        MailboxHealthStatus.Warning => AlertSeverity.Warning,
        _ => AlertSeverity.Normal
    };

    public static double? CalculateUsagePercent(double sizeGb, double? quotaGb)
    {
        if (quotaGb is null || quotaGb <= 0)
            return null;

        return Math.Round((sizeGb / quotaGb.Value) * 100.0, 2);
    }

    /// <summary>
    /// Lifetime-average storage consumption in GB/day: (primary + archive) / mailbox age in days.
    /// Returns null if creation date or sample timestamp is unavailable or invalid.
    /// </summary>
    public static double? CalculateLifetimeGbPerDay(
        double totalGb,
        double? archiveSizeGb,
        DateTimeOffset? createdUtc,
        DateTimeOffset? latestSampleUtc)
    {
        if (createdUtc is null || latestSampleUtc is null)
            return null;

        var ageDays = (latestSampleUtc.Value - createdUtc.Value).TotalDays;
        if (ageDays < 1.0)
            return null;

        var combinedGb = totalGb + (archiveSizeGb ?? 0.0);
        return Math.Round(combinedGb / ageDays, 4);
    }

    public static int? DaysSince(DateTimeOffset? timestampUtc, DateTimeOffset? nowUtc = null)
    {
        if (timestampUtc is null)
            return null;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var days = (int)Math.Floor((now - timestampUtc.Value).TotalDays);
        return Math.Max(0, days);
    }

    public static PermissionKind ClassifyPermission(IEnumerable<string>? accessRights)
    {
        if (accessRights is null)
            return PermissionKind.Other;

        var set = new HashSet<string>(accessRights, StringComparer.OrdinalIgnoreCase);
        if (set.Contains("SendOnBehalf")) return PermissionKind.SendOnBehalf;
        if (set.Contains("SendAs")) return PermissionKind.SendAs;
        if (set.Contains("FullAccess")) return PermissionKind.FullAccess;
        if (set.Contains("ReadPermission")) return PermissionKind.ReadPermission;
        return PermissionKind.Other;
    }
}
