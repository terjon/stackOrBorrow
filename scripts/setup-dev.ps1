<#
 * File: setup-dev.ps1
 * Purpose: Validates and installs development prerequisites for Stack Or Borrow (Stellar Mantis: Cosmic Edition)
 *          on Windows, then restores both .NET 10 solutions.
 * Structure:
 *   - Parameter definitions (-CheckOnly, -SkipRestore)
 *   - Prerequisite checks & idempotent installers (.NET 10 SDK, Node.js 22+, ElectronNET.CLI) via winget / dotnet-install.ps1
 *   - Solution NuGet restore verification (server & client solutions)
 #>

[CmdletBinding()]
param(
    [switch]$CheckOnly,
    [switch]$SkipRestore
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$Missing = 0

function Write-Info([string]$Message) { Write-Host "[INFO]  $Message" -ForegroundColor Cyan }
function Write-Ok([string]$Message)   { Write-Host "[OK]    $Message" -ForegroundColor Green }
function Write-Warn([string]$Message) { Write-Host "[WARN]  $Message" -ForegroundColor Yellow }
function Write-Err([string]$Message)  { Write-Host "[ERROR] $Message" -ForegroundColor Red }

function Refresh-SessionPath {
    $machinePath = [Environment]::GetEnvironmentVariable("Path", "Machine")
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    $dotnetLocal = Join-Path $env:USERPROFILE ".dotnet"
    $dotnetTools = Join-Path $dotnetLocal "tools"
    $env:Path = "$dotnetLocal;$dotnetTools;$userPath;$machinePath"
}

function Test-Dotnet10 {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) { return $false }
    $sdks = & dotnet --list-sdks 2>$null
    return ($sdks | Where-Object { $_ -match '^10\.' }).Count -gt 0
}

function Install-Dotnet10 {
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        Write-Info "Installing .NET 10 SDK via winget..."
        winget install --id Microsoft.DotNet.SDK.10 --exact --accept-package-agreements --accept-source-agreements
        Refresh-SessionPath
        if (Test-Dotnet10) { return }
    }

    Write-Info "Installing .NET 10 SDK via official dotnet-install.ps1..."
    $installer = Join-Path $env:TEMP "dotnet-install.ps1"
    Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $installer
    $installDir = Join-Path $env:USERPROFILE ".dotnet"
    & $installer -Channel 10.0 -InstallDir $installDir
    Remove-Item $installer -Force -ErrorAction SilentlyContinue
    Refresh-SessionPath
}

function Test-Node22 {
    $node = Get-Command node -ErrorAction SilentlyContinue
    if (-not $node) { return $false }
    $ver = (& node -v 2>$null).Trim()
    if ($ver -match '^v(\d+)\.') {
        return ([int]$Matches[1]) -ge 22
    }
    return $false
}

function Install-Node22 {
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        Write-Info "Installing Node.js 22 LTS via winget..."
        winget install --id OpenJS.NodeJS.LTS --exact --accept-package-agreements --accept-source-agreements
        Refresh-SessionPath
        return
    }

    throw "winget was not found. Please install Node.js 22+ manually from https://nodejs.org/"
}

function Test-ElectronCli {
    if (Get-Command electronize -ErrorAction SilentlyContinue) { return $true }
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return $false }
    $tools = & dotnet tool list -g 2>$null
    return ($tools | Where-Object { $_ -match 'electronnet\.cli' }).Count -gt 0
}

function Install-ElectronCli {
    Write-Info "Installing ElectronNET.CLI global dotnet tool..."
    & dotnet tool install --global ElectronNET.CLI
    if ($LASTEXITCODE -ne 0) {
        & dotnet tool update --global ElectronNET.CLI
    }
    Refresh-SessionPath
}

Refresh-SessionPath
Write-Info "Stack Or Borrow — Dev Environment Setup (Windows)"

# 1. Git
if (Get-Command git -ErrorAction SilentlyContinue) {
    Write-Ok "Git ($(& git --version))"
} else {
    Write-Warn "Git is not installed. Install with: winget install Git.Git"
    $Missing++
}

# 2. .NET 10 SDK
if (Test-Dotnet10) {
    $sdkVer = (& dotnet --list-sdks | Where-Object { $_ -match '^10\.' } | Select-Object -Last 1).Split(' ')[0]
    Write-Ok ".NET 10 SDK ($sdkVer)"
} elseif ($CheckOnly) {
    Write-Err ".NET 10 SDK is missing."
    $Missing++
} else {
    Install-Dotnet10
    Write-Ok ".NET 10 SDK installed ($(& dotnet --version))"
}

# 3. Node.js 22+
if (Test-Node22) {
    Write-Ok "Node.js $(& node -v) (npm $(& npm -v))"
} elseif ($CheckOnly) {
    Write-Err "Node.js 22+ is missing."
    $Missing++
} else {
    Install-Node22
    Write-Ok "Node.js $(& node -v) installed"
}

# 4. ElectronNET.CLI
if (Test-ElectronCli) {
    Write-Ok "ElectronNET.CLI global tool"
} elseif ($CheckOnly) {
    Write-Warn "ElectronNET.CLI global tool is not installed (needed for Electron desktop builds)."
    $Missing++
} else {
    Install-ElectronCli
    Write-Ok "ElectronNET.CLI installed"
}

if ($CheckOnly) {
    if ($Missing -gt 0) {
        Write-Err "Prerequisite check found $Missing missing item(s). Run '.\scripts\setup-dev.ps1' to install."
        exit 1
    }
    Write-Ok "All prerequisites are installed!"
    exit 0
}

# 5. Restore solutions
if (-not $SkipRestore) {
    Write-Info "Restoring Server and Client solutions..."
    & dotnet restore (Join-Path $RepoRoot "server\StackOrBorrow.Server.sln")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & dotnet restore (Join-Path $RepoRoot "client\StackOrBorrow.Client.sln")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Ok "Both solutions restored successfully!"
}

Write-Ok "Dev environment is ready! Run 'dotnet test server\StackOrBorrow.Server.sln' and 'dotnet test client\StackOrBorrow.Client.sln' to verify."
