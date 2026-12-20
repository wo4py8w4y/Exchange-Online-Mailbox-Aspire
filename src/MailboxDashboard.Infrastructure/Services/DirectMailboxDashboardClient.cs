using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Services;
using MailboxDashboard.Infrastructure.Collectors;
using Microsoft.Extensions.DependencyInjection;

namespace MailboxDashboard.Infrastructure.Services;

/// <summary>
/// In-process IMailboxDashboardClient used by the Standalone single-executable host.
/// Creates an isolated DI scope per call so concurrent Blazor Server calls (e.g. Task.WhenAll)
/// never share an EF Core DbContext instance across threads or long-lived circuits.
/// </summary>
public sealed class DirectMailboxDashboardClient(IServiceScopeFactory scopeFactory) : IMailboxDashboardClient
{
    private async Task<T> RunQueryAsync<T>(Func<MailboxQueryService, Task<T>> action)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var queryService = scope.ServiceProvider.GetRequiredService<MailboxQueryService>();
        return await action(queryService);
    }

    private async Task<T> RunOrchestratorAsync<T>(Func<CollectionOrchestrator, Task<T>> action)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var orchestrator = scope.ServiceProvider.GetRequiredService<CollectionOrchestrator>();
        return await action(orchestrator);
    }

    public Task<OverviewResponse> GetOverviewAsync(string? scope = null, string? query = null, CancellationToken ct = default)
        => RunQueryAsync(q => q.GetOverviewAsync(scope, query, ct));

    public Task<PagedResponse<MailboxSummaryDto>> GetMailboxesAsync(
        string? scope = null,
        string? query = null,
        string? status = null,
        string sortBy = "usage",
        string sortDir = "desc",
        int page = 1,
        int pageSize = 25,
        CancellationToken ct = default)
        => RunQueryAsync(q => q.GetMailboxesAsync(scope, query, status, sortBy, sortDir, page, pageSize, ct));

    public Task<MailboxDetailDto?> GetMailboxDetailAsync(Guid exchangeGuid, CancellationToken ct = default)
        => RunQueryAsync(q => q.GetMailboxDetailAsync(exchangeGuid, ct));

    public Task<IReadOnlyList<MailboxPermissionDto>> GetPermissionsAsync(string? scope = null, string? query = null, CancellationToken ct = default)
        => RunQueryAsync(q => q.GetPermissionsAsync(scope, query, ct));

    public Task<AccessMapResponse> GetAccessMapAsync(string? scope = null, string? query = null, CancellationToken ct = default)
        => RunQueryAsync(q => q.GetAccessMapAsync(scope, query, ct));

    public Task<ThresholdReportResponse> GetThresholdsAsync(string? scope = null, double? warn = null, double? crit = null, CancellationToken ct = default)
        => RunQueryAsync(q => q.GetThresholdsAsync(scope, warn, crit, ct));

    public Task<LicensingReportResponse> GetLicensingAsync(string? scope = null, CancellationToken ct = default)
        => RunQueryAsync(q => q.GetLicensingAsync(scope, ct));

    public Task<RetentionReportResponse> GetRetentionAsync(string? scope = null, CancellationToken ct = default)
        => RunQueryAsync(q => q.GetRetentionAsync(scope, ct));

    public Task<IReadOnlyList<ScopeDefinition>> GetScopesAsync(CancellationToken ct = default)
        => RunQueryAsync(q => q.GetScopesAsync(ct));

    public Task<ScopeDefinition> UpsertScopeAsync(ScopeDefinition scope, CancellationToken ct = default)
        => RunQueryAsync(q => q.UpsertScopeAsync(scope, ct));

    public Task<IReadOnlyList<CollectionRunDto>> GetCollectionRunsAsync(int limit = 25, CancellationToken ct = default)
        => RunQueryAsync(q => q.GetCollectionRunsAsync(limit, ct));

    public Task<CollectionHealthDto> GetCollectionHealthAsync(CancellationToken ct = default)
        => RunQueryAsync(q => q.GetCollectionHealthAsync(ct));

    public Task<IReadOnlyList<CollectorReadinessDto>> GetCollectorReadinessAsync(CancellationToken ct = default)
        => RunOrchestratorAsync(o => Task.FromResult(o.GetCollectorsReadiness()));

    public Task<CollectionRunDto> TriggerCollectionAsync(CollectionTriggerRequest request, CancellationToken ct = default)
    {
        if (!Enum.TryParse<CollectorKind>(request.Collector, ignoreCase: true, out var kind))
            throw new ArgumentException($"Unknown collector '{request.Collector}'.");

        return RunOrchestratorAsync(o => o.RunCollectionAsync(new CollectionExecutionRequest(
            kind,
            request.DemoMailboxCount,
            request.DemoHistoryDays,
            request.DemoSeed,
            request.ReplaceExistingDemoData,
            request.WhatIf), ct));
    }

    public Task<ValidationReportDto> ValidateDataAsync(CancellationToken ct = default)
        => RunQueryAsync(q => q.ValidateDataAsync(repair: false, cull: false, ct));

    public Task<ValidationReportDto> RepairDataAsync(bool cull = false, CancellationToken ct = default)
        => RunQueryAsync(q => q.ValidateDataAsync(repair: true, cull: cull, ct));

    public Task<DataExportResultDto> ExportReportAsync(string reportType, string format = "csv", string? scope = null, CancellationToken ct = default)
        => RunQueryAsync(q => q.ExportReportAsync(reportType, format, scope, ct));

    public Task<LegacyImportResultDto> ImportLegacyJsonAsync(string jsonContent, CancellationToken ct = default)
        => RunOrchestratorAsync(o => o.ImportLegacyJsonAsync(jsonContent, ct));

    public Task<AppConfigurationDto> GetConfigurationAsync(CancellationToken ct = default)
    {
        using var scope = scopeFactory.CreateScope();
        var cfg = scope.ServiceProvider.GetRequiredService<RuntimeConfigService>();
        return Task.FromResult(cfg.GetConfiguration());
    }

    public async Task<AppConfigurationDto> UpdateConfigurationAsync(UpdateConfigurationRequest request, CancellationToken ct = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var cfg = scope.ServiceProvider.GetRequiredService<RuntimeConfigService>();
        return await cfg.UpdateConfigurationAsync(request, ct);
    }

    public async Task<RawConfigFileDto> GetRawConfigFileAsync(CancellationToken ct = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var cfg = scope.ServiceProvider.GetRequiredService<RuntimeConfigService>();
        return await cfg.GetRawConfigFileAsync(ct);
    }

    public async Task<AppConfigurationDto> SaveRawConfigFileAsync(string jsonContent, CancellationToken ct = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var cfg = scope.ServiceProvider.GetRequiredService<RuntimeConfigService>();
        return await cfg.SaveRawConfigFileAsync(jsonContent, ct);
    }
}
