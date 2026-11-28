using System.Text.Json;
using System.Text.Json.Nodes;
using MailboxDashboard.Core.Models;

namespace MailboxDashboard.Core.Services;

/// <summary>
/// Bidirectional mapper compatible with the reference repository's Web/data.json and Web/history.json
/// payloads (dashboard.schema.json), enabling seamless migration and verified JSON backups.
/// </summary>
public static class LegacyJsonMapper
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public static (string SourceKind, List<MailboxRecord> Mailboxes, List<string> Warnings) ParseLegacyJson(string json)
    {
        var root = JsonNode.Parse(json)?.AsObject()
            ?? throw new InvalidOperationException("JSON payload must be an object.");

        var warnings = new List<string>();
        var result = new List<MailboxRecord>();

        if (root["MailboxHistory"] is JsonArray historyArray)
        {
            foreach (var node in historyArray)
            {
                if (node is not JsonObject obj) continue;
                var record = ParseMailboxNode(obj, isHistory: true, warnings);
                if (record is not null)
                    result.Add(record);
            }
            return ("history.json", result, warnings);
        }

        if (root["Mailboxes"] is JsonArray snapshotArray)
        {
            var generatedUtc = TryParseDateTime(root["GeneratedUtc"]?.GetValue<string>()) ?? DateTimeOffset.UtcNow;
            foreach (var node in snapshotArray)
            {
                if (node is not JsonObject obj) continue;
                var record = ParseMailboxNode(obj, isHistory: false, warnings, generatedUtc);
                if (record is not null)
                    result.Add(record);
            }
            return ("data.json", result, warnings);
        }

        throw new InvalidOperationException("Unsupported JSON structure: expected either 'MailboxHistory' or 'Mailboxes' array.");
    }

    public static DataExportResultDto ExportLegacyDataJson(IEnumerable<MailboxRecord> mailboxes, IEnumerable<RetentionPolicyCatalogEntry>? policies = null)
    {
        var now = DateTimeOffset.UtcNow;
        var payload = new
        {
            SchemaVersion = "2.0",
            GeneratedUtc = now.ToString("O"),
            Mailboxes = mailboxes.Select(m => new
            {
                ExchangeGuid = m.ExchangeGuid.ToString("D"),
                m.PrimarySmtpAddress,
                m.DisplayName,
                m.Alias,
                m.RecipientTypeDetails,
                CreatedUtc = m.CreatedUtc?.ToString("O"),
                WhenCreatedUtc = m.CreatedUtc?.ToString("O"),
                DataAvailability = m.DataSource == "MicrosoftGraph"
                    ? new
                    {
                        Source = "MicrosoftGraph",
                        ReportRefreshDate = (m.ReportRefreshDate ?? DateOnly.FromDateTime(now.UtcDateTime)).ToString("yyyy-MM-dd"),
                        UnavailableFields = ReportBuilder.DeserializeStringList(m.UnavailableFieldsJson)
                    }
                    : null,
                current = new
                {
                    totalGB = m.TotalGb,
                    itemCount = m.ItemCount,
                    quotaGB = m.QuotaGb,
                    usagePercent = m.UsagePercent,
                    lastLogonTime = m.LastLogonTime?.ToString("O"),
                    archiveEnabled = m.ArchiveEnabled,
                    archiveSizeGB = m.ArchiveSizeGb,
                    archiveItemCount = m.ArchiveItemCount,
                    sampleTimestamp = m.LatestSampleUtc?.ToString("O")
                },
                permissions = m.Permissions.Select(p => new
                {
                    User = p.DelegateUser,
                    PermissionType = p.PermissionKind.ToString(),
                    AccessRights = ReportBuilder.DeserializeStringList(p.AccessRightsJson),
                    p.IsInherited,
                    p.Deny
                }),
                retention = new
                {
                    m.RetentionPolicy,
                    m.RetentionHoldEnabled,
                    m.LitigationHoldEnabled,
                    m.LitigationHoldDurationDays,
                    InPlaceHolds = ReportBuilder.DeserializeStringList(m.InPlaceHoldsJson),
                    m.SingleItemRecoveryEnabled,
                    m.RetainDeletedItemsFor
                },
                licensing = new
                {
                    m.RecipientTypeDetails,
                    m.IsSharedMailbox,
                    SKUAssigned = m.SkuAssigned,
                    PersistedCapabilities = ReportBuilder.DeserializeStringList(m.PersistedCapabilitiesJson),
                    m.ArchiveStatus,
                    m.IsInactiveMailbox,
                    m.LicenseRequired,
                    m.HasLicense,
                    LicenseTypes = ReportBuilder.DeserializeStringList(m.LicenseTypesJson),
                    m.LicenseType,
                    m.IsLicenseCompliant,
                    m.LicenseRequirementReason
                }
            }),
            RetentionPolicies = (policies ?? []).Select(p => new
            {
                p.Name,
                p.IsKnownPolicy,
                p.MailboxCount,
                p.IsDefaultPolicy,
                p.RetentionId,
                p.TagCount,
                p.Comment
            })
        };

        var json = JsonSerializer.Serialize(payload, WriteOptions);
        return ReportBuilder.WrapResult("data.json", "application/json; charset=utf-8", json);
    }

    public static DataExportResultDto ExportLegacyHistoryJson(IEnumerable<MailboxRecord> mailboxes)
    {
        var now = DateTimeOffset.UtcNow;
        var payload = new
        {
            SchemaVersion = "2.0",
            GeneratedUtc = now.ToString("O"),
            MailboxHistory = mailboxes.Select(m => new
            {
                ExchangeGuid = m.ExchangeGuid.ToString("D"),
                m.PrimarySmtpAddress,
                m.DisplayName,
                m.Alias,
                m.RecipientTypeDetails,
                CreatedUtc = m.CreatedUtc?.ToString("O"),
                WhenCreatedUtc = m.CreatedUtc?.ToString("O"),
                Permissions = m.Permissions.Select(p => new
                {
                    User = p.DelegateUser,
                    PermissionType = p.PermissionKind.ToString(),
                    AccessRights = ReportBuilder.DeserializeStringList(p.AccessRightsJson),
                    p.IsInherited,
                    p.Deny
                }),
                Samples = m.Samples.OrderBy(s => s.TimestampUtc).Select(s => new
                {
                    TimestampUtc = s.TimestampUtc.ToString("O"),
                    SizeGB = s.SizeGb,
                    s.ItemCount,
                    s.PermissionCount,
                    QuotaGB = s.QuotaGb,
                    s.UsagePercent,
                    LastLogonTime = s.LastLogonTime?.ToString("O"),
                    LastActivityDate = s.LastActivityDate?.ToString("O"),
                    s.ArchiveEnabled,
                    ArchiveSizeGB = s.ArchiveSizeGb,
                    s.ArchiveItemCount
                })
            })
        };

        var json = JsonSerializer.Serialize(payload, WriteOptions);
        return ReportBuilder.WrapResult("history.json", "application/json; charset=utf-8", json);
    }

    private static MailboxRecord? ParseMailboxNode(JsonObject obj, bool isHistory, List<string> warnings, DateTimeOffset? fallbackTimestamp = null)
    {
        var guidText = GetString(obj, "ExchangeGuid");
        if (!Guid.TryParse(guidText, out var guid) || guid == Guid.Empty)
        {
            warnings.Add($"Skipped mailbox with invalid or missing ExchangeGuid: '{guidText ?? "<null>"}'.");
            return null;
        }

        var smtp = GetString(obj, "PrimarySmtpAddress") ?? string.Empty;
        var displayName = GetString(obj, "DisplayName");
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = smtp.Contains('@') ? smtp.Split('@')[0] : guid.ToString("D");

        var record = new MailboxRecord
        {
            ExchangeGuid = guid,
            PrimarySmtpAddress = smtp,
            DisplayName = displayName,
            Alias = GetString(obj, "Alias"),
            RecipientTypeDetails = GetString(obj, "RecipientTypeDetails"),
            CreatedUtc = TryParseDateTime(GetString(obj, "CreatedUtc")) ?? TryParseDateTime(GetString(obj, "WhenCreatedUtc")),
            DataSource = "ExchangeOnline"
        };

        if (GetObject(obj, "DataAvailability") is JsonObject avail)
        {
            record.DataSource = GetString(avail, "Source") ?? "MicrosoftGraph";
            if (DateOnly.TryParse(GetString(avail, "ReportRefreshDate"), out var refreshDate))
                record.ReportRefreshDate = refreshDate;
            if (avail["UnavailableFields"] is JsonArray uf)
                record.UnavailableFieldsJson = uf.ToJsonString();
        }

        if (GetObject(obj, "Licensing") is JsonObject lic)
        {
            record.RecipientTypeDetails ??= GetString(lic, "RecipientTypeDetails");
            record.IsSharedMailbox = GetBool(lic, "IsSharedMailbox");
            record.SkuAssigned = GetBool(lic, "SKUAssigned");
            record.ArchiveStatus = GetString(lic, "ArchiveStatus");
            record.IsInactiveMailbox = GetBool(lic, "IsInactiveMailbox");
            record.LicenseRequired = GetBool(lic, "LicenseRequired");
            record.HasLicense = GetBool(lic, "HasLicense");
            record.LicenseType = GetString(lic, "LicenseType");
            record.IsLicenseCompliant = GetBool(lic, "IsLicenseCompliant");
            record.LicenseRequirementReason = GetString(lic, "LicenseRequirementReason");
            if (lic["PersistedCapabilities"] is JsonArray caps) record.PersistedCapabilitiesJson = caps.ToJsonString();
            if (lic["LicenseTypes"] is JsonArray lts) record.LicenseTypesJson = lts.ToJsonString();
        }

        if (GetObject(obj, "Retention") is JsonObject ret)
        {
            record.RetentionPolicy = GetString(ret, "RetentionPolicy");
            record.RetentionHoldEnabled = GetBool(ret, "RetentionHoldEnabled");
            record.LitigationHoldEnabled = GetBool(ret, "LitigationHoldEnabled");
            record.LitigationHoldDurationDays = (int?)GetDouble(ret, "LitigationHoldDurationDays");
            record.SingleItemRecoveryEnabled = GetBool(ret, "SingleItemRecoveryEnabled");
            record.RetainDeletedItemsFor = GetString(ret, "RetainDeletedItemsFor");
            if (ret["InPlaceHolds"] is JsonArray holds) record.InPlaceHoldsJson = holds.ToJsonString();
        }

        var permsArray = (obj["Permissions"] ?? obj["permissions"]) as JsonArray;
        if (permsArray is not null)
        {
            foreach (var pNode in permsArray)
            {
                if (pNode is not JsonObject pObj) continue;
                var rights = new List<string>();
                if ((pObj["AccessRights"] ?? pObj["accessRights"]) is JsonArray rArr)
                {
                    foreach (var r in rArr)
                    {
                        var val = r?.GetValue<string>();
                        if (!string.IsNullOrWhiteSpace(val)) rights.Add(val);
                    }
                }
                var delegateUser = GetString(pObj, "User") ?? GetString(pObj, "user");
                if (string.IsNullOrWhiteSpace(delegateUser)) continue;

                record.Permissions.Add(new MailboxPermission
                {
                    ExchangeGuid = guid,
                    DelegateUser = delegateUser,
                    PermissionKind = MailboxStatusCalculator.ClassifyPermission(rights),
                    AccessRightsJson = JsonSerializer.Serialize(rights),
                    IsInherited = GetBool(pObj, "IsInherited") ?? false,
                    Deny = GetBool(pObj, "Deny") ?? false
                });
            }
        }

        if (isHistory && obj["Samples"] is JsonArray samplesArray)
        {
            foreach (var sNode in samplesArray)
            {
                if (sNode is not JsonObject sObj) continue;
                var ts = TryParseDateTime(GetString(sObj, "TimestampUtc"));
                if (ts is null) continue;

                var sizeGb = GetDouble(sObj, "SizeGB") ?? 0;
                var quotaGb = GetDouble(sObj, "QuotaGB");
                var usage = GetDouble(sObj, "UsagePercent") ?? MailboxStatusCalculator.CalculateUsagePercent(sizeGb, quotaGb);

                record.Samples.Add(new MailboxSample
                {
                    ExchangeGuid = guid,
                    TimestampUtc = ts.Value,
                    SizeGb = sizeGb,
                    ItemCount = (long)(GetDouble(sObj, "ItemCount") ?? 0),
                    QuotaGb = quotaGb,
                    UsagePercent = usage,
                    LastLogonTime = TryParseDateTime(GetString(sObj, "LastLogonTime")),
                    LastActivityDate = TryParseDateTime(GetString(sObj, "LastActivityDate")),
                    ArchiveEnabled = GetBool(sObj, "ArchiveEnabled"),
                    ArchiveSizeGb = GetDouble(sObj, "ArchiveSizeGB"),
                    ArchiveItemCount = (long?)GetDouble(sObj, "ArchiveItemCount"),
                    PermissionCount = (int?)GetDouble(sObj, "PermissionCount") ?? record.Permissions.Count,
                    DataSource = record.DataSource
                });
            }

            var latest = record.Samples.OrderBy(s => s.TimestampUtc).LastOrDefault();
            if (latest is not null)
            {
                ApplySampleToRecord(record, latest);
            }
        }
        else if (GetObject(obj, "current") is JsonObject cur)
        {
            var ts = TryParseDateTime(GetString(cur, "sampleTimestamp")) ?? fallbackTimestamp ?? DateTimeOffset.UtcNow;
            var sizeGb = GetDouble(cur, "totalGB") ?? 0;
            var quotaGb = GetDouble(cur, "quotaGB");
            var usage = GetDouble(cur, "usagePercent") ?? MailboxStatusCalculator.CalculateUsagePercent(sizeGb, quotaGb);

            var sample = new MailboxSample
            {
                ExchangeGuid = guid,
                TimestampUtc = ts,
                SizeGb = sizeGb,
                ItemCount = (long)(GetDouble(cur, "itemCount") ?? 0),
                QuotaGb = quotaGb,
                UsagePercent = usage,
                LastLogonTime = TryParseDateTime(GetString(cur, "lastLogonTime")),
                ArchiveEnabled = GetBool(cur, "archiveEnabled"),
                ArchiveSizeGb = GetDouble(cur, "archiveSizeGB"),
                ArchiveItemCount = (long?)GetDouble(cur, "archiveItemCount"),
                PermissionCount = record.Permissions.Count,
                DataSource = record.DataSource
            };

            record.Samples.Add(sample);
            ApplySampleToRecord(record, sample);
        }

        return record;
    }

    private static void ApplySampleToRecord(MailboxRecord record, MailboxSample sample)
    {
        record.LatestSampleUtc = sample.TimestampUtc;
        record.TotalGb = sample.SizeGb;
        record.ItemCount = sample.ItemCount;
        record.QuotaGb = sample.QuotaGb;
        record.UsagePercent = sample.UsagePercent;
        record.LastLogonTime = sample.LastLogonTime;
        record.LastActivityDate = sample.LastActivityDate;
        record.ArchiveEnabled = sample.ArchiveEnabled;
        record.ArchiveSizeGb = sample.ArchiveSizeGb;
        record.ArchiveItemCount = sample.ArchiveItemCount;
    }

    private static JsonObject? GetObject(JsonObject parent, string name)
    {
        foreach (var kv in parent)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) && kv.Value is JsonObject o)
                return o;
        }
        return null;
    }

    private static string? GetString(JsonObject parent, string name)
    {
        foreach (var kv in parent)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) && kv.Value is JsonValue v)
                return v.ToString();
        }
        return null;
    }

    private static double? GetDouble(JsonObject parent, string name)
    {
        foreach (var kv in parent)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) && kv.Value is JsonValue v)
            {
                if (v.TryGetValue<double>(out var d)) return d;
                if (double.TryParse(v.ToString(), out var parsed)) return parsed;
            }
        }
        return null;
    }

    private static bool? GetBool(JsonObject parent, string name)
    {
        foreach (var kv in parent)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) && kv.Value is JsonValue v)
            {
                if (v.TryGetValue<bool>(out var b)) return b;
                if (bool.TryParse(v.ToString(), out var parsed)) return parsed;
            }
        }
        return null;
    }

    private static DateTimeOffset? TryParseDateTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTimeOffset.TryParse(value, out var dto) ? dto.ToUniversalTime() : null;
    }
}
