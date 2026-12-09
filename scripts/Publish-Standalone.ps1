<#
.SYNOPSIS
    Builds a self-contained single-file MailboxDashboard executable and distributable ZIP.
.EXAMPLE
    .\scripts\Publish-Standalone.ps1 -Runtime win-x64
#>
param(
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'osx-arm64')]
    [string]$Runtime = 'win-x64'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Path $PSScriptRoot -Parent
$outDir = Join-Path $repoRoot "dist\$Runtime"
$zipPath = Join-Path $repoRoot "dist\MailboxDashboard-$Runtime.zip"

if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }

dotnet publish (Join-Path $repoRoot 'src\MailboxDashboard.Standalone\MailboxDashboard.Standalone.csproj') `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $outDir

Copy-Item (Join-Path $PSScriptRoot 'HOSTING.md') (Join-Path $outDir 'HOSTING.md')
if ($Runtime.StartsWith('win-')) {
    Copy-Item (Join-Path $PSScriptRoot 'Install-WindowsService.ps1') (Join-Path $outDir 'Install-WindowsService.ps1')
}

Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -Force
$hash = (Get-FileHash -Algorithm SHA256 -Path $zipPath).Hash.ToLowerInvariant()
"$hash  $(Split-Path $zipPath -Leaf)" | Set-Content -Path "$zipPath.sha256" -Encoding ASCII

Write-Host "Built: $outDir" -ForegroundColor Green
Write-Host "Zip  : $zipPath" -ForegroundColor Green
Write-Host "SHA256: $hash" -ForegroundColor Cyan
