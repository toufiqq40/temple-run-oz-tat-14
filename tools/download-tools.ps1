<#
.SYNOPSIS
    Downloads the two external tools the build needs into .\tools\.
.DESCRIPTION
    apktool          - decodes/rebuilds the APK resources and smali
    uber-apk-signer  - zipaligns and signs with v1+v2+v3
    Both are third-party open-source projects with their own licences; this script
    only fetches them from their official GitHub release pages.
#>
[CmdletBinding()]
param(
    [string]$ApktoolVersion = "2.9.3",
    [string]$SignerVersion  = "1.3.0"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$tools = $PSScriptRoot
New-Item -ItemType Directory -Force -Path $tools | Out-Null

$targets = @(
    [pscustomobject]@{
        Name = "apktool.jar"
        Url  = "https://github.com/iBotPeaches/Apktool/releases/download/v$ApktoolVersion/apktool_$ApktoolVersion.jar"
    },
    [pscustomobject]@{
        Name = "uber-apk-signer.jar"
        Url  = "https://github.com/patrickfav/uber-apk-signer/releases/download/v$SignerVersion/uber-apk-signer-$SignerVersion.jar"
    }
)

foreach ($t in $targets) {
    $dest = Join-Path $tools $t.Name
    if (Test-Path $dest) { Write-Host "already present: $($t.Name)"; continue }
    Write-Host "downloading $($t.Name) ..."
    try {
        Invoke-WebRequest -Uri $t.Url -OutFile $dest -UseBasicParsing
        Write-Host ("  ok  {0}  ({1:N0} bytes)" -f $dest, (Get-Item $dest).Length)
    } catch {
        Write-Host "FAILED: $($t.Url)" -ForegroundColor Red
        Write-Host "Download it from the project's Releases page and save it to $dest" -ForegroundColor Yellow
    }
}

Write-Host ""
Write-Host "Next:  pwsh ./apply-patches.ps1 -OriginalApk <path to Temple-Run-v1-7-0.apk>"
