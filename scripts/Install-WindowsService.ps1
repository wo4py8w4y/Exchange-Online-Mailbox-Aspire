<#
.SYNOPSIS
    Installs, updates, or removes MailboxDashboard.exe as a Windows Service.
.EXAMPLE
    .\Install-WindowsService.ps1 -Install -Port 5080
.EXAMPLE
    .\Install-WindowsService.ps1 -Uninstall
#>
[CmdletBinding(DefaultParameterSetName = 'Install')]
param(
    [Parameter(ParameterSetName = 'Install')]
    [switch]$Install,

    [Parameter(ParameterSetName = 'Uninstall')]
    [switch]$Uninstall,

    [Parameter(ParameterSetName = 'Install')]
    [string]$ServiceName = 'MailboxDashboard',

    [Parameter(ParameterSetName = 'Install')]
    [int]$Port = 5080,

    [Parameter(ParameterSetName = 'Install')]
    [string]$BindHost = '0.0.0.0'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$exePath = Join-Path -Path $PSScriptRoot -ChildPath 'MailboxDashboard.exe'

if ($Uninstall) {
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
        sc.exe delete $ServiceName | Out-Null
        Write-Host "Removed Windows Service '$ServiceName'." -ForegroundColor Green
    } else {
        Write-Host "Service '$ServiceName' is not installed." -ForegroundColor Yellow
    }
    return
}

if (-not (Test-Path -LiteralPath $exePath)) {
    throw "MailboxDashboard.exe not found in '$PSScriptRoot'."
}

$binPath = "`"$exePath`" --urls `"http://${BindHost}:${Port}`""

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Write-Host "Updating existing service '$ServiceName'..."
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe config $ServiceName binPath= $binPath start= auto | Out-Null
} else {
    Write-Host "Creating Windows Service '$ServiceName'..."
    sc.exe create $ServiceName binPath= $binPath start= auto DisplayName= "Exchange Online Mailbox Status Dashboard" | Out-Null
    sc.exe description $ServiceName "Exchange Online Mailbox Status Dashboard (Blazor Control Center, REST API, and Scheduled Collector)." | Out-Null
}

Start-Service -Name $ServiceName
Write-Host "Service '$ServiceName' is running on http://${BindHost}:${Port}" -ForegroundColor Green
