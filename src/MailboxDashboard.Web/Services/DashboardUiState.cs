using MailboxDashboard.Core.Models;

namespace MailboxDashboard.Web.Services;

public sealed record ThemeDefinition(
    string Id,
    string Name,
    string Mode,
    string Bg,
    string Surface,
    string Surface2,
    string Text,
    string Primary,
    string Primary2);

public sealed class DashboardUiState
{
    public static IReadOnlyList<ThemeDefinition> Themes { get; } =
    [
        new("dark", "Aspire Midnight", "dark", "#0b1020", "#121a2e", "#0f1628", "#e6ebf5", "#818cf8", "#38bdf8"),
        new("light", "ECC | Graphite Blue", "light", "#f3f5fb", "#ffffff", "#f7f8fc", "#0f172a", "#4f46e5", "#0ea5e9"),
        new("tokyo-night", "Tokyo Night", "dark", "#1a1b26", "#24283b", "#16161e", "#c0caf5", "#7aa2f7", "#7dcfff"),
        new("rose-noir", "ECC | Rose Noir Atelier", "dark", "#0d1216", "#151d24", "#080c0e", "#f5c3d6", "#fe007f", "#b17ade"),
        new("sticker-party", "ECC | Superstar Sticker Party", "dark", "#110a23", "#1a1135", "#0b0617", "#e8ffd6", "#00aaff", "#aaff00"),
        new("electric-sun", "ECC | Electric Sunshine Club", "dark", "#0c0e09", "#151811", "#080906", "#fcff1a", "#ff2070", "#fcff1a")
    ];

    public string ActiveScopeId { get; private set; } = "all";
    public string SearchQuery { get; private set; } = string.Empty;
    public string ActiveThemeId { get; private set; } = "dark";
    public string Density { get; private set; } = "comfortable";
    public IReadOnlyList<ScopeDefinition> Scopes { get; private set; } = [];
    public CollectionHealthDto? CollectionHealth { get; private set; }

    public event Action? OnChange;

    public string ActiveScopeName => Scopes.FirstOrDefault(s => s.Id == ActiveScopeId)?.Name ?? "All Mailboxes";

    public void SetScopes(IReadOnlyList<ScopeDefinition> scopes)
    {
        Scopes = scopes;
        Notify();
    }

    public void SetCollectionHealth(CollectionHealthDto health)
    {
        CollectionHealth = health;
        Notify();
    }

    public void SetScope(string scopeId)
    {
        if (ActiveScopeId == scopeId) return;
        ActiveScopeId = string.IsNullOrWhiteSpace(scopeId) ? "all" : scopeId;
        Notify();
    }

    public void SetSearch(string query)
    {
        if (SearchQuery == query) return;
        SearchQuery = query ?? string.Empty;
        Notify();
    }

    public void SetTheme(string themeId)
    {
        if (ActiveThemeId == themeId) return;
        ActiveThemeId = themeId;
        Notify();
    }

    public void SetDensity(string density)
    {
        if (Density == density) return;
        Density = density;
        Notify();
    }

    private void Notify() => OnChange?.Invoke();
}
