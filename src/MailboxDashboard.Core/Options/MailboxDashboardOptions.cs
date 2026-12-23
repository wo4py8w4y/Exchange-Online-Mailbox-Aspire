namespace MailboxDashboard.Core.Options;

public sealed class MailboxDashboardOptions
{
    public const string SectionName = "MailboxDashboard";

    public string ConfigFilePath { get; set; } = "mailbox-dashboard.config.json";
    public string StorageMode { get; set; } = "Auto"; // Auto | Postgres | Sqlite
    public string SqlitePath { get; set; } = "data/mailbox-dashboard.db";
    public ThresholdOptions Thresholds { get; set; } = new();
    public MonitoringOptions Monitoring { get; set; } = new();
    public CollectionOptions Collection { get; set; } = new();
    public GraphCollectorOptions Graph { get; set; } = new();
    public ExchangeOnlineOptions ExchangeOnline { get; set; } = new();
    public NotificationOptions Notifications { get; set; } = new();
    public DashboardVisualizationOptions Visualizations { get; set; } = new();
}

public sealed class ThresholdOptions
{
    public double WarningPercent { get; set; } = 85.0;
    public double CriticalPercent { get; set; } = 94.0;
}

public sealed class MonitoringOptions
{
    public int StaleAfterMinutes { get; set; } = 60;
}

public sealed class CollectionOptions
{
    public string DefaultCollector { get; set; } = "Demo"; // Demo | MicrosoftGraph | ExchangeOnlinePowerShell
    public bool SeedDemoDataOnStartup { get; set; } = true;
    public bool EnableScheduledCollection { get; set; } = true;
    public int IntervalMinutes { get; set; } = 60;
    public int MaxHistorySamples { get; set; } = 365;
    public int DemoMailboxCount { get; set; } = 120;
    public int DemoHistoryDays { get; set; } = 30;
    public string DemoDomain { get; set; } = "contoso.com";
    public int DemoSeed { get; set; } = 20260907;
}

public sealed class GraphCollectorOptions
{
    public string TenantId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string CertificatePath { get; set; } = string.Empty;
    public string CertificatePassword { get; set; } = string.Empty;
    public string MappingCsvPath { get; set; } = string.Empty;
    public string UsagePeriod { get; set; } = "D7";
    public bool IncludeUserPurpose { get; set; } = true;
}

public sealed class ExchangeOnlineOptions
{
    public string Organization { get; set; } = string.Empty;
    public string AppId { get; set; } = string.Empty;
    public string CertificateThumbprint { get; set; } = string.Empty;
    public string UserPrincipalName { get; set; } = string.Empty;
    public string AuthenticationMode { get; set; } = "Certificate"; // Certificate | Delegated
    public string PowerShellExecutable { get; set; } = "pwsh";
    public string CollectorScriptPath { get; set; } = string.Empty;
    public string MailboxesCsvPath { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 600;
}

public sealed class NotificationOptions
{
    public bool Enabled { get; set; }
    public string SenderMailbox { get; set; } = string.Empty;
    public List<string> Recipients { get; set; } = [];
}

public sealed class DashboardVisualizationOptions
{
    public string LayoutPreset { get; set; } = "Executive"; // Executive | Neon | Custom
    public string TenantDisplayName { get; set; } = "Contoso Enterprise";
    public string KpiStripStyle { get; set; } = "Executive6"; // Executive6 | Neon4
    public string HealthChartType { get; set; } = "Donut"; // Donut | ConcentricRings | HorizontalBars
    public string StorageTrendChartType { get; set; } = "AreaLine"; // AreaLine | GroupedBars
    public string SecondaryTrendChartType { get; set; } = "GroupedBars"; // GroupedBars | AreaLine | Hidden
    public string QuotaChartType { get; set; } = "HorizontalBars"; // HorizontalBars | QuotaTube
    public string TopConsumersChartType { get; set; } = "RankedTable"; // RankedTable | HexCluster
    public string ActivityChartType { get; set; } = "ExecutivePanel"; // ExecutivePanel | SankeyAndWheel
    public string DefaultPermissionsView { get; set; } = "mindmap"; // mindmap | circular | simple | table
    public bool ShowMailboxTableOnOverview { get; set; } = true;
}

