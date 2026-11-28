using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Services;

namespace MailboxDashboard.Tests;

public sealed class ScopeEvaluationEngineTests
{
    private static MailboxRecord CreateMailbox(
        string displayName,
        string smtp,
        double totalGb = 10,
        double? usagePercent = 20,
        Guid? guid = null) => new()
    {
        ExchangeGuid = guid ?? Guid.NewGuid(),
        DisplayName = displayName,
        PrimarySmtpAddress = smtp,
        Alias = smtp.Split('@')[0],
        TotalGb = totalGb,
        QuotaGb = 50,
        UsagePercent = usagePercent
    };

    [Fact]
    public void MatchesScope_AppliesWildcardsAndExcludesAlwaysWin()
    {
        var scope = new ScopeDefinition
        {
            Id = "finance",
            Name = "Finance",
            Rules = new ScopeRules
            {
                IncludeSmtp = ["*finance*@contoso.com"],
                ExcludeSmtp = ["*test*"]
            }
        };

        var included = CreateMailbox("Finance Ops", "finance.ops@contoso.com");
        var excluded = CreateMailbox("Finance Test", "finance.test@contoso.com");
        var other = CreateMailbox("Legal", "legal@contoso.com");

        Assert.True(ScopeEvaluationEngine.MatchesScope(included, scope));
        Assert.False(ScopeEvaluationEngine.MatchesScope(excluded, scope));
        Assert.False(ScopeEvaluationEngine.MatchesScope(other, scope));
    }

    [Fact]
    public void MatchesScope_SupportsSingleCharWildcardAndRegexAndGuidPinning()
    {
        var pinnedGuid = Guid.NewGuid();
        var scope = new ScopeDefinition
        {
            Id = "special",
            Name = "Special",
            Rules = new ScopeRules
            {
                IncludeGuids = [pinnedGuid],
                IncludeSmtp = ["finance?@contoso.com"],
                IncludeDisplayName = ["re:^Exec\\s+Board"]
            }
        };

        Assert.True(ScopeEvaluationEngine.MatchesScope(CreateMailbox("Random", "other@example.org", guid: pinnedGuid), scope));
        Assert.True(ScopeEvaluationEngine.MatchesScope(CreateMailbox("F1", "finance1@contoso.com"), scope));
        Assert.False(ScopeEvaluationEngine.MatchesScope(CreateMailbox("F12", "finance12@contoso.com"), scope));
        Assert.True(ScopeEvaluationEngine.MatchesScope(CreateMailbox("Exec Board Chair", "chair@contoso.com"), scope));
    }

    [Fact]
    public void MatchesScope_EnforcesMinSizeAndMinUsagePercent()
    {
        var scope = new ScopeDefinition
        {
            Id = "hot",
            Name = "Hot",
            Rules = new ScopeRules { MinSizeGb = 25, MinUsagePercent = 85 }
        };

        Assert.True(ScopeEvaluationEngine.MatchesScope(CreateMailbox("A", "a@c.com", totalGb: 45, usagePercent: 90), scope));
        Assert.False(ScopeEvaluationEngine.MatchesScope(CreateMailbox("B", "b@c.com", totalGb: 20, usagePercent: 90), scope));
        Assert.False(ScopeEvaluationEngine.MatchesScope(CreateMailbox("C", "c@c.com", totalGb: 45, usagePercent: 70), scope));
    }

    [Fact]
    public void MatchesSearch_SupportsPlainSubstringAndWildcards()
    {
        var mb = CreateMailbox("Payroll Enquiries Brisbane", "payroll.enquiries@contoso.com");

        Assert.True(ScopeEvaluationEngine.MatchesSearch(mb, "payroll"));
        Assert.True(ScopeEvaluationEngine.MatchesSearch(mb, "*@contoso.com"));
        Assert.True(ScopeEvaluationEngine.MatchesSearch(mb, "Payroll*Brisbane"));
        Assert.True(ScopeEvaluationEngine.MatchesSearch(mb, mb.ExchangeGuid.ToString("D")[..8]));
        Assert.False(ScopeEvaluationEngine.MatchesSearch(mb, "*@fabrikam.com"));
    }
}
