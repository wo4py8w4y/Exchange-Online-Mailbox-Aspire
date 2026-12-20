using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using MailboxDashboard.Infrastructure.Data;
using MailboxDashboard.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Infrastructure.Services;

public sealed record AlertEvaluationOutcome(
    bool Enabled,
    NotificationDeliveryStatus DeliveryStatus,
    int TransitionCount,
    string? ErrorSummary);

public sealed class AlertNotificationService(
    MailboxDbContext db,
    IHttpClientFactory httpClientFactory,
    IOptionsSnapshot<MailboxDashboardOptions> options,
    ILogger<AlertNotificationService> logger)
{
    public async Task<AlertEvaluationOutcome> EvaluateAndNotifyAsync(
        bool isTestData,
        bool whatIf,
        CancellationToken cancellationToken = default)
    {
        var cfg = options.Value;
        var mailboxes = await db.Mailboxes.AsNoTracking().ToListAsync(cancellationToken);
        var existingStates = await db.AlertStates.ToDictionaryAsync(a => a.ExchangeGuid, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        var transitions = new List<(MailboxRecord Mailbox, AlertSeverity Previous, AlertSeverity Current)>();

        foreach (var mb in mailboxes)
        {
            var health = MailboxStatusCalculator.CalculateHealthStatus(
                mb.QuotaGb, mb.UsagePercent, cfg.Thresholds.WarningPercent, cfg.Thresholds.CriticalPercent);
            var currentSeverity = MailboxStatusCalculator.ToAlertSeverity(health);

            if (!existingStates.TryGetValue(mb.ExchangeGuid, out var state))
            {
                if (currentSeverity != AlertSeverity.Normal)
                {
                    transitions.Add((mb, AlertSeverity.Normal, currentSeverity));
                    if (!whatIf)
                    {
                        db.AlertStates.Add(new AlertStateRecord
                        {
                            ExchangeGuid = mb.ExchangeGuid,
                            PrimarySmtpAddress = mb.PrimarySmtpAddress,
                            DisplayName = mb.DisplayName,
                            LastSeverity = currentSeverity,
                            LastUsagePercent = mb.UsagePercent,
                            LastTransitionUtc = now,
                            LastEvaluatedUtc = now
                        });
                    }
                }
            }
            else
            {
                if (state.LastSeverity != currentSeverity)
                {
                    transitions.Add((mb, state.LastSeverity, currentSeverity));
                    if (!whatIf)
                    {
                        state.LastSeverity = currentSeverity;
                        state.LastTransitionUtc = now;
                    }
                }

                if (!whatIf)
                {
                    state.PrimarySmtpAddress = mb.PrimarySmtpAddress;
                    state.DisplayName = mb.DisplayName;
                    state.LastUsagePercent = mb.UsagePercent;
                    state.LastEvaluatedUtc = now;
                }
            }
        }

        if (transitions.Count > 0)
        {
            MailboxTelemetry.AlertTransitionsTotal.Add(transitions.Count);
        }

        if (!whatIf)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        var notifyCfg = cfg.Notifications;
        if (!notifyCfg.Enabled)
        {
            return new AlertEvaluationOutcome(false, NotificationDeliveryStatus.Disabled, transitions.Count, null);
        }

        if (isTestData)
        {
            return new AlertEvaluationOutcome(true, NotificationDeliveryStatus.SkippedTestData, transitions.Count, null);
        }

        if (transitions.Count == 0)
        {
            return new AlertEvaluationOutcome(true, NotificationDeliveryStatus.NoChanges, 0, null);
        }

        if (whatIf)
        {
            return new AlertEvaluationOutcome(true, NotificationDeliveryStatus.WhatIf, transitions.Count, null);
        }

        try
        {
            await SendGraphAlertEmailAsync(cfg, transitions, cancellationToken);
            return new AlertEvaluationOutcome(true, NotificationDeliveryStatus.Sent, transitions.Count, null);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to deliver alert notification email via Microsoft Graph Mail.Send.");
            return new AlertEvaluationOutcome(true, NotificationDeliveryStatus.Failed, transitions.Count, ex.Message);
        }
    }

    private async Task SendGraphAlertEmailAsync(
        MailboxDashboardOptions cfg,
        List<(MailboxRecord Mailbox, AlertSeverity Previous, AlertSeverity Current)> transitions,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(cfg.Notifications.SenderMailbox) || cfg.Notifications.Recipients.Count == 0)
            throw new InvalidOperationException("Notifications SenderMailbox and Recipients must be configured.");

        var graph = cfg.Graph;
        if (string.IsNullOrWhiteSpace(graph.TenantId) || string.IsNullOrWhiteSpace(graph.ClientId) || string.IsNullOrWhiteSpace(graph.ClientSecret))
            throw new InvalidOperationException("Microsoft Graph credentials are required to send notifications via Mail.Send.");

        var credential = new ClientSecretCredential(graph.TenantId, graph.ClientId, graph.ClientSecret);
        var token = await credential.GetTokenAsync(new TokenRequestContext(["https://graph.microsoft.com/.default"]), cancellationToken);

        var bodyLines = new StringBuilder();
        bodyLines.AppendLine($"Exchange Online Mailbox Dashboard detected {transitions.Count} threshold state transition(s):");
        bodyLines.AppendLine();
        foreach (var (mb, prev, curr) in transitions)
        {
            bodyLines.AppendLine($"- {mb.DisplayName} ({mb.PrimarySmtpAddress}): {prev} -> {curr} ({mb.UsagePercent?.ToString("F1") ?? "N/A"}% | {mb.TotalGb:F2} GB)");
        }

        var message = new
        {
            message = new
            {
                subject = $"[MailboxDashboard] {transitions.Count} mailbox threshold transition(s)",
                body = new { contentType = "Text", content = bodyLines.ToString() },
                toRecipients = cfg.Notifications.Recipients.Select(r => new { emailAddress = new { address = r } }).ToArray()
            },
            saveToSentItems = false
        };

        var client = httpClientFactory.CreateClient("MicrosoftGraph");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        var uri = $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(cfg.Notifications.SenderMailbox)}/sendMail";
        using var content = new StringContent(JsonSerializer.Serialize(message), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(uri, content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
