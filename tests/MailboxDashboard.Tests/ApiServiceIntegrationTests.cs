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
}
