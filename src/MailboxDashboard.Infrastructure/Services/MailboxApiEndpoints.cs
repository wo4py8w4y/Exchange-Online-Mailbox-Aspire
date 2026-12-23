using System.Text;
using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using MailboxDashboard.Infrastructure.Collectors;
using MailboxDashboard.Infrastructure.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Infrastructure.Services;

public static class MailboxApiEndpoints
{
    public static async Task SeedInitialDemoDataIfEmptyAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MailboxDbContext>();
        var opts = scope.ServiceProvider.GetRequiredService<IOptions<MailboxDashboardOptions>>().Value;
        if (opts.Collection.SeedDemoDataOnStartup && !await db.Mailboxes.AnyAsync(cancellationToken))
        {
            var orchestrator = scope.ServiceProvider.GetRequiredService<CollectionOrchestrator>();
            await orchestrator.RunCollectionAsync(new CollectionExecutionRequest(CollectorKind.Demo), cancellationToken);
        }
    }

    public static RouteGroupBuilder MapMailboxDashboardApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/v1");

        api.MapGet("/overview", async (
            string? scope,
            string? q,
            MailboxQueryService queryService,
            CancellationToken ct) =>
        {
            var result = await queryService.GetOverviewAsync(scope, q, ct);
            return Results.Ok(result);
        }).WithName("GetOverview");

        api.MapGet("/mailboxes", async (
            string? scope,
            string? q,
            string? status,
            string? sortBy,
            string? sortDir,
            int? page,
            int? pageSize,
            MailboxQueryService queryService,
            CancellationToken ct) =>
        {
            var result = await queryService.GetMailboxesAsync(
                scope, q, status, sortBy ?? "usage", sortDir ?? "desc", page ?? 1, pageSize ?? 25, ct);
            return Results.Ok(result);
        }).WithName("GetMailboxes");

        api.MapGet("/mailboxes/{exchangeGuid:guid}", async (
            Guid exchangeGuid,
            MailboxQueryService queryService,
            CancellationToken ct) =>
        {
            var detail = await queryService.GetMailboxDetailAsync(exchangeGuid, ct);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        }).WithName("GetMailboxDetail");

        api.MapGet("/permissions", async (
            string? scope,
            string? q,
            MailboxQueryService queryService,
            CancellationToken ct) =>
        {
            var result = await queryService.GetPermissionsAsync(scope, q, ct);
            return Results.Ok(result);
        }).WithName("GetPermissions");

        api.MapGet("/access-map", async (
            string? scope,
            string? q,
            MailboxQueryService queryService,
            CancellationToken ct) =>
        {
            var result = await queryService.GetAccessMapAsync(scope, q, ct);
            return Results.Ok(result);
        }).WithName("GetAccessMap");

        api.MapGet("/thresholds", async (
            string? scope,
            double? warn,
            double? crit,
            MailboxQueryService queryService,
            CancellationToken ct) =>
        {
            var result = await queryService.GetThresholdsAsync(scope, warn, crit, ct);
            return Results.Ok(result);
        }).WithName("GetThresholds");

        api.MapGet("/licensing", async (
            string? scope,
            MailboxQueryService queryService,
            CancellationToken ct) =>
        {
            var result = await queryService.GetLicensingAsync(scope, ct);
            return Results.Ok(result);
        }).WithName("GetLicensing");

        api.MapGet("/retention", async (
            string? scope,
            MailboxQueryService queryService,
            CancellationToken ct) =>
        {
            var result = await queryService.GetRetentionAsync(scope, ct);
            return Results.Ok(result);
        }).WithName("GetRetention");

        api.MapGet("/scopes", async (MailboxQueryService queryService, CancellationToken ct) =>
        {
            var scopes = await queryService.GetScopesAsync(ct);
            return Results.Ok(scopes);
        }).WithName("GetScopes");

        api.MapPost("/scopes", async (ScopeDefinition definition, MailboxQueryService queryService, CancellationToken ct) =>
        {
            var saved = await queryService.UpsertScopeAsync(definition, ct);
            return Results.Ok(saved);
        }).WithName("UpsertScope");

        api.MapGet("/collections", async (int? limit, MailboxQueryService queryService, CancellationToken ct) =>
        {
            var runs = await queryService.GetCollectionRunsAsync(limit ?? 25, ct);
            return Results.Ok(runs);
        }).WithName("GetCollectionRuns");

        api.MapGet("/collections/health", async (MailboxQueryService queryService, CancellationToken ct) =>
        {
            var health = await queryService.GetCollectionHealthAsync(ct);
            return Results.Ok(health);
        }).WithName("GetCollectionHealth");

        api.MapGet("/collections/readiness", (CollectionOrchestrator orchestrator) =>
        {
            return Results.Ok(orchestrator.GetCollectorsReadiness());
        }).WithName("GetCollectorReadiness");

        api.MapPost("/collections/run", async (
            CollectionTriggerRequest trigger,
            CollectionOrchestrator orchestrator,
            CancellationToken ct) =>
        {
            if (!Enum.TryParse<CollectorKind>(trigger.Collector, ignoreCase: true, out var kind))
                return Results.BadRequest(new { error = $"Unknown collector '{trigger.Collector}'." });

            var result = await orchestrator.RunCollectionAsync(new CollectionExecutionRequest(
                kind,
                trigger.DemoMailboxCount,
                trigger.DemoHistoryDays,
                trigger.DemoSeed,
                trigger.ReplaceExistingDemoData,
                trigger.WhatIf), ct);

            return Results.Ok(result);
        }).WithName("TriggerCollection");

        api.MapGet("/data/validate", async (MailboxQueryService queryService, CancellationToken ct) =>
        {
            var report = await queryService.ValidateDataAsync(repair: false, cull: false, ct);
            return Results.Ok(report);
        }).WithName("ValidateData");

        api.MapPost("/data/repair", async (bool? cull, MailboxQueryService queryService, CancellationToken ct) =>
        {
            var report = await queryService.ValidateDataAsync(repair: true, cull: cull ?? false, ct);
            return Results.Ok(report);
        }).WithName("RepairData");

        api.MapGet("/data/export/{reportType}", async (
            string reportType,
            string? format,
            string? scope,
            bool? download,
            MailboxQueryService queryService,
            CancellationToken ct) =>
        {
            try
            {
                var export = await queryService.ExportReportAsync(reportType, format ?? "csv", scope, ct);
                if (download == true)
                {
                    return Results.File(Encoding.UTF8.GetBytes(export.Content), export.ContentType, export.FileName);
                }
                return Results.Ok(export);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).WithName("ExportReport");

        api.MapPost("/data/import", async (
            HttpRequest httpRequest,
            CollectionOrchestrator orchestrator,
            CancellationToken ct) =>
        {
            using var reader = new StreamReader(httpRequest.Body, Encoding.UTF8);
            var json = await reader.ReadToEndAsync(ct);
            if (string.IsNullOrWhiteSpace(json))
                return Results.BadRequest(new { error = "Request body must contain legacy data.json or history.json content." });

            try
            {
                var result = await orchestrator.ImportLegacyJsonAsync(json, ct);
                return Results.Ok(result);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).WithName("ImportLegacyJson");

        api.MapGet("/config", (RuntimeConfigService configService) =>
        {
            return Results.Ok(configService.GetConfiguration());
        }).WithName("GetConfiguration");

        api.MapPut("/config", async (
            UpdateConfigurationRequest request,
            RuntimeConfigService configService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await configService.UpdateConfigurationAsync(request, ct);
                return Results.Ok(updated);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).WithName("UpdateConfiguration");

        api.MapGet("/config/raw", async (RuntimeConfigService configService, CancellationToken ct) =>
        {
            var raw = await configService.GetRawConfigFileAsync(ct);
            return Results.Ok(raw);
        }).WithName("GetRawConfigFile");

        api.MapPut("/config/raw", async (
            SaveRawConfigFileRequest request,
            RuntimeConfigService configService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await configService.SaveRawConfigFileAsync(request.JsonContent, ct);
                return Results.Ok(updated);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).WithName("SaveRawConfigFile");

        return api;
    }
}
