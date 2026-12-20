using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;

namespace MailboxDashboard.Web.Ui.Services;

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
        new("dark", "M365 Executive Dark", "dark", "#090f1d", "#111b2e", "#0c1424", "#eef4ff", "#2f81f7", "#22d3ee"),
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
    public DashboardVisualizationOptions Visualizations { get; private set; } = new();

    /// <summary>Fires for shell/chrome updates (theme, density, scopes list, collection health, visualizations, or filters).</summary>
    public event Action? OnChange;

    /// <summary>Fires only when active data filters (ActiveScopeId or SearchQuery) change.</summary>
    public event Action? OnFilterChanged;

    public string ActiveScopeName => Scopes.FirstOrDefault(s => s.Id == ActiveScopeId)?.Name ?? "All Mailboxes";

    public void SetVisualizations(DashboardVisualizationOptions visualizations)
    {
        Visualizations = visualizations ?? new DashboardVisualizationOptions();
        OnChange?.Invoke();
    }

    public void SetScopes(IReadOnlyList<ScopeDefinition> scopes)
    {
        Scopes = scopes;
        OnChange?.Invoke();
    }

    public void SetCollectionHealth(CollectionHealthDto health)
    {
        if (CollectionHealth is not null &&
            CollectionHealth.RunId == health.RunId &&
            CollectionHealth.State == health.State &&
            CollectionHealth.CompletedUtc == health.CompletedUtc)
        {
            return;
        }

        CollectionHealth = health;
        OnChange?.Invoke();
    }

    public void SetScope(string scopeId)
    {
        var normalized = string.IsNullOrWhiteSpace(scopeId) ? "all" : scopeId;
        if (ActiveScopeId == normalized) return;
        ActiveScopeId = normalized;
        OnChange?.Invoke();
        OnFilterChanged?.Invoke();
    }

    public void SetSearch(string query)
    {
        var normalized = query ?? string.Empty;
        if (SearchQuery == normalized) return;
        SearchQuery = normalized;
        OnChange?.Invoke();
        OnFilterChanged?.Invoke();
    }

    public void SetTheme(string themeId)
    {
        if (ActiveThemeId == themeId) return;
        ActiveThemeId = themeId;
        OnChange?.Invoke();
    }

    public void SetDensity(string density)
    {
        if (Density == density) return;
        Density = density;
        OnChange?.Invoke();
    }
}
