using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using MailboxDashboard.Core.Services;
using MailboxDashboard.Infrastructure.Collectors;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Tests;

public sealed class CollectorAndMapperTests
{
    [Fact]
    public async Task DemoCollector_IsDeterministicAndCoversAllHealthProfiles()
    {
        var opts = Options.Create(new MailboxDashboardOptions());
        var collector = new DemoDataMailboxCollector(opts);

        var run1 = await collector.CollectAsync(new CollectionExecutionRequest(CollectorKind.Demo, DemoMailboxCount: 80, DemoHistoryDays: 10, DemoSeed: 20260907));
        var run2 = await collector.CollectAsync(new CollectionExecutionRequest(CollectorKind.Demo, DemoMailboxCount: 80, DemoHistoryDays: 10, DemoSeed: 20260907));

        Assert.Equal(80, run1.Mailboxes.Count);
        Assert.Equal(run1.Mailboxes[0].ExchangeGuid, run2.Mailboxes[0].ExchangeGuid);
        Assert.All(run1.Mailboxes, m => Assert.Equal(10, m.Samples.Count));

        // Verify legacy round-trip export & import
        var exportedHistory = LegacyJsonMapper.ExportLegacyHistoryJson(run1.Mailboxes);
        Assert.Equal(64, exportedHistory.Sha256.Length);

        var (kind, parsed, warnings) = LegacyJsonMapper.ParseLegacyJson(exportedHistory.Content);
        Assert.Equal("history.json", kind);
        Assert.Empty(warnings);
        Assert.Equal(80, parsed.Count);
        Assert.Equal(run1.Mailboxes[0].ExchangeGuid, parsed[0].ExchangeGuid);
        Assert.Equal(10, parsed[0].Samples.Count);
    }

    [Fact]
    public void GraphCollector_ValidatesMappingCsvAndRejectsDuplicates()
    {
        var validCsv = """
            GraphUserId,ExchangeGuid
            11111111-1111-1111-1111-111111111111,22222222-2222-2222-2222-222222222222
            33333333-3333-3333-3333-333333333333,44444444-4444-4444-4444-444444444444
            """;

        var parsed = MicrosoftGraphMailboxCollector.ParseMappingCsv(validCsv);
        Assert.Equal(2, parsed.Count);

        var dupCsv = """
            GraphUserId,ExchangeGuid
            11111111-1111-1111-1111-111111111111,22222222-2222-2222-2222-222222222222
            11111111-1111-1111-1111-111111111111,44444444-4444-4444-4444-444444444444
            """;

        Assert.Throws<InvalidOperationException>(() => MicrosoftGraphMailboxCollector.ParseMappingCsv(dupCsv));
    }

    [Fact]
    public void GraphCollector_RejectsConcealedReportIdentities()
    {
        var concealedCsv = """
            Report Refresh Date,User Principal Name,Display Name,Is Deleted,Deleted Date,Created Date,Last Activity Date,Item Count,Storage Used (Byte),Issue Warning Quota (Byte),Prohibit Send Quota (Byte),Prohibit Send/Receive Quota (Byte),Has Archive
            2026-11-27,A1B2C3D4E5F6,Hidden,False,,2024-01-01,2026-11-26,1200,1073741824,52613349376,53687091200,53687091200,True
            """;

        var ex = Assert.Throws<InvalidOperationException>(() => MicrosoftGraphMailboxCollector.ParseUsageReportCsv(concealedCsv));
        Assert.Contains("concealed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GraphCollector_ParsesValidUsageReportCsv()
    {
        var csv = """
            Report Refresh Date,User Principal Name,Display Name,Is Deleted,Deleted Date,Created Date,Last Activity Date,Item Count,Storage Used (Byte),Issue Warning Quota (Byte),Prohibit Send Quota (Byte),Prohibit Send/Receive Quota (Byte),Has Archive
            2026-11-27,alice@contoso.com,Alice,False,,2024-01-01,2026-11-26,1200,10737418240,52613349376,53687091200,53687091200,True
            """;

        var rows = MicrosoftGraphMailboxCollector.ParseUsageReportCsv(csv);
        Assert.Single(rows);
        var alice = rows["alice@contoso.com"];
        Assert.Equal(new DateOnly(2026, 11, 27), alice.ReportRefreshDate);
        Assert.Equal(1200, alice.ItemCount);
        Assert.True(alice.HasArchive);
    }
}
