using System.Net.Http.Json;
using System.Text;
using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Services;

namespace MailboxDashboard.Web.Ui.Services;

public sealed class MailboxApiClient(HttpClient httpClient) : IMailboxDashboardClient
{
    public async Task<OverviewResponse> GetOverviewAsync(string? scope = null, string? query = null, CancellationToken ct = default)
    {
        var url = BuildUrl("/api/v1/overview", ("scope", scope), ("q", query));
        return await httpClient.GetFromJsonAsync<OverviewResponse>(url, ct)
            ?? throw new InvalidOperationException("Failed to load overview response.");
    }

    public async Task<PagedResponse<MailboxSummaryDto>> GetMailboxesAsync(
        string? scope = null,
        string? query = null,
        string? status = null,
        string sortBy = "usage",
        string sortDir = "desc",
        int page = 1,
        int pageSize = 25,
        CancellationToken ct = default)
    {
        var url = BuildUrl("/api/v1/mailboxes",
            ("scope", scope),
            ("q", query),
            ("status", status),
            ("sortBy", sortBy),
            ("sortDir", sortDir),
            ("page", page.ToString()),
            ("pageSize", pageSize.ToString()));

        return await httpClient.GetFromJsonAsync<PagedResponse<MailboxSummaryDto>>(url, ct)
            ?? new PagedResponse<MailboxSummaryDto>([], 0, page, pageSize, 1);
    }

    public Task<MailboxDetailDto?> GetMailboxDetailAsync(Guid exchangeGuid, CancellationToken ct = default)
        => httpClient.GetFromJsonAsync<MailboxDetailDto>($"/api/v1/mailboxes/{exchangeGuid:D}", ct);

    public async Task<IReadOnlyList<MailboxPermissionDto>> GetPermissionsAsync(string? scope = null, string? query = null, CancellationToken ct = default)
    {
        var url = BuildUrl("/api/v1/permissions", ("scope", scope), ("q", query));
        return await httpClient.GetFromJsonAsync<List<MailboxPermissionDto>>(url, ct) ?? [];
    }

    public async Task<AccessMapResponse> GetAccessMapAsync(string? scope = null, string? query = null, CancellationToken ct = default)
    {
        var url = BuildUrl("/api/v1/access-map", ("scope", scope), ("q", query));
        return await httpClient.GetFromJsonAsync<AccessMapResponse>(url, ct)
            ?? new AccessMapResponse(0, 0, 0, []);
    }

    public async Task<ThresholdReportResponse> GetThresholdsAsync(
        string? scope = null, double? warn = null, double? crit = null, CancellationToken ct = default)
    {
        var url = BuildUrl("/api/v1/thresholds",
            ("scope", scope),
            ("warn", warn?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("crit", crit?.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return await httpClient.GetFromJsonAsync<ThresholdReportResponse>(url, ct)
            ?? new ThresholdReportResponse(85, 94, 0, 0, 0, [], []);
    }

    public async Task<LicensingReportResponse> GetLicensingAsync(string? scope = null, CancellationToken ct = default)
    {
        var url = BuildUrl("/api/v1/licensing", ("scope", scope));
        return await httpClient.GetFromJsonAsync<LicensingReportResponse>(url, ct)
            ?? new LicensingReportResponse(0, 0, 0, 0, 0, 0, [], []);
    }

    public async Task<RetentionReportResponse> GetRetentionAsync(string? scope = null, CancellationToken ct = default)
    {
        var url = BuildUrl("/api/v1/retention", ("scope", scope));
        return await httpClient.GetFromJsonAsync<RetentionReportResponse>(url, ct)
            ?? new RetentionReportResponse(0, 0, 0, 0, 0, [], []);
    }

    public async Task<IReadOnlyList<ScopeDefinition>> GetScopesAsync(CancellationToken ct = default)
        => await httpClient.GetFromJsonAsync<List<ScopeDefinition>>("/api/v1/scopes", ct) ?? [];

    public async Task<ScopeDefinition> UpsertScopeAsync(ScopeDefinition scope, CancellationToken ct = default)
    {
        var response = await httpClient.PostAsJsonAsync("/api/v1/scopes", scope, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ScopeDefinition>(ct) ?? scope;
    }

    public async Task<IReadOnlyList<CollectionRunDto>> GetCollectionRunsAsync(int limit = 25, CancellationToken ct = default)
        => await httpClient.GetFromJsonAsync<List<CollectionRunDto>>($"/api/v1/collections?limit={limit}", ct) ?? [];

    public async Task<CollectionHealthDto> GetCollectionHealthAsync(CancellationToken ct = default)
        => await httpClient.GetFromJsonAsync<CollectionHealthDto>("/api/v1/collections/health", ct)
           ?? new CollectionHealthDto("Unavailable", null, null, null, null, null, null, false, false, 60, 0, null, null, []);

    public async Task<IReadOnlyList<CollectorReadinessDto>> GetCollectorReadinessAsync(CancellationToken ct = default)
        => await httpClient.GetFromJsonAsync<List<CollectorReadinessDto>>("/api/v1/collections/readiness", ct) ?? [];

    public async Task<CollectionRunDto> TriggerCollectionAsync(CollectionTriggerRequest request, CancellationToken ct = default)
    {
        var response = await httpClient.PostAsJsonAsync("/api/v1/collections/run", request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CollectionRunDto>(ct)
            ?? throw new InvalidOperationException("Failed to deserialize collection run response.");
    }

    public async Task<ValidationReportDto> ValidateDataAsync(CancellationToken ct = default)
        => await httpClient.GetFromJsonAsync<ValidationReportDto>("/api/v1/data/validate", ct)
           ?? throw new InvalidOperationException("Failed to validate data.");

    public async Task<ValidationReportDto> RepairDataAsync(bool cull = false, CancellationToken ct = default)
    {
        var response = await httpClient.PostAsync($"/api/v1/data/repair?cull={cull.ToString().ToLowerInvariant()}", null, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ValidationReportDto>(ct)
            ?? throw new InvalidOperationException("Failed to repair data.");
    }

    public async Task<DataExportResultDto> ExportReportAsync(string reportType, string format = "csv", string? scope = null, CancellationToken ct = default)
    {
        var url = BuildUrl($"/api/v1/data/export/{Uri.EscapeDataString(reportType)}",
            ("format", format),
            ("scope", scope));
        return await httpClient.GetFromJsonAsync<DataExportResultDto>(url, ct)
            ?? throw new InvalidOperationException("Failed to export report.");
    }

    public async Task<LegacyImportResultDto> ImportLegacyJsonAsync(string jsonContent, CancellationToken ct = default)
    {
        using var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");
        var response = await httpClient.PostAsync("/api/v1/data/import", content, ct);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Import failed ({(int)response.StatusCode}): {err}");
        }
        return await response.Content.ReadFromJsonAsync<LegacyImportResultDto>(ct)
            ?? throw new InvalidOperationException("Failed to parse import result.");
    }

    public async Task<AppConfigurationDto> GetConfigurationAsync(CancellationToken ct = default)
        => await httpClient.GetFromJsonAsync<AppConfigurationDto>("/api/v1/config", ct)
           ?? throw new InvalidOperationException("Failed to load configuration.");

    public async Task<AppConfigurationDto> UpdateConfigurationAsync(UpdateConfigurationRequest request, CancellationToken ct = default)
    {
        var response = await httpClient.PutAsJsonAsync("/api/v1/config", request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Save failed ({(int)response.StatusCode}): {err}");
        }
        return await response.Content.ReadFromJsonAsync<AppConfigurationDto>(ct)
            ?? throw new InvalidOperationException("Failed to parse updated configuration.");
    }

    public async Task<RawConfigFileDto> GetRawConfigFileAsync(CancellationToken ct = default)
        => await httpClient.GetFromJsonAsync<RawConfigFileDto>("/api/v1/config/raw", ct)
           ?? throw new InvalidOperationException("Failed to load raw config file.");

    public async Task<AppConfigurationDto> SaveRawConfigFileAsync(string jsonContent, CancellationToken ct = default)
    {
        var response = await httpClient.PutAsJsonAsync("/api/v1/config/raw", new SaveRawConfigFileRequest(jsonContent), ct);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Raw config save failed ({(int)response.StatusCode}): {err}");
        }
        return await response.Content.ReadFromJsonAsync<AppConfigurationDto>(ct)
            ?? throw new InvalidOperationException("Failed to parse updated configuration.");
    }

    private static string BuildUrl(string path, params (string Key, string? Value)[] parameters)
    {
        var parts = parameters
            .Where(p => !string.IsNullOrWhiteSpace(p.Value))
            .Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value!)}")
            .ToList();

        return parts.Count == 0 ? path : $"{path}?{string.Join("&", parts)}";
    }
}
