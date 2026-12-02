<#
.SYNOPSIS
    Build and publish VPS Monitor Pro (.NET 8 WPF, zero NuGet dependencies).
.DESCRIPTION
    Discovers a valid .NET 8+ SDK from -DotnetExe, $env:DOTNET_ROOT, PATH, or standard install locations,
    then publishes framework-dependent (publish\) and/or self-contained single-file (release-dist\standalone\)
    Windows x64 builds.
.EXAMPLE
    .\Build-Release.ps1
    Publishes both framework-dependent (publish\) and standalone single-file (release-dist\standalone\).
.EXAMPLE
    .\Build-Release.ps1 -SelfContained -PackageZip
    Publishes only the standalone single-file build and packages it as a ZIP archive.
#>
[CmdletBinding()]
param(
    [switch]$SelfContained,
    [switch]$LiteOnly,
    [string]$DotnetExe = "",
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [switch]$PackageZip
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

function Test-DotnetSdkCandidate {
    param([string]$CandidatePath)

    if ([string]::IsNullOrWhiteSpace($CandidatePath) -or -not (Test-Path -LiteralPath $CandidatePath -PathType Leaf)) {
        return $false
    }

    try {
        $sdks = & $CandidatePath --list-sdks 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $sdks) {
            return $false
        }

        foreach ($line in $sdks) {
            if ($line -match '^(\d+)\.') {
                $major = [int]$Matches[1]
                if ($major -ge 8) {
                    return $true
                }
            }
        }
    }
    catch {
        return $false
    }

    return $false
}

function Resolve-DotnetSdkExe {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        $resolved = (Resolve-Path -LiteralPath $ExplicitPath -ErrorAction Stop).Path
        if (-not (Test-DotnetSdkCandidate -CandidatePath $resolved)) {
            throw "Specified -DotnetExe does not provide a .NET 8+ SDK: $resolved"
        }
        return $resolved
    }

    $candidates = New-Object System.Collections.Generic.List[string]

    if (-not [string]::IsNullOrWhiteSpace($env:DOTNET_ROOT)) {
        $candidates.Add((Join-Path $env:DOTNET_ROOT "dotnet.exe"))
    }

    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd -and $cmd.Source) {
        $candidates.Add($cmd.Source)
    }

    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $candidates.Add((Join-Path $env:ProgramFiles "dotnet\dotnet.exe"))
    }

    if (-not [string]::IsNullOrWhiteSpace($env:LocalAppData)) {
        $candidates.Add((Join-Path $env:LocalAppData "Microsoft\dotnet\dotnet.exe"))
    }

    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (Test-DotnetSdkCandidate -CandidatePath $candidate) {
            return $candidate
        }
    }

    throw "No .NET 8+ SDK was found. Install .NET 8.0 SDK (https://dotnet.microsoft.com/download/dotnet/8.0), set DOTNET_ROOT, or pass -DotnetExe."
}

$root = $PSScriptRoot
$projectFile = Join-Path $root "VpsMonitorPro.csproj"
if (-not (Test-Path -LiteralPath $projectFile)) {
    throw "Project file not found: $projectFile"
}

if ($SelfContained -and $LiteOnly) {
    throw "Cannot combine -SelfContained and -LiteOnly."
}

$dotnet = Resolve-DotnetSdkExe -ExplicitPath $DotnetExe
$dotnetRoot = Split-Path -Path $dotnet -Parent
$env:DOTNET_ROOT = $dotnetRoot

Write-Host "==================================================" -ForegroundColor Cyan
Write-Host "VPS Monitor Pro Release Build (.NET 8 WPF)" -ForegroundColor Cyan
Write-Host "SDK Host : $dotnet" -ForegroundColor DarkCyan
Write-Host "==================================================" -ForegroundColor Cyan

# Stop running instances so output executables are not locked
$running = Get-Process -Name "VpsMonitorPro" -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "[Prep] Stopping running VpsMonitorPro instance(s)..." -ForegroundColor Yellow
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}

$publishLite = -not $SelfContained
$publishStandalone = -not $LiteOnly

$liteDir = Join-Path $root "publish"
$releaseDistDir = Join-Path $root "release-dist"
$standaloneDir = Join-Path $releaseDistDir "standalone"

if ($publishLite) {
    Write-Host "[1/2] Publishing framework-dependent build -> $liteDir" -ForegroundColor Cyan
    if (Test-Path -LiteralPath $liteDir) {
        Remove-Item -LiteralPath $liteDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $liteDir -Force | Out-Null

    & $dotnet publish $projectFile `
        -c $Configuration `
        -r $Runtime `
        --self-contained false `
        -p:UseAppHost=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $liteDir

    if ($LASTEXITCODE -ne 0) {
        throw "Framework-dependent publish failed (exit code $LASTEXITCODE)."
    }

    $liteExe = Join-Path $liteDir "VpsMonitorPro.exe"
    if (-not (Test-Path -LiteralPath $liteExe)) {
        throw "Missing expected output: $liteExe"
    }
    Write-Host "  [OK] $liteExe ($((Get-Item $liteExe).Length) bytes)" -ForegroundColor Green

    if ($PackageZip) {
        New-Item -ItemType Directory -Path $releaseDistDir -Force | Out-Null
        $liteZip = Join-Path $releaseDistDir "VpsMonitorPro-$Runtime-lite.zip"
        if (Test-Path -LiteralPath $liteZip) { Remove-Item -LiteralPath $liteZip -Force }
        Compress-Archive -Path (Join-Path $liteDir "*") -DestinationPath $liteZip -CompressionLevel Optimal
        Write-Host "  [ZIP] $liteZip" -ForegroundColor Green
    }
}

if ($publishStandalone) {
    Write-Host "[2/2] Publishing standalone single-file build -> $standaloneDir" -ForegroundColor Cyan
    if (Test-Path -LiteralPath $standaloneDir) {
        Remove-Item -LiteralPath $standaloneDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $standaloneDir -Force | Out-Null

    & $dotnet publish $projectFile `
        -c $Configuration `
        -r $Runtime `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $standaloneDir

    if ($LASTEXITCODE -ne 0) {
        throw "Standalone publish failed (exit code $LASTEXITCODE)."
    }

    $standaloneExe = Join-Path $standaloneDir "VpsMonitorPro.exe"
    if (-not (Test-Path -LiteralPath $standaloneExe)) {
        throw "Missing expected output: $standaloneExe"
    }
    Write-Host "  [OK] $standaloneExe ($((Get-Item $standaloneExe).Length) bytes)" -ForegroundColor Green

    if ($PackageZip) {
        $standaloneZip = Join-Path $releaseDistDir "VpsMonitorPro-$Runtime-standalone.zip"
        if (Test-Path -LiteralPath $standaloneZip) { Remove-Item -LiteralPath $standaloneZip -Force }
        Compress-Archive -Path (Join-Path $standaloneDir "*") -DestinationPath $standaloneZip -CompressionLevel Optimal
        Write-Host "  [ZIP] $standaloneZip" -ForegroundColor Green
    }
}

Write-Host "==================================================" -ForegroundColor Green
Write-Host "Build completed successfully." -ForegroundColor Green
Write-Host "==================================================" -ForegroundColor Green
exit 0
