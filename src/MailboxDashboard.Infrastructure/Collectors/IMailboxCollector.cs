using MailboxDashboard.Core.Models;

namespace MailboxDashboard.Infrastructure.Collectors;

public sealed record CollectionExecutionRequest(
    CollectorKind Collector,
    int? DemoMailboxCount = null,
    int? DemoHistoryDays = null,
    int? DemoSeed = null,
    bool ReplaceExistingData = false,
    bool WhatIf = false);

public sealed record CollectionPayload(
    CollectorKind Collector,
    string AuthenticationMode,
    bool IsTestData,
    bool PartialCollection,
    IReadOnlyList<MailboxRecord> Mailboxes,
    IReadOnlyList<RetentionPolicyCatalogEntry> RetentionPolicies,
    IReadOnlyList<string> Warnings);

public interface IMailboxCollector
{
    CollectorKind Kind { get; }
    CollectorReadinessDto GetReadiness();
    Task<CollectionPayload> CollectAsync(CollectionExecutionRequest request, CancellationToken cancellationToken = default);
}
