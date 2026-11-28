namespace MailboxDashboard.Core.Models;

/// <summary>
/// Durable mailbox inventory record keyed on ExchangeGuid (SMTP addresses change; GUIDs do not).
/// </summary>
public sealed class MailboxRecord
{
    public Guid ExchangeGuid { get; set; }
    public string PrimarySmtpAddress { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Alias { get; set; }
    public string? RecipientTypeDetails { get; set; }
    public DateTimeOffset? CreatedUtc { get; set; }
    public DateTimeOffset? LatestSampleUtc { get; set; }

    // Current metrics snapshot
    public double TotalGb { get; set; }
    public long ItemCount { get; set; }
    public double? QuotaGb { get; set; }
    public double? UsagePercent { get; set; }
    public DateTimeOffset? LastLogonTime { get; set; }
    public DateTimeOffset? LastActivityDate { get; set; }
    public bool? ArchiveEnabled { get; set; }
    public double? ArchiveSizeGb { get; set; }
    public long? ArchiveItemCount { get; set; }

    // Collector availability metadata (e.g. MicrosoftGraph delayed reports omit Exchange-only fields)
    public string DataSource { get; set; } = "ExchangeOnline";
    public DateOnly? ReportRefreshDate { get; set; }
    public string? UnavailableFieldsJson { get; set; }

    // Licensing
    public bool? IsSharedMailbox { get; set; }
    public bool? SkuAssigned { get; set; }
    public string? PersistedCapabilitiesJson { get; set; }
    public string? ArchiveStatus { get; set; }
    public bool? IsInactiveMailbox { get; set; }
    public bool? LicenseRequired { get; set; }
    public bool? HasLicense { get; set; }
    public string? LicenseType { get; set; }
    public string? LicenseTypesJson { get; set; }
    public bool? IsLicenseCompliant { get; set; }
    public string? LicenseRequirementReason { get; set; }

    // Retention & Holds
    public string? RetentionPolicy { get; set; }
    public bool? RetentionHoldEnabled { get; set; }
    public bool? LitigationHoldEnabled { get; set; }
    public int? LitigationHoldDurationDays { get; set; }
    public string? InPlaceHoldsJson { get; set; }
    public bool? SingleItemRecoveryEnabled { get; set; }
    public string? RetainDeletedItemsFor { get; set; }

    // Maintenance
    public DateTimeOffset? LastCleanupAttemptUtc { get; set; }
    public DateTimeOffset? LastCleanupSuccessUtc { get; set; }
    public string? CleanupStatus { get; set; }
    public int? DaysSinceSuccessfulCleanup { get; set; }
    public string? CleanupVersion { get; set; }
    public string? LastProcessedBy { get; set; }
    public string? CorrelationId { get; set; }
    public string? MaintenanceNotes { get; set; }

    // Navigation collections
    public List<MailboxSample> Samples { get; set; } = [];
    public List<MailboxPermission> Permissions { get; set; } = [];
    public List<RetentionPolicyChange> RetentionPolicyHistory { get; set; } = [];
    public List<LicenseAssignmentChange> LicenseAssignmentHistory { get; set; } = [];
}

public sealed class MailboxSample
{
    public long Id { get; set; }
    public Guid ExchangeGuid { get; set; }
    public DateTimeOffset TimestampUtc { get; set; }
    public double SizeGb { get; set; }
    public long ItemCount { get; set; }
    public double? QuotaGb { get; set; }
    public double? UsagePercent { get; set; }
    public DateTimeOffset? LastLogonTime { get; set; }
    public DateTimeOffset? LastActivityDate { get; set; }
    public bool? ArchiveEnabled { get; set; }
    public double? ArchiveSizeGb { get; set; }
    public long? ArchiveItemCount { get; set; }
    public int? PermissionCount { get; set; }
    public string? DataSource { get; set; }
    public DateOnly? ReportRefreshDate { get; set; }
    public string? UnavailableFieldsJson { get; set; }

    public MailboxRecord? Mailbox { get; set; }
}

public sealed class MailboxPermission
{
    public long Id { get; set; }
    public Guid ExchangeGuid { get; set; }
    public string DelegateUser { get; set; } = string.Empty;
    public PermissionKind PermissionKind { get; set; }
    public string AccessRightsJson { get; set; } = "[]";
    public bool IsInherited { get; set; }
    public bool Deny { get; set; }

    public MailboxRecord? Mailbox { get; set; }
}

public sealed class RetentionPolicyCatalogEntry
{
    public string Name { get; set; } = string.Empty;
    public bool? IsKnownPolicy { get; set; }
    public int MailboxCount { get; set; }
    public bool? IsDefaultPolicy { get; set; }
    public string? RetentionId { get; set; }
    public string? RetentionPolicyTagLinksJson { get; set; }
    public int? TagCount { get; set; }
    public string? Comment { get; set; }
}

public sealed class RetentionPolicyChange
{
    public long Id { get; set; }
    public Guid ExchangeGuid { get; set; }
    public DateTimeOffset TimestampUtc { get; set; }
    public string? RetentionPolicy { get; set; }
    public MailboxRecord? Mailbox { get; set; }
}

public sealed class LicenseAssignmentChange
{
    public long Id { get; set; }
    public Guid ExchangeGuid { get; set; }
    public DateTimeOffset TimestampUtc { get; set; }
    public bool? HasLicense { get; set; }
    public bool? LicenseRequired { get; set; }
    public string? LicenseType { get; set; }
    public MailboxRecord? Mailbox { get; set; }
}

public sealed class CollectionRun
{
    public Guid RunId { get; set; } = Guid.NewGuid();
    public CollectorKind Collector { get; set; }
    public CollectionRunStatus Status { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? CompletedUtc { get; set; }
    public double DurationSeconds { get; set; }
    public string AuthenticationMode { get; set; } = "None";
    public bool IsTestData { get; set; }
    public bool PartialCollection { get; set; }
    public int StaleAfterMinutes { get; set; } = 60;
    public int MailboxesProcessed { get; set; }
    public int SamplesAdded { get; set; }
    public string? FailureSummary { get; set; }
    public bool NotificationEnabled { get; set; }
    public NotificationDeliveryStatus NotificationDeliveryStatus { get; set; } = NotificationDeliveryStatus.Disabled;
    public int NotificationTransitionCount { get; set; }
    public string? NotificationErrorSummary { get; set; }

    public List<CollectionStep> Steps { get; set; } = [];
}

public sealed class CollectionStep
{
    public long Id { get; set; }
    public Guid RunId { get; set; }
    public int Order { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = "OK";
    public double DurationSeconds { get; set; }
    public string? Detail { get; set; }

    public CollectionRun? Run { get; set; }
}

public sealed class AlertStateRecord
{
    public Guid ExchangeGuid { get; set; }
    public string PrimarySmtpAddress { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public AlertSeverity LastSeverity { get; set; }
    public double? LastUsagePercent { get; set; }
    public DateTimeOffset LastTransitionUtc { get; set; }
    public DateTimeOffset LastEvaluatedUtc { get; set; }
}

public sealed class ScopeDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public ScopeRules Rules { get; set; } = new();
}

public sealed class ScopeRules
{
    public List<Guid> IncludeGuids { get; set; } = [];
    public List<string> IncludeSmtp { get; set; } = [];
    public List<string> IncludeDisplayName { get; set; } = [];
    public List<string> ExcludeSmtp { get; set; } = [];
    public List<string> ExcludeDisplayName { get; set; } = [];
    public double? MinSizeGb { get; set; }
    public double? MinUsagePercent { get; set; }
}
