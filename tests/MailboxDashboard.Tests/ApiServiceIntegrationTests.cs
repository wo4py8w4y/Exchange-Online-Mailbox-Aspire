using System.Net;
using System.Net.Http.Json;
using System.Text;
using MailboxDashboard.Core.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace MailboxDashboard.Tests;

public sealed class ApiServiceIntegrationTests : IAsyncLifetime
{
    private readonly string _tempDbPath = Path.Combine(Path.GetTempPath(), $"mailbox-test-{Guid.NewGuid():N}.db");
    private readonly string _tempConfigPath = Path.Combine(Path.GetTempPath(), $"mailbox-config-{Guid.NewGuid():N}.json");
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["MailboxDashboard:ConfigFilePath"] = _tempConfigPath,
                        ["MailboxDashboard:StorageMode"] = "Sqlite",
                        ["MailboxDashboard:SqlitePath"] = _tempDbPath,
                        ["MailboxDashboard:Collection:DemoMailboxCount"] = "40",
                        ["MailboxDashboard:Collection:DemoHistoryDays"] = "7",
                        ["MailboxDashboard:Collection:SeedDemoDataOnStartup"] = "true"
                    });
                });
            });

        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        try { if (File.Exists(_tempDbPath)) File.Delete(_tempDbPath); } catch { }
        try { if (File.Exists(_tempConfigPath)) File.Delete(_tempConfigPath); } catch { }
    }

    [Fact]
    public async Task HealthAndOverviewEndpoints_ReturnSeededDashboardData()
    {
        var healthResp = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);

        var overview = await _client.GetFromJsonAsync<OverviewResponse>("/api/v1/overview");
        Assert.NotNull(overview);
        Assert.Equal(40, overview.Kpis.TotalMailboxes);
        Assert.Equal("Fresh", overview.CollectionHealth.State);
        Assert.Equal(7, overview.StorageTrend.Count);
        Assert.Contains("SQLite", overview.StorageProvider);
    }

    [Fact]
    public async Task MailboxesDetailAccessMapReportsAndValidation_WorkEndToEnd()
    {
        var paged = await _client.GetFromJsonAsync<PagedResponse<MailboxSummaryDto>>("/api/v1/mailboxes?pageSize=10");
        Assert.NotNull(paged);
        Assert.Equal(40, paged.TotalCount);
        Assert.Equal(10, paged.Items.Count);

        var firstGuid = paged.Items[0].ExchangeGuid;
        var detail = await _client.GetFromJsonAsync<MailboxDetailDto>($"/api/v1/mailboxes/{firstGuid:D}");
        Assert.NotNull(detail);
        Assert.Equal(firstGuid, detail.Summary.ExchangeGuid);
        Assert.Equal(7, detail.Samples.Count);

        var accessMap = await _client.GetFromJsonAsync<AccessMapResponse>("/api/v1/access-map");
        Assert.NotNull(accessMap);
        Assert.True(accessMap.DelegationCount > 0);

        var validation = await _client.GetFromJsonAsync<ValidationReportDto>("/api/v1/data/validate");
        Assert.NotNull(validation);
        Assert.True(validation.IsValid);
        Assert.Equal(40, validation.TotalMailboxes);

        var csvExport = await _client.GetFromJsonAsync<DataExportResultDto>("/api/v1/data/export/capacity?format=csv");
        Assert.NotNull(csvExport);
        Assert.Contains("SMTP address", csvExport.Content);
        Assert.Equal(64, csvExport.Sha256.Length);

        var legacyExport = await _client.GetFromJsonAsync<DataExportResultDto>("/api/v1/data/export/legacy-data");
        Assert.NotNull(legacyExport);
        using var importContent = new StringContent(legacyExport.Content, Encoding.UTF8, "application/json");
        var importResp = await _client.PostAsync("/api/v1/data/import", importContent);
        Assert.Equal(HttpStatusCode.OK, importResp.StatusCode);
        var importResult = await importResp.Content.ReadFromJsonAsync<LegacyImportResultDto>();
        Assert.NotNull(importResult);
        Assert.Equal(40, importResult.MailboxesImported);
    }

    [Fact]
    public async Task ConfigurationEndpoints_PersistReloadAndMaskSecrets()
    {
        var initial = await _client.GetFromJsonAsync<AppConfigurationDto>("/api/v1/config");
        Assert.NotNull(initial);
        Assert.Equal("Executive", initial.Visualizations.LayoutPreset);
        Assert.False(initial.Graph.HasClientSecret);

        var updateReq = new UpdateConfigurationRequest(
            ConfigFilePath: _tempConfigPath,
            StorageMode: initial.StorageMode,
            SqlitePath: initial.SqlitePath,
            Thresholds: new MailboxDashboard.Core.Options.ThresholdOptions { WarningPercent = 80, CriticalPercent = 92 },
            Monitoring: initial.Monitoring,
            Collection: initial.Collection,
            GraphTenantId: "contoso-tenant-id",
            GraphClientId: "contoso-client-id",
            GraphNewClientSecret: "super-secret-value",
            GraphClearClientSecret: false,
            GraphCertificatePath: "/certs/app.pfx",
            GraphNewCertificatePassword: null,
            GraphClearCertificatePassword: false,
            GraphMappingCsvPath: "config/custom-map.csv",
            GraphUsagePeriod: "D30",
            GraphIncludeUserPurpose: true,
            ExchangeOnline: initial.ExchangeOnline,
            Notifications: initial.Notifications,
            Visualizations: new MailboxDashboard.Core.Options.DashboardVisualizationOptions
            {
                LayoutPreset = "Custom",
                TenantDisplayName = "Contoso Government",
                KpiStripStyle = "Executive6",
                HealthChartType = "Donut",
                StorageTrendChartType = "GroupedBars",
                SecondaryTrendChartType = "AreaLine",
                QuotaChartType = "QuotaTube",
                TopConsumersChartType = "RankedTable",
                ActivityChartType = "ExecutivePanel",
                DefaultPermissionsView = "mindmap",
                ShowMailboxTableOnOverview = true
            });

        var putResp = await _client.PutAsJsonAsync("/api/v1/config", updateReq);
        Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
        var updated = await putResp.Content.ReadFromJsonAsync<AppConfigurationDto>();
        Assert.NotNull(updated);
        Assert.True(updated.ConfigFileExists);
        Assert.True(File.Exists(_tempConfigPath));

        var raw = await _client.GetFromJsonAsync<RawConfigFileDto>("/api/v1/config/raw");
        Assert.NotNull(raw);
        Assert.True(raw.Exists);
        Assert.Contains("Contoso Government", raw.JsonContent);
        Assert.Contains("config/custom-map.csv", raw.JsonContent);
    }
}
