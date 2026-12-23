using MailboxDashboard.Core.Models;

namespace MailboxDashboard.Core.Services;

public interface IMailboxDashboardClient
{
    Task<OverviewResponse> GetOverviewAsync(string? scope = null, string? query = null, CancellationToken ct = default);

    Task<PagedResponse<MailboxSummaryDto>> GetMailboxesAsync(
        string? scope = null,
        string? query = null,
        string? status = null,
        string sortBy = "usage",
        string sortDir = "desc",
        int page = 1,
        int pageSize = 25,
        CancellationToken ct = default);

    Task<MailboxDetailDto?> GetMailboxDetailAsync(Guid exchangeGuid, CancellationToken ct = default);
    Task<IReadOnlyList<MailboxPermissionDto>> GetPermissionsAsync(string? scope = null, string? query = null, CancellationToken ct = default);
    Task<AccessMapResponse> GetAccessMapAsync(string? scope = null, string? query = null, CancellationToken ct = default);
    Task<ThresholdReportResponse> GetThresholdsAsync(string? scope = null, double? warn = null, double? crit = null, CancellationToken ct = default);
    Task<LicensingReportResponse> GetLicensingAsync(string? scope = null, CancellationToken ct = default);
    Task<RetentionReportResponse> GetRetentionAsync(string? scope = null, CancellationToken ct = default);
    Task<IReadOnlyList<ScopeDefinition>> GetScopesAsync(CancellationToken ct = default);
    Task<ScopeDefinition> UpsertScopeAsync(ScopeDefinition scope, CancellationToken ct = default);
    Task<IReadOnlyList<CollectionRunDto>> GetCollectionRunsAsync(int limit = 25, CancellationToken ct = default);
    Task<CollectionHealthDto> GetCollectionHealthAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CollectorReadinessDto>> GetCollectorReadinessAsync(CancellationToken ct = default);
    Task<CollectionRunDto> TriggerCollectionAsync(CollectionTriggerRequest request, CancellationToken ct = default);
    Task<ValidationReportDto> ValidateDataAsync(CancellationToken ct = default);
    Task<ValidationReportDto> RepairDataAsync(bool cull = false, CancellationToken ct = default);
    Task<DataExportResultDto> ExportReportAsync(string reportType, string format = "csv", string? scope = null, CancellationToken ct = default);
    Task<LegacyImportResultDto> ImportLegacyJsonAsync(string jsonContent, CancellationToken ct = default);
    Task<AppConfigurationDto> GetConfigurationAsync(CancellationToken ct = default);
    Task<AppConfigurationDto> UpdateConfigurationAsync(UpdateConfigurationRequest request, CancellationToken ct = default);
    Task<RawConfigFileDto> GetRawConfigFileAsync(CancellationToken ct = default);
    Task<AppConfigurationDto> SaveRawConfigFileAsync(string jsonContent, CancellationToken ct = default);
}
