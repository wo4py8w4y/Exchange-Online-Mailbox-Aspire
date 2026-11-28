using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Services;

namespace MailboxDashboard.Tests;

public sealed class MailboxValidationEngineTests
{
    [Fact]
    public void Validate_TreatsOverQuotaAsWarningAndUnlimitedAsValid()
    {
        var now = DateTimeOffset.UtcNow;
        var overQuota = new MailboxRecord
        {
            ExchangeGuid = Guid.NewGuid(),
            PrimarySmtpAddress = "over@contoso.com",
            DisplayName = "Over Quota",
            TotalGb = 78.0,
            ItemCount = 50000,
            QuotaGb = 50.0,
            UsagePercent = 156.0,
            Samples = [new MailboxSample { TimestampUtc = now, SizeGb = 78.0, ItemCount = 50000, QuotaGb = 50.0, UsagePercent = 156.0 }]
        };

        var unlimited = new MailboxRecord
        {
            ExchangeGuid = Guid.NewGuid(),
            PrimarySmtpAddress = "unl@contoso.com",
            DisplayName = "Unlimited",
            TotalGb = 250.0,
            ItemCount = 120000,
            QuotaGb = null,
            UsagePercent = null,
            Samples = [new MailboxSample { TimestampUtc = now, SizeGb = 250.0, ItemCount = 120000, QuotaGb = null, UsagePercent = null }]
        };

        var report = MailboxValidationEngine.Validate([overQuota, unlimited]);

        Assert.True(report.IsValid);
        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Contains(report.Issues, i => i.Code == "OVER_QUOTA" && i.Severity == "Warning");
        // Over-quota must never be clamped
        Assert.Equal(156.0, overQuota.UsagePercent);
    }

    [Fact]
    public void Validate_RepairsUsageDriftAndNegativeValuesAndCullsMissingGuid()
    {
        var now = DateTimeOffset.UtcNow;
        var broken = new MailboxRecord
        {
            ExchangeGuid = Guid.NewGuid(),
            PrimarySmtpAddress = "repairme@contoso.com",
            DisplayName = "",
            TotalGb = 25.0,
            ItemCount = -5,
            QuotaGb = 50.0,
            UsagePercent = 10.0, // wrong, should be 50%
            Samples =
            [
                new MailboxSample { TimestampUtc = now, SizeGb = 25.0, ItemCount = 10, QuotaGb = 50.0, UsagePercent = 50.0 },
                new MailboxSample { TimestampUtc = now, SizeGb = 25.0, ItemCount = 10, QuotaGb = 50.0, UsagePercent = 50.0 } // duplicate timestamp
            ]
        };

        var emptyGuid = new MailboxRecord
        {
            ExchangeGuid = Guid.Empty,
            PrimarySmtpAddress = "noguid@contoso.com",
            DisplayName = "Bad"
        };

        var report = MailboxValidationEngine.Validate([broken, emptyGuid], repair: true, cull: true);

        Assert.True(report.RepairedCount >= 3);
        Assert.Equal(1, report.CulledCount);
        Assert.Equal("repairme", broken.DisplayName);
        Assert.Equal(0, broken.ItemCount);
        Assert.Equal(50.0, broken.UsagePercent);
        Assert.Single(broken.Samples);
    }
}
