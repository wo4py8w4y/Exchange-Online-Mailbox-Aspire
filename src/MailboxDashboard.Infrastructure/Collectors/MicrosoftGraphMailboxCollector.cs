using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Infrastructure.Collectors;

/// <summary>
/// Native C# Microsoft Graph v1.0 mailbox collector faithfully porting MailboxDashboard.Graph.psm1:
/// - Least-privileged app-only permissions: Reports.Read.All, User.Read.All, MailboxSettings.Read
/// - Durable GraphUserId -> ExchangeGuid mapping (never fabricates ExchangeGuid)
/// - Refuses concealed usage-report identities rather than guessing
/// - Explicitly records Exchange-only fields in UnavailableFieldsJson so UI never displays misleading zeroes
/// </summary>
public sealed class MicrosoftGraphMailboxCollector(
    IHttpClientFactory httpClientFactory,
    IOptionsSnapshot<MailboxDashboardOptions> options,
    ILogger<MicrosoftGraphMailboxCollector> logger) : IMailboxCollector
{
    public static readonly string[] UnavailableGraphFields =
    [
        "ArchiveSizeGB",
        "ArchiveItemCount",
        "LastLogonTime",
        "Permissions",
        "Retention",
        "LicenseRequired"
    ];

    public CollectorKind Kind => CollectorKind.MicrosoftGraph;

    public CollectorReadinessDto GetReadiness()
    {
        var cfg = options.Value.Graph;
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(cfg.TenantId)) missing.Add("MailboxDashboard:Graph:TenantId");
        if (string.IsNullOrWhiteSpace(cfg.ClientId)) missing.Add("MailboxDashboard:Graph:ClientId");
        if (string.IsNullOrWhiteSpace(cfg.ClientSecret) && string.IsNullOrWhiteSpace(cfg.CertificatePath))
            missing.Add("MailboxDashboard:Graph:ClientSecret or CertificatePath");
        if (string.IsNullOrWhiteSpace(cfg.MappingCsvPath) || !File.Exists(cfg.MappingCsvPath))
            missing.Add("MailboxDashboard:Graph:MappingCsvPath (existing CSV with GraphUserId,ExchangeGuid)");

        var configured = missing.Count == 0;
        var summary = configured
            ? $"Configured for tenant '{cfg.TenantId}' using app-only Graph v1.0 (period {cfg.UsagePeriod})."
            : $"Missing configuration: {string.Join(", ", missing)}.";

        return new CollectorReadinessDto(
            Kind.ToString(),
            configured,
            summary,
            [
                "Entra App with application permissions: Reports.Read.All, User.Read.All, MailboxSettings.Read (admin consented)",
                "Tenant reports privacy setting must expose user identities (not concealed)",
                "Durable CSV mapping GraphUserId -> ExchangeGuid"
            ]);
    }

    public async Task<CollectionPayload> CollectAsync(CollectionExecutionRequest request, CancellationToken cancellationToken = default)
    {
        var cfg = options.Value.Graph;
        var readiness = GetReadiness();
        if (!readiness.IsConfigured)
            throw new InvalidOperationException($"Microsoft Graph collector is not configured. {readiness.Summary}");

        var mappings = ParseMappingCsv(await File.ReadAllTextAsync(cfg.MappingCsvPath, cancellationToken));
        var token = await AcquireAccessTokenAsync(cfg, cancellationToken);

        var client = httpClientFactory.CreateClient("MicrosoftGraph");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var period = string.IsNullOrWhiteSpace(cfg.UsagePeriod) ? "D7" : cfg.UsagePeriod;
        var reportCsv = await GetStringWithRetryAsync(
            client,
            $"https://graph.microsoft.com/v1.0/reports/getMailboxUsageDetail(period='{period}')",
            cancellationToken);

        var usageRows = ParseUsageReportCsv(reportCsv);
        var usersById = await FetchDirectoryUsersAsync(client, cancellationToken);

        var mailboxes = new List<MailboxRecord>(mappings.Count);
        var warnings = new List<string>();
        var unavailableJson = JsonSerializer.Serialize(UnavailableGraphFields);

        foreach (var mapping in mappings)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!usersById.TryGetValue(mapping.GraphUserId, out var user))
            {
                warnings.Add($"Mapped GraphUserId {mapping.GraphUserId:D} was not found in Entra directory.");
                continue;
            }

            if (!usageRows.TryGetValue(user.UserPrincipalName, out var usage) &&
                !usageRows.TryGetValue(user.PrimarySmtpAddress, out usage))
            {
                warnings.Add($"No Graph mailbox usage report row found for {user.PrimarySmtpAddress}.");
                continue;
            }

            string? userPurpose = null;
            if (cfg.IncludeUserPurpose)
            {
                userPurpose = await TryFetchUserPurposeAsync(client, mapping.GraphUserId, cancellationToken);
            }

            var recipientType = MapUserPurposeToRecipientType(userPurpose);
            var sizeGb = Math.Round(usage.StorageUsedBytes / (1024.0 * 1024.0 * 1024.0), 2);
            double? quotaGb = usage.ProhibitSendReceiveQuotaBytes > 0
                ? Math.Round(usage.ProhibitSendReceiveQuotaBytes / (1024.0 * 1024.0 * 1024.0), 2)
                : null;
            var usagePercent = MailboxStatusCalculator.CalculateUsagePercent(sizeGb, quotaGb);
            var sampleTimestamp = new DateTimeOffset(usage.ReportRefreshDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

            var sample = new MailboxSample
            {
                ExchangeGuid = mapping.ExchangeGuid,
                TimestampUtc = sampleTimestamp,
                SizeGb = sizeGb,
                ItemCount = usage.ItemCount,
                QuotaGb = quotaGb,
                UsagePercent = usagePercent,
                LastLogonTime = null, // Graph does not provide LastLogonTime
                LastActivityDate = usage.LastActivityDate.HasValue
                    ? new DateTimeOffset(usage.LastActivityDate.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
                    : null,
                ArchiveEnabled = usage.HasArchive,
                ArchiveSizeGb = null,
                ArchiveItemCount = null,
                PermissionCount = null,
                DataSource = "MicrosoftGraph",
                ReportRefreshDate = usage.ReportRefreshDate,
                UnavailableFieldsJson = unavailableJson
            };

            mailboxes.Add(new MailboxRecord
            {
                ExchangeGuid = mapping.ExchangeGuid,
                PrimarySmtpAddress = user.PrimarySmtpAddress,
                DisplayName = string.IsNullOrWhiteSpace(user.DisplayName) ? user.PrimarySmtpAddress : user.DisplayName,
                Alias = user.PrimarySmtpAddress.Split('@')[0],
                RecipientTypeDetails = recipientType,
                CreatedUtc = usage.CreatedDate.HasValue
                    ? new DateTimeOffset(usage.CreatedDate.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
                    : null,
                LatestSampleUtc = sampleTimestamp,
                TotalGb = sizeGb,
                ItemCount = usage.ItemCount,
                QuotaGb = quotaGb,
                UsagePercent = usagePercent,
                LastLogonTime = null,
                LastActivityDate = sample.LastActivityDate,
                ArchiveEnabled = usage.HasArchive,
                ArchiveSizeGb = null,
                ArchiveItemCount = null,
                DataSource = "MicrosoftGraph",
                ReportRefreshDate = usage.ReportRefreshDate,
                UnavailableFieldsJson = unavailableJson,
                IsSharedMailbox = recipientType == "SharedMailbox",
                HasLicense = user.HasExchangeServicePlan,
                SkuAssigned = user.HasExchangeServicePlan,
                LicenseRequired = null, // Exchange service-plan assignment is not a license compliance determination
                IsLicenseCompliant = null,
                LicenseRequirementReason = "Graph directory licensing reflects service-plan assignment; Exchange compliance requires live EXO collection.",
                Samples = [sample]
            });
        }

        if (mailboxes.Count == 0)
            throw new InvalidOperationException("Microsoft Graph collection matched zero mapped mailboxes.");

        var authMode = string.IsNullOrWhiteSpace(cfg.CertificatePath) ? "GraphClientSecret" : "GraphCertificate";
        return new CollectionPayload(
            CollectorKind.MicrosoftGraph,
            authMode,
            IsTestData: false,
            PartialCollection: warnings.Count > 0,
            mailboxes,
            [],
            warnings);
    }

    public static IReadOnlyList<(Guid GraphUserId, Guid ExchangeGuid)> ParseMappingCsv(string csvContent)
    {
        var lines = csvContent
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.StartsWith('#'))
            .ToList();

        if (lines.Count < 2)
            throw new InvalidOperationException("Graph mailbox mapping CSV must contain a header and at least one row.");

        var headers = SplitCsvLine(lines[0]);
        var userIdx = Array.FindIndex(headers, h => h.Equals("GraphUserId", StringComparison.OrdinalIgnoreCase));
        var guidIdx = Array.FindIndex(headers, h => h.Equals("ExchangeGuid", StringComparison.OrdinalIgnoreCase));
        if (userIdx < 0 || guidIdx < 0)
            throw new InvalidOperationException("Graph mailbox mapping CSV must contain 'GraphUserId' and 'ExchangeGuid' columns.");

        var seenUsers = new HashSet<Guid>();
        var seenGuids = new HashSet<Guid>();
        var result = new List<(Guid, Guid)>();

        for (var i = 1; i < lines.Count; i++)
        {
            var cols = SplitCsvLine(lines[i]);
            if (cols.Length <= Math.Max(userIdx, guidIdx))
                throw new InvalidOperationException($"Mapping CSV line {i + 1} has missing columns.");

            if (!Guid.TryParse(cols[userIdx], out var userId) || userId == Guid.Empty)
                throw new InvalidOperationException($"Invalid GraphUserId on mapping line {i + 1}.");
            if (!Guid.TryParse(cols[guidIdx], out var exchangeGuid) || exchangeGuid == Guid.Empty)
                throw new InvalidOperationException($"Invalid ExchangeGuid on mapping line {i + 1}.");
            if (!seenUsers.Add(userId))
                throw new InvalidOperationException($"Duplicate GraphUserId in Graph mapping: {userId:D}");
            if (!seenGuids.Add(exchangeGuid))
                throw new InvalidOperationException($"Duplicate ExchangeGuid in Graph mapping: {exchangeGuid:D}");

            result.Add((userId, exchangeGuid));
        }

        return result;
    }

    public sealed record GraphUsageRow(
        string UserPrincipalName,
        DateOnly ReportRefreshDate,
        DateOnly? LastActivityDate,
        DateOnly? CreatedDate,
        long ItemCount,
        long StorageUsedBytes,
        long ProhibitSendReceiveQuotaBytes,
        bool HasArchive);

    public static Dictionary<string, GraphUsageRow> ParseUsageReportCsv(string csvContent)
    {
        var lines = csvContent
            .TrimStart('\uFEFF')
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        if (lines.Length < 2)
            throw new InvalidOperationException("Graph mailbox usage report CSV is empty.");

        var headers = SplitCsvLine(lines[0]);
        int Col(string name) => Array.FindIndex(headers, h => h.Equals(name, StringComparison.OrdinalIgnoreCase));

        var upnIdx = Col("User Principal Name");
        var refreshIdx = Col("Report Refresh Date");
        var activityIdx = Col("Last Activity Date");
        var createdIdx = Col("Created Date");
        var itemIdx = Col("Item Count");
        var storageIdx = Col("Storage Used (Byte)");
        var quotaIdx = Col("Prohibit Send/Receive Quota (Byte)");
        var archiveIdx = Col("Has Archive");

        if (upnIdx < 0 || refreshIdx < 0 || itemIdx < 0 || storageIdx < 0)
            throw new InvalidOperationException("Graph mailbox usage report is missing required columns.");

        var rows = new Dictionary<string, GraphUsageRow>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < lines.Length; i++)
        {
            var cols = SplitCsvLine(lines[i]);
            if (cols.Length <= Math.Max(upnIdx, storageIdx)) continue;

            var upn = cols[upnIdx].Trim();
            if (string.IsNullOrWhiteSpace(upn) || !upn.Contains('@'))
            {
                throw new InvalidOperationException(
                    "Graph mailbox usage report appears to have concealed user identities (missing '@' in User Principal Name). " +
                    "Refusing to guess identities; review tenant Reports privacy settings with an administrator.");
            }

            if (!DateOnly.TryParseExact(cols[refreshIdx].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var refreshDate))
                throw new InvalidOperationException($"Invalid Report Refresh Date '{cols[refreshIdx]}' in Graph usage report.");

            DateOnly? activityDate = activityIdx >= 0 && DateOnly.TryParseExact(cols[activityIdx].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ad) ? ad : null;
            DateOnly? createdDate = createdIdx >= 0 && DateOnly.TryParseExact(cols[createdIdx].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var cd) ? cd : null;

            long.TryParse(cols[itemIdx].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var items);
            long.TryParse(cols[storageIdx].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var storageBytes);
            long quotaBytes = 0;
            if (quotaIdx >= 0 && quotaIdx < cols.Length)
                long.TryParse(cols[quotaIdx].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out quotaBytes);

            var hasArchive = archiveIdx >= 0 && archiveIdx < cols.Length &&
                             bool.TryParse(cols[archiveIdx].Trim(), out var arch) && arch;

            rows[upn] = new GraphUsageRow(upn, refreshDate, activityDate, createdDate, items, storageBytes, quotaBytes, hasArchive);
        }

        return rows;
    }

    private sealed record DirectoryUser(Guid Id, string DisplayName, string UserPrincipalName, string PrimarySmtpAddress, bool HasExchangeServicePlan);

    private async Task<Dictionary<Guid, DirectoryUser>> FetchDirectoryUsersAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var uri = "https://graph.microsoft.com/v1.0/users?$select=id,displayName,userPrincipalName,mail,proxyAddresses,assignedLicenses,assignedPlans&$top=999";
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var users = new Dictionary<Guid, DirectoryUser>();

        while (!string.IsNullOrWhiteSpace(uri))
        {
            ValidateGraphUri(uri);
            if (!visited.Add(uri))
                throw new InvalidOperationException("Graph directory pagination contains a cycle.");

            var json = await GetStringWithRetryAsync(client, uri, cancellationToken);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("value", out var valueArr) || valueArr.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Graph directory response must contain a 'value' array.");

            foreach (var item in valueArr.EnumerateArray())
            {
                if (!Guid.TryParse(item.GetProperty("id").GetString(), out var id)) continue;

                var displayName = item.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "";
                var upn = item.TryGetProperty("userPrincipalName", out var u) ? u.GetString() ?? "" : "";
                var mail = item.TryGetProperty("mail", out var m) ? m.GetString() : null;

                string? primarySmtp = null;
                if (item.TryGetProperty("proxyAddresses", out var proxies) && proxies.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in proxies.EnumerateArray())
                    {
                        var val = p.GetString();
                        if (val is not null && val.StartsWith("SMTP:", StringComparison.Ordinal))
                        {
                            primarySmtp = val[5..];
                            break;
                        }
                    }
                }
                primarySmtp ??= mail ?? upn;

                var hasExchangePlan = false;
                if (item.TryGetProperty("assignedPlans", out var plans) && plans.ValueKind == JsonValueKind.Array)
                {
                    foreach (var plan in plans.EnumerateArray())
                    {
                        var service = plan.TryGetProperty("service", out var svc) ? svc.GetString() : null;
                        var status = plan.TryGetProperty("capabilityStatus", out var st) ? st.GetString() : null;
                        if (string.Equals(service, "exchange", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(status, "Enabled", StringComparison.OrdinalIgnoreCase))
                        {
                            hasExchangePlan = true;
                            break;
                        }
                    }
                }

                users[id] = new DirectoryUser(id, displayName, upn, primarySmtp, hasExchangePlan);
            }

            uri = doc.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
        }

        return users;
    }

    private async Task<string?> TryFetchUserPurposeAsync(HttpClient client, Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            var json = await GetStringWithRetryAsync(
                client,
                $"https://graph.microsoft.com/v1.0/users/{userId:D}/mailboxSettings/userPurpose",
                cancellationToken);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("value", out var v) ? v.GetString() : null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not retrieve mailboxSettings/userPurpose for Graph user {UserId}", userId);
            return null;
        }
    }

    private static string? MapUserPurposeToRecipientType(string? purpose) => purpose?.ToLowerInvariant() switch
    {
        "user" => "UserMailbox",
        "shared" => "SharedMailbox",
        "room" => "RoomMailbox",
        "equipment" => "EquipmentMailbox",
        "linked" => "LinkedMailbox",
        _ => null
    };

    private static async Task<string> AcquireAccessTokenAsync(GraphCollectorOptions cfg, CancellationToken cancellationToken)
    {
        TokenCredential credential;
        if (!string.IsNullOrWhiteSpace(cfg.CertificatePath))
        {
            var cert = X509CertificateLoader.LoadPkcs12FromFile(cfg.CertificatePath, cfg.CertificatePassword);
            credential = new ClientCertificateCredential(cfg.TenantId, cfg.ClientId, cert);
        }
        else
        {
            credential = new ClientSecretCredential(cfg.TenantId, cfg.ClientId, cfg.ClientSecret);
        }

        var token = await credential.GetTokenAsync(new TokenRequestContext(["https://graph.microsoft.com/.default"]), cancellationToken);
        return token.Token;
    }

    private static void ValidateGraphUri(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) ||
            parsed.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(parsed.Host, "graph.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
            parsed.Port != 443 ||
            !string.IsNullOrEmpty(parsed.UserInfo) ||
            !parsed.AbsolutePath.StartsWith("/v1.0/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Graph requests and pagination must use HTTPS graph.microsoft.com/v1.0.");
        }
    }

    private static async Task<string> GetStringWithRetryAsync(HttpClient client, string uri, CancellationToken cancellationToken)
    {
        ValidateGraphUri(uri);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var response = await client.GetAsync(uri, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }

            if (response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
                || attempt == 4)
            {
                response.EnsureSuccessStatusCode();
            }

            var delaySeconds = Math.Pow(2, attempt + 1);
            if (response.Headers.RetryAfter?.Delta is { } delta)
                delaySeconds = delta.TotalSeconds;
            else if (response.Headers.RetryAfter?.Date is { } date)
                delaySeconds = (date - DateTimeOffset.UtcNow).TotalSeconds;

            var clamped = TimeSpan.FromSeconds(Math.Clamp(delaySeconds, 1, 60));
            await Task.Delay(clamped, cancellationToken);
        }

        throw new InvalidOperationException("Exhausted retry attempts calling Microsoft Graph.");
    }

    private static string[] SplitCsvLine(string line)
    {
        var result = new List<string>();
        var inQuotes = false;
        var current = new System.Text.StringBuilder();

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == ',' && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        result.Add(current.ToString());
        return result.ToArray();
    }
}
