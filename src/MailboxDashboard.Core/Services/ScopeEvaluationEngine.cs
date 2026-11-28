using System.Text.RegularExpressions;
using MailboxDashboard.Core.Models;

namespace MailboxDashboard.Core.Services;

/// <summary>
/// Evaluates saved mailbox scopes and wildcard search queries (*, ?, and re: regex)
/// with the exact semantics of the reference Exchange Online Mailbox Status Dashboard.
/// </summary>
public static class ScopeEvaluationEngine
{
    public static IReadOnlyList<ScopeDefinition> DefaultScopes { get; } =
    [
        new ScopeDefinition
        {
            Id = "all",
            Name = "All Mailboxes",
            Description = "Every mailbox in the dataset.",
            IsBuiltIn = true,
            Rules = new ScopeRules()
        },
        new ScopeDefinition
        {
            Id = "over-threshold",
            Name = "Attention Required",
            Description = "Mailboxes at or above the warning threshold (85%).",
            IsBuiltIn = true,
            Rules = new ScopeRules { MinUsagePercent = 85.0 }
        },
        new ScopeDefinition
        {
            Id = "large-mailboxes",
            Name = "Large Mailboxes",
            Description = "Mailboxes holding 25 GB or more in the primary store.",
            IsBuiltIn = true,
            Rules = new ScopeRules { MinSizeGb = 25.0 }
        },
        new ScopeDefinition
        {
            Id = "shared-and-admin",
            Name = "Shared & Admin",
            Description = "Shared, service, and administrative mailboxes matched by name.",
            IsBuiltIn = true,
            Rules = new ScopeRules
            {
                IncludeDisplayName = ["*admin*", "*shared*", "*service*", "*support*", "*helpdesk*"],
                ExcludeSmtp = ["*test*"]
            }
        },
        new ScopeDefinition
        {
            Id = "brisbane-site",
            Name = "Brisbane Site",
            Description = "Mailboxes associated with the Brisbane site.",
            IsBuiltIn = true,
            Rules = new ScopeRules
            {
                IncludeDisplayName = ["*Brisbane*"],
                ExcludeSmtp = ["*test*"]
            }
        }
    ];

    public static bool MatchesScope(MailboxRecord mailbox, ScopeDefinition? scope)
    {
        if (scope is null)
            return true;

        var rules = scope.Rules;
        var hasIncludes =
            rules.IncludeGuids.Count > 0 ||
            rules.IncludeSmtp.Count > 0 ||
            rules.IncludeDisplayName.Count > 0;

        if (hasIncludes)
        {
            var matched =
                rules.IncludeGuids.Contains(mailbox.ExchangeGuid) ||
                MatchesAnyPattern(mailbox.PrimarySmtpAddress, rules.IncludeSmtp) ||
                MatchesAnyPattern(mailbox.DisplayName, rules.IncludeDisplayName);

            if (!matched)
                return false;
        }

        // Excludes always win
        if (MatchesAnyPattern(mailbox.PrimarySmtpAddress, rules.ExcludeSmtp))
            return false;

        if (MatchesAnyPattern(mailbox.DisplayName, rules.ExcludeDisplayName))
            return false;

        if (rules.MinSizeGb is > 0 && mailbox.TotalGb < rules.MinSizeGb.Value)
            return false;

        if (rules.MinUsagePercent is > 0 && (mailbox.UsagePercent is null || mailbox.UsagePercent.Value < rules.MinUsagePercent.Value))
            return false;

        return true;
    }

    public static bool MatchesSearch(MailboxRecord mailbox, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var trimmed = query.Trim();
        var hasWildcard = trimmed.Contains('*') || trimmed.Contains('?') || trimmed.StartsWith("re:", StringComparison.OrdinalIgnoreCase);

        if (!hasWildcard)
        {
            return mailbox.DisplayName.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || mailbox.PrimarySmtpAddress.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || (mailbox.Alias?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false)
                || mailbox.ExchangeGuid.ToString("D").Contains(trimmed, StringComparison.OrdinalIgnoreCase);
        }

        return MatchesPattern(mailbox.DisplayName, trimmed)
            || MatchesPattern(mailbox.PrimarySmtpAddress, trimmed)
            || (mailbox.Alias is not null && MatchesPattern(mailbox.Alias, trimmed))
            || MatchesPattern(mailbox.ExchangeGuid.ToString("D"), trimmed);
    }

    public static bool MatchesAnyPattern(string? value, IEnumerable<string>? patterns)
    {
        if (string.IsNullOrEmpty(value) || patterns is null)
            return false;

        foreach (var pattern in patterns)
        {
            if (MatchesPattern(value, pattern))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Case-insensitive wildcard (* and ?) or regex (re:...) matcher.
    /// </summary>
    public static bool MatchesPattern(string? value, string? pattern)
    {
        if (string.IsNullOrEmpty(value) || string.IsNullOrWhiteSpace(pattern))
            return false;

        var trimmed = pattern.Trim();
        if (trimmed.StartsWith("re:", StringComparison.OrdinalIgnoreCase))
        {
            var regexPattern = trimmed[3..];
            try
            {
                return Regex.IsMatch(value, regexPattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        var escaped = "^" + Regex.Escape(trimmed)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";

        return Regex.IsMatch(value, escaped, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
    }
}
