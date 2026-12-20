using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Infrastructure.Services;

public sealed class RuntimeConfigService
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly IOptionsMonitor<MailboxDashboardOptions> _optionsMonitor;
    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _environment;
    private readonly string _startupStorageMode;
    private readonly string _startupSqlitePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string _activeConfigFilePath;
    private DateTimeOffset? _lastSavedUtc;

    public RuntimeConfigService(
        IOptionsMonitor<MailboxDashboardOptions> optionsMonitor,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        _optionsMonitor = optionsMonitor;
        _configuration = configuration;
        _environment = environment;

        var current = optionsMonitor.CurrentValue;
        _startupStorageMode = current.StorageMode;
        _startupSqlitePath = current.SqlitePath;
        _activeConfigFilePath = string.IsNullOrWhiteSpace(current.ConfigFilePath)
            ? "mailbox-dashboard.config.json"
            : current.ConfigFilePath;
    }

    public string ResolveConfigPath(string? overridePath = null)
    {
        var path = string.IsNullOrWhiteSpace(overridePath) ? _activeConfigFilePath : overridePath.Trim();
        return Path.IsPathRooted(path)
            ? path
            : Path.GetFullPath(Path.Combine(_environment.ContentRootPath, path));
    }

    public AppConfigurationDto GetConfiguration()
    {
        var current = _optionsMonitor.CurrentValue;
        var resolved = ResolveConfigPath();
        var exists = File.Exists(resolved);
        DateTimeOffset? lastWrite = _lastSavedUtc ?? (exists ? File.GetLastWriteTimeUtc(resolved) : null);

        var restartRequired =
            !string.Equals(current.StorageMode, _startupStorageMode, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(current.SqlitePath, _startupSqlitePath, StringComparison.OrdinalIgnoreCase);

        return new AppConfigurationDto(
            ConfigFilePath: _activeConfigFilePath,
            ResolvedConfigFilePath: resolved,
            ConfigFileExists: exists,
            LastSavedUtc: lastWrite,
            RestartRequiredForStorageChange: restartRequired,
            StorageMode: current.StorageMode,
            SqlitePath: current.SqlitePath,
            Thresholds: new ThresholdOptions
            {
                WarningPercent = current.Thresholds.WarningPercent,
                CriticalPercent = current.Thresholds.CriticalPercent
            },
            Monitoring: new MonitoringOptions
            {
                StaleAfterMinutes = current.Monitoring.StaleAfterMinutes
            },
            Collection: new CollectionOptions
            {
                DefaultCollector = current.Collection.DefaultCollector,
                SeedDemoDataOnStartup = current.Collection.SeedDemoDataOnStartup,
                EnableScheduledCollection = current.Collection.EnableScheduledCollection,
                IntervalMinutes = current.Collection.IntervalMinutes,
                MaxHistorySamples = current.Collection.MaxHistorySamples,
                DemoMailboxCount = current.Collection.DemoMailboxCount,
                DemoHistoryDays = current.Collection.DemoHistoryDays,
                DemoDomain = current.Collection.DemoDomain,
                DemoSeed = current.Collection.DemoSeed
            },
            Graph: new GraphConfigDto(
                TenantId: current.Graph.TenantId,
                ClientId: current.Graph.ClientId,
                HasClientSecret: !string.IsNullOrWhiteSpace(current.Graph.ClientSecret),
                CertificatePath: current.Graph.CertificatePath,
                HasCertificatePassword: !string.IsNullOrWhiteSpace(current.Graph.CertificatePassword),
                MappingCsvPath: current.Graph.MappingCsvPath,
                UsagePeriod: current.Graph.UsagePeriod,
                IncludeUserPurpose: current.Graph.IncludeUserPurpose),
            ExchangeOnline: new ExchangeOnlineOptions
            {
                Organization = current.ExchangeOnline.Organization,
                AppId = current.ExchangeOnline.AppId,
                CertificateThumbprint = current.ExchangeOnline.CertificateThumbprint,
                UserPrincipalName = current.ExchangeOnline.UserPrincipalName,
                AuthenticationMode = current.ExchangeOnline.AuthenticationMode,
                PowerShellExecutable = current.ExchangeOnline.PowerShellExecutable,
                CollectorScriptPath = current.ExchangeOnline.CollectorScriptPath,
                MailboxesCsvPath = current.ExchangeOnline.MailboxesCsvPath,
                TimeoutSeconds = current.ExchangeOnline.TimeoutSeconds
            },
            Notifications: new NotificationOptions
            {
                Enabled = current.Notifications.Enabled,
                SenderMailbox = current.Notifications.SenderMailbox,
                Recipients = [.. current.Notifications.Recipients]
            },
            Visualizations: new DashboardVisualizationOptions
            {
                LayoutPreset = current.Visualizations.LayoutPreset,
                TenantDisplayName = current.Visualizations.TenantDisplayName,
                KpiStripStyle = current.Visualizations.KpiStripStyle,
                HealthChartType = current.Visualizations.HealthChartType,
                StorageTrendChartType = current.Visualizations.StorageTrendChartType,
                SecondaryTrendChartType = current.Visualizations.SecondaryTrendChartType,
                QuotaChartType = current.Visualizations.QuotaChartType,
                TopConsumersChartType = current.Visualizations.TopConsumersChartType,
                ActivityChartType = current.Visualizations.ActivityChartType,
                DefaultPermissionsView = current.Visualizations.DefaultPermissionsView,
                ShowMailboxTableOnOverview = current.Visualizations.ShowMailboxTableOnOverview
            });
    }

    public async Task<AppConfigurationDto> UpdateConfigurationAsync(
        UpdateConfigurationRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = _optionsMonitor.CurrentValue;

            if (!string.IsNullOrWhiteSpace(request.ConfigFilePath))
            {
                _activeConfigFilePath = request.ConfigFilePath.Trim();
            }

            var effectiveClientSecret = request.GraphClearClientSecret
                ? string.Empty
                : !string.IsNullOrEmpty(request.GraphNewClientSecret)
                    ? request.GraphNewClientSecret
                    : current.Graph.ClientSecret;

            var effectiveCertPassword = request.GraphClearCertificatePassword
                ? string.Empty
                : !string.IsNullOrEmpty(request.GraphNewCertificatePassword)
                    ? request.GraphNewCertificatePassword
                    : current.Graph.CertificatePassword;

            var next = new MailboxDashboardOptions
            {
                ConfigFilePath = _activeConfigFilePath,
                StorageMode = string.IsNullOrWhiteSpace(request.StorageMode) ? "Auto" : request.StorageMode.Trim(),
                SqlitePath = string.IsNullOrWhiteSpace(request.SqlitePath) ? "data/mailbox-dashboard.db" : request.SqlitePath.Trim(),
                Thresholds = new ThresholdOptions
                {
                    WarningPercent = request.Thresholds.WarningPercent,
                    CriticalPercent = request.Thresholds.CriticalPercent
                },
                Monitoring = new MonitoringOptions
                {
                    StaleAfterMinutes = request.Monitoring.StaleAfterMinutes
                },
                Collection = new CollectionOptions
                {
                    DefaultCollector = string.IsNullOrWhiteSpace(request.Collection.DefaultCollector) ? "Demo" : request.Collection.DefaultCollector.Trim(),
                    SeedDemoDataOnStartup = request.Collection.SeedDemoDataOnStartup,
                    EnableScheduledCollection = request.Collection.EnableScheduledCollection,
                    IntervalMinutes = request.Collection.IntervalMinutes,
                    MaxHistorySamples = request.Collection.MaxHistorySamples,
                    DemoMailboxCount = request.Collection.DemoMailboxCount,
                    DemoHistoryDays = request.Collection.DemoHistoryDays,
                    DemoDomain = string.IsNullOrWhiteSpace(request.Collection.DemoDomain) ? "contoso.com" : request.Collection.DemoDomain.Trim(),
                    DemoSeed = request.Collection.DemoSeed
                },
                Graph = new GraphCollectorOptions
                {
                    TenantId = request.GraphTenantId?.Trim() ?? string.Empty,
                    ClientId = request.GraphClientId?.Trim() ?? string.Empty,
                    ClientSecret = effectiveClientSecret,
                    CertificatePath = request.GraphCertificatePath?.Trim() ?? string.Empty,
                    CertificatePassword = effectiveCertPassword,
                    MappingCsvPath = request.GraphMappingCsvPath?.Trim() ?? string.Empty,
                    UsagePeriod = string.IsNullOrWhiteSpace(request.GraphUsagePeriod) ? "D7" : request.GraphUsagePeriod.Trim(),
                    IncludeUserPurpose = request.GraphIncludeUserPurpose
                },
                ExchangeOnline = new ExchangeOnlineOptions
                {
                    Organization = request.ExchangeOnline.Organization?.Trim() ?? string.Empty,
                    AppId = request.ExchangeOnline.AppId?.Trim() ?? string.Empty,
                    CertificateThumbprint = request.ExchangeOnline.CertificateThumbprint?.Trim() ?? string.Empty,
                    UserPrincipalName = request.ExchangeOnline.UserPrincipalName?.Trim() ?? string.Empty,
                    AuthenticationMode = string.IsNullOrWhiteSpace(request.ExchangeOnline.AuthenticationMode) ? "Certificate" : request.ExchangeOnline.AuthenticationMode.Trim(),
                    PowerShellExecutable = string.IsNullOrWhiteSpace(request.ExchangeOnline.PowerShellExecutable) ? "pwsh" : request.ExchangeOnline.PowerShellExecutable.Trim(),
                    CollectorScriptPath = request.ExchangeOnline.CollectorScriptPath?.Trim() ?? string.Empty,
                    MailboxesCsvPath = request.ExchangeOnline.MailboxesCsvPath?.Trim() ?? string.Empty,
                    TimeoutSeconds = request.ExchangeOnline.TimeoutSeconds
                },
                Notifications = new NotificationOptions
                {
                    Enabled = request.Notifications.Enabled,
                    SenderMailbox = request.Notifications.SenderMailbox?.Trim() ?? string.Empty,
                    Recipients = request.Notifications.Recipients
                        .Where(r => !string.IsNullOrWhiteSpace(r))
                        .Select(r => r.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList()
                },
                Visualizations = new DashboardVisualizationOptions
                {
                    LayoutPreset = string.IsNullOrWhiteSpace(request.Visualizations.LayoutPreset) ? "Executive" : request.Visualizations.LayoutPreset.Trim(),
                    TenantDisplayName = string.IsNullOrWhiteSpace(request.Visualizations.TenantDisplayName) ? "Contoso Enterprise" : request.Visualizations.TenantDisplayName.Trim(),
                    KpiStripStyle = string.IsNullOrWhiteSpace(request.Visualizations.KpiStripStyle) ? "Executive6" : request.Visualizations.KpiStripStyle.Trim(),
                    HealthChartType = string.IsNullOrWhiteSpace(request.Visualizations.HealthChartType) ? "Donut" : request.Visualizations.HealthChartType.Trim(),
                    StorageTrendChartType = string.IsNullOrWhiteSpace(request.Visualizations.StorageTrendChartType) ? "AreaLine" : request.Visualizations.StorageTrendChartType.Trim(),
                    SecondaryTrendChartType = string.IsNullOrWhiteSpace(request.Visualizations.SecondaryTrendChartType) ? "GroupedBars" : request.Visualizations.SecondaryTrendChartType.Trim(),
                    QuotaChartType = string.IsNullOrWhiteSpace(request.Visualizations.QuotaChartType) ? "HorizontalBars" : request.Visualizations.QuotaChartType.Trim(),
                    TopConsumersChartType = string.IsNullOrWhiteSpace(request.Visualizations.TopConsumersChartType) ? "RankedTable" : request.Visualizations.TopConsumersChartType.Trim(),
                    ActivityChartType = string.IsNullOrWhiteSpace(request.Visualizations.ActivityChartType) ? "ExecutivePanel" : request.Visualizations.ActivityChartType.Trim(),
                    DefaultPermissionsView = string.IsNullOrWhiteSpace(request.Visualizations.DefaultPermissionsView) ? "mindmap" : request.Visualizations.DefaultPermissionsView.Trim(),
                    ShowMailboxTableOnOverview = request.Visualizations.ShowMailboxTableOnOverview
                }
            };

            await PersistOptionsAsync(next, cancellationToken);
            return GetConfiguration();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RawConfigFileDto> GetRawConfigFileAsync(CancellationToken cancellationToken = default)
    {
        var resolved = ResolveConfigPath();
        if (File.Exists(resolved))
        {
            var raw = await File.ReadAllTextAsync(resolved, Encoding.UTF8, cancellationToken);
            return new RawConfigFileDto(_activeConfigFilePath, resolved, true, raw);
        }

        // Synthesize current effective options (with secrets redacted) as a starter JSON template
        var current = _optionsMonitor.CurrentValue;
        var sanitized = new MailboxDashboardOptions
        {
            ConfigFilePath = _activeConfigFilePath,
            StorageMode = current.StorageMode,
            SqlitePath = current.SqlitePath,
            Thresholds = current.Thresholds,
            Monitoring = current.Monitoring,
            Collection = current.Collection,
            Graph = new GraphCollectorOptions
            {
                TenantId = current.Graph.TenantId,
                ClientId = current.Graph.ClientId,
                ClientSecret = string.IsNullOrWhiteSpace(current.Graph.ClientSecret) ? string.Empty : "***KEEP_EXISTING***",
                CertificatePath = current.Graph.CertificatePath,
                CertificatePassword = string.IsNullOrWhiteSpace(current.Graph.CertificatePassword) ? string.Empty : "***KEEP_EXISTING***",
                MappingCsvPath = current.Graph.MappingCsvPath,
                UsagePeriod = current.Graph.UsagePeriod,
                IncludeUserPurpose = current.Graph.IncludeUserPurpose
            },
            ExchangeOnline = current.ExchangeOnline,
            Notifications = current.Notifications,
            Visualizations = current.Visualizations
        };

        var wrapper = new Dictionary<string, object>
        {
            [MailboxDashboardOptions.SectionName] = sanitized
        };
        var json = JsonSerializer.Serialize(wrapper, PrettyJsonOptions);
        return new RawConfigFileDto(_activeConfigFilePath, resolved, false, json);
    }

    public async Task<AppConfigurationDto> SaveRawConfigFileAsync(
        string jsonContent,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jsonContent))
            throw new ArgumentException("JSON configuration content cannot be empty.");

        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(jsonContent);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"Invalid JSON syntax: {ex.Message}");
        }

        if (rootNode is not JsonObject obj)
            throw new ArgumentException("Configuration JSON must be a JSON object.");

        var sectionNode = obj.TryGetPropertyValue(MailboxDashboardOptions.SectionName, out var inner) && inner is JsonObject
            ? inner
            : obj;

        MailboxDashboardOptions? parsed;
        try
        {
            parsed = sectionNode.Deserialize<MailboxDashboardOptions>(PrettyJsonOptions);
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"Unable to bind MailboxDashboard options: {ex.Message}");
        }

        if (parsed is null)
            throw new ArgumentException("Parsed configuration was empty.");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = _optionsMonitor.CurrentValue;
            if (parsed.Graph.ClientSecret == "***KEEP_EXISTING***")
                parsed.Graph.ClientSecret = current.Graph.ClientSecret;
            if (parsed.Graph.CertificatePassword == "***KEEP_EXISTING***")
                parsed.Graph.CertificatePassword = current.Graph.CertificatePassword;

            await PersistOptionsAsync(parsed, cancellationToken);
            return GetConfiguration();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PersistOptionsAsync(MailboxDashboardOptions options, CancellationToken cancellationToken)
    {
        var resolved = ResolveConfigPath();
        var dir = Path.GetDirectoryName(resolved);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var wrapper = new Dictionary<string, object>
        {
            [MailboxDashboardOptions.SectionName] = options
        };
        var json = JsonSerializer.Serialize(wrapper, PrettyJsonOptions);

        var tempPath = $"{resolved}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tempPath, json, Encoding.UTF8, cancellationToken);
        File.Move(tempPath, resolved, overwrite: true);

        _lastSavedUtc = DateTimeOffset.UtcNow;

        if (_configuration is IConfigurationRoot configRoot)
        {
            configRoot.Reload();
        }
    }

    private static void ValidateRequest(UpdateConfigurationRequest req)
    {
        if (req.Thresholds.WarningPercent <= 0 || req.Thresholds.WarningPercent >= 100)
            throw new ArgumentException("Warning threshold must be between 1 and 99.");
        if (req.Thresholds.CriticalPercent <= req.Thresholds.WarningPercent || req.Thresholds.CriticalPercent > 200)
            throw new ArgumentException("Critical threshold must be greater than Warning threshold and at most 200.");
        if (req.Monitoring.StaleAfterMinutes < 1)
            throw new ArgumentException("StaleAfterMinutes must be at least 1.");
        if (req.Collection.IntervalMinutes < 1)
            throw new ArgumentException("Collection IntervalMinutes must be at least 1.");
        if (req.Collection.MaxHistorySamples < 1)
            throw new ArgumentException("MaxHistorySamples must be at least 1.");
        if (req.ExchangeOnline.TimeoutSeconds < 10)
            throw new ArgumentException("Exchange Online TimeoutSeconds must be at least 10.");
    }
}
