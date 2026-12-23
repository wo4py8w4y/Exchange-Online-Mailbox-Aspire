namespace MailboxDashboard.Core.Models;

public sealed record OverviewResponse(
    DateTimeOffset GeneratedUtc,
    string ScopeId,
    string ScopeName,
    double WarningPercent,
    double CriticalPercent,
    CollectionHealthDto CollectionHealth,
    OverviewKpisDto Kpis,
    HealthBreakdownDto HealthBreakdown,
    IReadOnlyList<StorageTrendPointDto> StorageTrend,
    IReadOnlyList<BucketCountDto> QuotaDistribution,
    IReadOnlyList<TopConsumerDto> TopConsumers,
    IReadOnlyList<BucketCountDto> LogonActivity,
    IReadOnlyList<OperationalSignalDto> ReadinessSignals,
    string StorageProvider);

public sealed record CollectionHealthDto(
    string State, // Fresh | Stale | Partial | Failed | Running | Unavailable
    Guid? RunId,
    string? Collector,
    string? Status,
    DateTimeOffset? StartedUtc,
    DateTimeOffset? CompletedUtc,
    double? DurationSeconds,
    bool IsTestData,
    bool IsStale,
    int StaleAfterMinutes,
    int MailboxesProcessed,
    string? FailureSummary,
    string? NotificationDeliveryStatus,
    IReadOnlyList<CollectionStepDto> Steps);

public sealed record CollectionStepDto(
    string Name,
    string Status,
    double DurationSeconds,
    string? Detail);

public sealed record OverviewKpisDto(
    int TotalMailboxes,
    double PrimaryStorageGb,
    double ArchiveStorageGb,
    double TotalStorageGb,
    int ArchiveEnabledCount,
    int AttentionRequiredCount,
    int WarningCount,
    int CriticalCount,
    int OverQuotaCount,
    int UnlimitedCount,
    int Inactive90DaysCount,
    int LicenseGapCount,
    int NoRetentionPolicyCount,
    int TotalDelegations,
    IReadOnlyList<double> StorageSparkline);

public sealed record HealthBreakdownDto(
    int Healthy,
    int Warning,
    int Critical,
    int OverQuota,
    int Unlimited);

public sealed record StorageTrendPointDto(
    DateOnly Date,
    double PrimaryGb,
    double ArchiveGb,
    int MailboxCount);

public sealed record BucketCountDto(
    string Label,
    int Count,
    string Tone);

public sealed record TopConsumerDto(
    Guid ExchangeGuid,
    string DisplayName,
    string PrimarySmtpAddress,
    double TotalGb,
    double? QuotaGb,
    double? UsagePercent,
    string HealthStatus);

public sealed record OperationalSignalDto(
    string Title,
    string Detail,
    string Tone, // ok | warn | crit | info
    string? ActionHref);

public sealed record MailboxSummaryDto(
    Guid ExchangeGuid,
    string DisplayName,
    string PrimarySmtpAddress,
    string? Alias,
    string? RecipientTypeDetails,
    double TotalGb,
    long ItemCount,
    double? QuotaGb,
    double? UsagePercent,
    string HealthStatus,
    bool? ArchiveEnabled,
    double? ArchiveSizeGb,
    long? ArchiveItemCount,
    DateTimeOffset? LastLogonTime,
    DateTimeOffset? LastActivityDate,
    int? DaysInactive,
    DateTimeOffset? CreatedUtc,
    DateTimeOffset? LatestSampleUtc,
    double? LifetimeGbPerDay,
    int PermissionCount,
    bool? LicenseRequired,
    bool? HasLicense,
    string? LicenseType,
    bool? IsLicenseCompliant,
    string? RetentionPolicy,
    bool? LitigationHoldEnabled,
    string DataSource,
    DateOnly? ReportRefreshDate,
    IReadOnlyList<string> UnavailableFields);

public sealed record MailboxDetailDto(
    MailboxSummaryDto Summary,
    MailboxLicensingDto Licensing,
    MailboxRetentionDto Retention,
    MailboxMaintenanceDto? Maintenance,
    IReadOnlyList<MailboxSampleDto> Samples,
    IReadOnlyList<MailboxPermissionDto> Permissions,
    IReadOnlyList<RetentionPolicyChangeDto> RetentionPolicyHistory,
    IReadOnlyList<LicenseAssignmentChangeDto> LicenseAssignmentHistory);

public sealed record MailboxLicensingDto(
    string? RecipientTypeDetails,
    bool? IsSharedMailbox,
    bool? SkuAssigned,
    IReadOnlyList<string> PersistedCapabilities,
    string? ArchiveStatus,
    bool? IsInactiveMailbox,
    bool? LicenseRequired,
    bool? HasLicense,
    string? LicenseType,
    IReadOnlyList<string> LicenseTypes,
    bool? IsLicenseCompliant,
    string? LicenseRequirementReason);

public sealed record MailboxRetentionDto(
    string? RetentionPolicy,
    bool? RetentionHoldEnabled,
    bool? LitigationHoldEnabled,
    int? LitigationHoldDurationDays,
    IReadOnlyList<string> InPlaceHolds,
    bool? SingleItemRecoveryEnabled,
    string? RetainDeletedItemsFor);

public sealed record MailboxMaintenanceDto(
    DateTimeOffset? LastCleanupAttemptUtc,
    DateTimeOffset? LastCleanupSuccessUtc,
    string? CleanupStatus,
    int? DaysSinceSuccessfulCleanup,
    string? CleanupVersion,
    string? LastProcessedBy,
    string? CorrelationId,
    string? Notes);

public sealed record MailboxSampleDto(
    DateTimeOffset TimestampUtc,
    double SizeGb,
    long ItemCount,
    double? QuotaGb,
    double? UsagePercent,
    DateTimeOffset? LastLogonTime,
    DateTimeOffset? LastActivityDate,
    bool? ArchiveEnabled,
    double? ArchiveSizeGb,
    long? ArchiveItemCount,
    int? PermissionCount,
    string? DataSource);

public sealed record MailboxPermissionDto(
    Guid ExchangeGuid,
    string MailboxDisplayName,
    string MailboxSmtpAddress,
    string DelegateUser,
    string PermissionKind,
    IReadOnlyList<string> AccessRights,
    bool IsInherited,
    bool Deny);

public sealed record RetentionPolicyChangeDto(
    DateTimeOffset TimestampUtc,
    string? RetentionPolicy);

public sealed record LicenseAssignmentChangeDto(
    DateTimeOffset TimestampUtc,
    bool? HasLicense,
    bool? LicenseRequired,
    string? LicenseType);

public sealed record PagedResponse<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages);

public sealed record AccessMapPrincipalDto(
    string DelegateUser,
    int MailboxCount,
    int FullAccessCount,
    int SendAsCount,
    int SendOnBehalfCount,
    IReadOnlyList<AccessMapLinkDto> Mailboxes);

public sealed record AccessMapLinkDto(
    Guid ExchangeGuid,
    string DisplayName,
    string PrimarySmtpAddress,
    string? Alias,
    IReadOnlyList<string> PermissionKinds,
    IReadOnlyList<string> AccessRights);

public sealed record AccessMapResponse(
    int PrincipalCount,
    int DelegationCount,
    int MailboxesWithDelegatesCount,
    IReadOnlyList<AccessMapPrincipalDto> Principals);

public sealed record ThresholdReportResponse(
    double WarningPercent,
    double CriticalPercent,
    int OverQuotaCount,
    int CriticalCount,
    int WarningCount,
    IReadOnlyList<MailboxSummaryDto> Mailboxes,
    IReadOnlyList<AlertStateDto> AlertStates);

public sealed record AlertStateDto(
    Guid ExchangeGuid,
    string DisplayName,
    string PrimarySmtpAddress,
    string LastSeverity,
    double? LastUsagePercent,
    DateTimeOffset LastTransitionUtc,
    DateTimeOffset LastEvaluatedUtc);

public sealed record LicensingReportResponse(
    int TotalMailboxes,
    int CompliantCount,
    int LicenseGapCount,
    int UnknownCount,
    int SharedMailboxCount,
    int LicensedUserCount,
    IReadOnlyList<BucketCountDto> LicenseBreakdown,
    IReadOnlyList<MailboxSummaryDto> Mailboxes);

public sealed record RetentionReportResponse(
    int TotalMailboxes,
    int LitigationHoldCount,
    int RetentionHoldCount,
    int SingleItemRecoveryCount,
    int MissingPolicyCount,
    IReadOnlyList<RetentionPolicySummaryDto> Policies,
    IReadOnlyList<MailboxSummaryDto> Mailboxes);

public sealed record RetentionPolicySummaryDto(
    string Name,
    int MailboxCount,
    bool? IsKnownPolicy,
    bool? IsDefaultPolicy,
    string? RetentionId,
    int? TagCount,
    string? Comment);

public sealed record CollectionRunDto(
    Guid RunId,
    string Collector,
    string Status,
    DateTimeOffset StartedUtc,
    DateTimeOffset? CompletedUtc,
    double DurationSeconds,
    string AuthenticationMode,
    bool IsTestData,
    bool PartialCollection,
    int StaleAfterMinutes,
    int MailboxesProcessed,
    int SamplesAdded,
    string? FailureSummary,
    bool NotificationEnabled,
    string NotificationDeliveryStatus,
    int NotificationTransitionCount,
    string? NotificationErrorSummary,
    IReadOnlyList<CollectionStepDto> Steps);

public sealed record CollectionTriggerRequest(
    string Collector = "Demo", // Demo | MicrosoftGraph | ExchangeOnlinePowerShell
    int? DemoMailboxCount = null,
    int? DemoHistoryDays = null,
    int? DemoSeed = null,
    bool ReplaceExistingDemoData = false,
    bool WhatIf = false);

public sealed record ValidationIssueDto(
    string Severity, // Error | Warning
    string Code,
    Guid? ExchangeGuid,
    string? PrimarySmtpAddress,
    string Message,
    bool Repairable);

public sealed record ValidationReportDto(
    DateTimeOffset ValidatedUtc,
    int TotalMailboxes,
    int TotalSamples,
    int ErrorCount,
    int WarningCount,
    bool IsValid,
    IReadOnlyList<ValidationIssueDto> Issues,
    int RepairedCount = 0,
    int CulledCount = 0);

public sealed record DataExportResultDto(
    string FileName,
    string ContentType,
    string Sha256,
    long ByteSize,
    string Content);

public sealed record LegacyImportResultDto(
    Guid RunId,
    string SourceKind,
    int MailboxesImported,
    int SamplesImported,
    int PermissionsImported,
    IReadOnlyList<string> Warnings);

public sealed record CollectorReadinessDto(
    string Collector,
    bool IsConfigured,
    string Summary,
    IReadOnlyList<string> Requirements);

public sealed record GraphConfigDto(
    string TenantId,
    string ClientId,
    bool HasClientSecret,
    string CertificatePath,
    bool HasCertificatePassword,
    string MappingCsvPath,
    string UsagePeriod,
    bool IncludeUserPurpose);

public sealed record AppConfigurationDto(
    string ConfigFilePath,
    string ResolvedConfigFilePath,
    bool ConfigFileExists,
    DateTimeOffset? LastSavedUtc,
    bool RestartRequiredForStorageChange,
    string StorageMode,
    string SqlitePath,
    MailboxDashboard.Core.Options.ThresholdOptions Thresholds,
    MailboxDashboard.Core.Options.MonitoringOptions Monitoring,
    MailboxDashboard.Core.Options.CollectionOptions Collection,
    GraphConfigDto Graph,
    MailboxDashboard.Core.Options.ExchangeOnlineOptions ExchangeOnline,
    MailboxDashboard.Core.Options.NotificationOptions Notifications,
    MailboxDashboard.Core.Options.DashboardVisualizationOptions Visualizations);

public sealed record UpdateConfigurationRequest(
    string? ConfigFilePath,
    string StorageMode,
    string SqlitePath,
    MailboxDashboard.Core.Options.ThresholdOptions Thresholds,
    MailboxDashboard.Core.Options.MonitoringOptions Monitoring,
    MailboxDashboard.Core.Options.CollectionOptions Collection,
    string GraphTenantId,
    string GraphClientId,
    string? GraphNewClientSecret,
    bool GraphClearClientSecret,
    string GraphCertificatePath,
    string? GraphNewCertificatePassword,
    bool GraphClearCertificatePassword,
    string GraphMappingCsvPath,
    string GraphUsagePeriod,
    bool GraphIncludeUserPurpose,
    MailboxDashboard.Core.Options.ExchangeOnlineOptions ExchangeOnline,
    MailboxDashboard.Core.Options.NotificationOptions Notifications,
    MailboxDashboard.Core.Options.DashboardVisualizationOptions Visualizations);

public sealed record RawConfigFileDto(
    string ConfigFilePath,
    string ResolvedConfigFilePath,
    bool Exists,
    string JsonContent);

public sealed record SaveRawConfigFileRequest(string JsonContent);

