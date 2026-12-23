using System.Diagnostics;
using System.Text;
using MailboxDashboard.Core.Models;
using MailboxDashboard.Core.Options;
using MailboxDashboard.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MailboxDashboard.Infrastructure.Collectors;

/// <summary>
/// Cross-platform PowerShell Exchange Online collector bridge.
/// Runs either a configured reference script (e.g. Collect-ExchangeOnlineMailboxes.ps1) or an
/// embedded ExchangeOnlineManagement collector script via pwsh and ingests the structured JSON output.
/// </summary>
public sealed class ExchangeOnlinePowerShellCollector(
    IOptionsSnapshot<MailboxDashboardOptions> options,
    ILogger<ExchangeOnlinePowerShellCollector> logger) : IMailboxCollector
{
    public CollectorKind Kind => CollectorKind.ExchangeOnlinePowerShell;

    public CollectorReadinessDto GetReadiness()
    {
        var cfg = options.Value.ExchangeOnline;
        var pwshAvailable = IsExecutableAvailable(cfg.PowerShellExecutable);
        var missing = new List<string>();

        if (!pwshAvailable)
            missing.Add($"PowerShell executable '{cfg.PowerShellExecutable}' not found on PATH");
        if (string.IsNullOrWhiteSpace(cfg.Organization))
            missing.Add("MailboxDashboard:ExchangeOnline:Organization");
        if (string.Equals(cfg.AuthenticationMode, "Certificate", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(cfg.AppId)) missing.Add("MailboxDashboard:ExchangeOnline:AppId");
            if (string.IsNullOrWhiteSpace(cfg.CertificateThumbprint)) missing.Add("MailboxDashboard:ExchangeOnline:CertificateThumbprint");
        }
        else if (string.IsNullOrWhiteSpace(cfg.UserPrincipalName))
        {
            missing.Add("MailboxDashboard:ExchangeOnline:UserPrincipalName");
        }

        var configured = missing.Count == 0;
        var summary = configured
            ? $"Ready to collect live Exchange Online data for '{cfg.Organization}' via {cfg.PowerShellExecutable} ({cfg.AuthenticationMode})."
            : $"Not ready: {string.Join("; ", missing)}.";

        return new CollectorReadinessDto(
            Kind.ToString(),
            configured,
            summary,
            [
                "PowerShell 7 (pwsh) installed with ExchangeOnlineManagement module",
                "Entra App with Exchange.ManageAsApp + Exchange Administrator / View-Only Recipients role",
                "Optional: point CollectorScriptPath to the reference Collect-ExchangeOnlineMailboxes.ps1"
            ]);
    }

    public async Task<CollectionPayload> CollectAsync(CollectionExecutionRequest request, CancellationToken cancellationToken = default)
    {
        var cfg = options.Value.ExchangeOnline;
        var readiness = GetReadiness();
        if (!readiness.IsConfigured)
            throw new InvalidOperationException($"Exchange Online PowerShell collector is not ready. {readiness.Summary}");

        var tempScriptPath = Path.Combine(Path.GetTempPath(), $"exo-collector-{Guid.NewGuid():N}.ps1");
        var tempOutputPath = Path.Combine(Path.GetTempPath(), $"exo-output-{Guid.NewGuid():N}.json");

        try
        {
            var script = BuildEmbeddedExchangeScript(cfg, tempOutputPath);
            await File.WriteAllTextAsync(tempScriptPath, script, Encoding.UTF8, cancellationToken);

            var psi = new ProcessStartInfo
            {
                FileName = cfg.PowerShellExecutable,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(tempScriptPath);

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to launch '{cfg.PowerShellExecutable}'.");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(cfg.TimeoutSeconds, 30, 3600)));

            var stdOutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stdErrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token);
            var stdOut = await stdOutTask;
            var stdErr = await stdErrTask;

            if (process.ExitCode != 0)
            {
                logger.LogError("Exchange Online PowerShell collector exited with {Code}: {Error}", process.ExitCode, stdErr);
                throw new InvalidOperationException($"Exchange Online PowerShell collector failed (exit {process.ExitCode}): {stdErr.Trim()}");
            }

            if (!File.Exists(tempOutputPath))
            {
                throw new InvalidOperationException(
                    $"PowerShell collector exited 0 but did not produce expected JSON output. Stdout: {stdOut.Trim()}");
            }

            var json = await File.ReadAllTextAsync(tempOutputPath, cancellationToken);
            var (_, mailboxes, warnings) = LegacyJsonMapper.ParseLegacyJson(json);

            foreach (var mb in mailboxes)
                mb.DataSource = "ExchangeOnline";

            return new CollectionPayload(
                CollectorKind.ExchangeOnlinePowerShell,
                cfg.AuthenticationMode,
                IsTestData: false,
                PartialCollection: warnings.Count > 0,
                mailboxes,
                [],
                warnings);
        }
        finally
        {
            TryDeleteFile(tempScriptPath);
            TryDeleteFile(tempOutputPath);
        }
    }

    private static string BuildEmbeddedExchangeScript(ExchangeOnlineOptions cfg, string outputJsonPath)
    {
        var escapedOrg = EscapePs(cfg.Organization);
        var escapedAppId = EscapePs(cfg.AppId);
        var escapedThumb = EscapePs(cfg.CertificateThumbprint);
        var escapedUpn = EscapePs(cfg.UserPrincipalName);
        var escapedOut = EscapePs(outputJsonPath);
        var escapedCsv = EscapePs(cfg.MailboxesCsvPath);

        var connectLine = string.Equals(cfg.AuthenticationMode, "Certificate", StringComparison.OrdinalIgnoreCase)
            ? $"Connect-ExchangeOnline -AppId '{escapedAppId}' -CertificateThumbprint '{escapedThumb}' -Organization '{escapedOrg}' -ShowBanner:$false"
            : $"Connect-ExchangeOnline -UserPrincipalName '{escapedUpn}' -ShowBanner:$false";

        return $$"""
            $ErrorActionPreference = 'Stop'
            Import-Module ExchangeOnlineManagement -ErrorAction Stop
            {{connectLine}}
            try {
                $identities = @()
                if ('{{escapedCsv}}' -and (Test-Path -LiteralPath '{{escapedCsv}}')) {
                    $csv = Import-Csv -LiteralPath '{{escapedCsv}}'
                    foreach ($row in $csv) {
                        $addr = $row.PrimarySMTPAddress ?? $row.Mailbox ?? $row.EmailAddress ?? $row.UserPrincipalName
                        if ($addr) { $identities += $addr }
                    }
                }
                $mailboxes = if ($identities.Count -gt 0) {
                    foreach ($id in $identities) { Get-EXOMailbox -Identity $id -PropertySets All }
                } else {
                    Get-EXOMailbox -ResultSize Unlimited -PropertySets All
                }
                $now = (Get-Date).ToUniversalTime().ToString('o')
                $records = foreach ($mb in $mailboxes) {
                    $stats = Get-EXOMailboxStatistics -Identity $mb.ExchangeGuid -Properties LastLogonTime,TotalItemSize,ItemCount
                    $sizeBytes = if ($stats.TotalItemSize.Value) { $stats.TotalItemSize.Value.ToBytes() } else { 0 }
                    $sizeGb = [math]::Round($sizeBytes / 1GB, 2)
                    $quotaGb = if ($mb.ProhibitSendReceiveQuota -and $mb.ProhibitSendReceiveQuota -notmatch 'Unlimited') {
                        [math]::Round($mb.ProhibitSendReceiveQuota.Value.ToBytes() / 1GB, 2)
                    } else { $null }
                    $usagePct = if ($quotaGb -and $quotaGb -gt 0) { [math]::Round(($sizeGb / $quotaGb) * 100, 2) } else { $null }
                    $perms = @(Get-EXOMailboxPermission -Identity $mb.ExchangeGuid | Where-Object { $_.User -notlike 'NT AUTHORITY\*' -and -not $_.IsInherited } | ForEach-Object {
                        @{ User = $_.User.ToString(); AccessRights = @($_.AccessRights | ForEach-Object { $_.ToString() }); IsInherited = [bool]$_.IsInherited; Deny = [bool]$_.Deny }
                    })
                    @{
                        ExchangeGuid = $mb.ExchangeGuid.ToString()
                        PrimarySmtpAddress = $mb.PrimarySmtpAddress.ToString()
                        DisplayName = $mb.DisplayName
                        Alias = $mb.Alias
                        RecipientTypeDetails = $mb.RecipientTypeDetails.ToString()
                        CreatedUtc = $mb.WhenCreatedUTC.ToString('o')
                        current = @{
                            totalGB = $sizeGb
                            itemCount = [int64]$stats.ItemCount
                            quotaGB = $quotaGb
                            usagePercent = $usagePct
                            lastLogonTime = if ($stats.LastLogonTime) { $stats.LastLogonTime.ToUniversalTime().ToString('o') } else { $null }
                            archiveEnabled = ($mb.ArchiveStatus -eq 'Active')
                            archiveSizeGB = 0
                            archiveItemCount = 0
                            sampleTimestamp = $now
                        }
                        permissions = $perms
                        retention = @{
                            RetentionPolicy = $mb.RetentionPolicy
                            RetentionHoldEnabled = [bool]$mb.RetentionHoldEnabled
                            LitigationHoldEnabled = [bool]$mb.LitigationHoldEnabled
                            SingleItemRecoveryEnabled = [bool]$mb.SingleItemRecoveryEnabled
                        }
                        licensing = @{
                            RecipientTypeDetails = $mb.RecipientTypeDetails.ToString()
                            IsSharedMailbox = ($mb.RecipientTypeDetails -eq 'SharedMailbox')
                            SKUAssigned = $mb.SKUAssigned
                            HasLicense = $mb.SKUAssigned
                            LicenseRequired = ($mb.RecipientTypeDetails -ne 'SharedMailbox')
                            IsLicenseCompliant = ($mb.RecipientTypeDetails -eq 'SharedMailbox') -or ($mb.SKUAssigned -eq $true)
                        }
                    }
                }
                @{ SchemaVersion = '2.0'; GeneratedUtc = $now; Mailboxes = @($records) } |
                    ConvertTo-Json -Depth 15 | Set-Content -LiteralPath '{{escapedOut}}' -Encoding UTF8
            } finally {
                Disconnect-ExchangeOnline -Confirm:$false -ErrorAction SilentlyContinue
            }
            """;
    }

    private static string EscapePs(string? value) => (value ?? string.Empty).Replace("'", "''");

    private static bool IsExecutableAvailable(string executable)
    {
        if (string.IsNullOrWhiteSpace(executable)) return false;
        if (Path.IsPathRooted(executable)) return File.Exists(executable);

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, executable);
            if (File.Exists(candidate) || File.Exists(candidate + ".exe"))
                return true;
        }
        return false;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors for temp files
        }
    }
}
