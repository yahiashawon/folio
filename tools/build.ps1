<#
.SYNOPSIS
    Builds, tests, publishes and packages Folio.

.DESCRIPTION
    1. Runs the core test suite (xUnit).
    2. Publishes a self-contained, single-file x64 build of the WPF app (Folio.exe) to artifacts\publish.
    3. Compiles installer\Folio.iss with Inno Setup into dist\Folio-Setup-<version>.exe.

.PARAMETER Configuration
    Build configuration for publish (default: Release).

.PARAMETER SkipTests
    Skip the test suite.

.PARAMETER SkipInstaller
    Only publish the app payload; do not compile the installer.

.PARAMETER IsccPath
    Explicit path to ISCC.exe (Inno Setup compiler). Auto-detected when omitted.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\build.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$SkipTests,
    [switch]$SkipInstaller,
    [string]$IsccPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root       = Split-Path -Parent $PSScriptRoot
$appProj    = Join-Path $root 'src\PdfReader.App\PdfReader.App.csproj'
$testProj   = Join-Path $root 'tests\PdfReader.Tests\PdfReader.Tests.csproj'
$issFile    = Join-Path $root 'installer\Folio.iss'
$artifacts  = Join-Path $root 'artifacts'
$publishDir = Join-Path $artifacts 'publish'
$distDir    = Join-Path $root 'dist'

function Write-Step([string]$Message) {
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Invoke-Checked {
    param([string]$Exe, [string[]]$Arguments)
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "'$Exe $($Arguments -join ' ')' failed with exit code $LASTEXITCODE."
    }
}

# --- .NET SDK ------------------------------------------------------------------
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    $candidate = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path $candidate) {
        $env:Path = (Split-Path -Parent $candidate) + ';' + $env:Path
        $dotnet = Get-Command dotnet
    } else {
        throw 'The .NET SDK was not found. Install the .NET 10 SDK and try again (https://dot.net).'
    }
}
Write-Host ("Using {0} ({1})" -f $dotnet.Source, (& $dotnet.Source --version))

# --- Version --------------------------------------------------------------------
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props') -Encoding UTF8
$version = [string]$props.Project.PropertyGroup.Version
if (-not $version) { throw 'Could not read <Version> from Directory.Build.props.' }
Write-Host "Folio version $version ($Configuration / $Runtime)"

# --- Tests ----------------------------------------------------------------------
if (-not $SkipTests) {
    Write-Step 'Running tests'
    Invoke-Checked $dotnet.Source @('test', $testProj, '-c', $Configuration, '--nologo', '-v', 'q')
}

# --- Publish --------------------------------------------------------------------
Write-Step 'Publishing self-contained application'
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null

Invoke-Checked $dotnet.Source @(
    'publish', $appProj,
    '-c', $Configuration,
    '-r', $Runtime,
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=none',
    '-p:DebugSymbols=false',
    '-o', $publishDir,
    '--nologo'
)

if (-not (Test-Path (Join-Path $publishDir 'Folio.exe'))) {
    throw "Publish output is missing Folio.exe ($publishDir)."
}
$extra = @(Get-ChildItem $publishDir -File | Where-Object { $_.Name -ne 'Folio.exe' })
if ($extra.Count -gt 0) {
    throw "Single-file publish left unexpected loose files in $publishDir`: $($extra.Name -join ', ')"
}
$payloadBytes = (Get-Item (Join-Path $publishDir 'Folio.exe')).Length
Write-Host ("Published {0:N1} MB single-file Folio.exe to {1}" -f ($payloadBytes / 1MB), $publishDir)

# --- Installer ------------------------------------------------------------------
if ($SkipInstaller) {
    Write-Host 'Skipping installer (-SkipInstaller).'
    exit 0
}

Write-Step 'Compiling installer (Inno Setup)'
if (-not $IsccPath) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    )
    $found = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $found) {
        $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        if ($cmd) { $found = $cmd.Source }
    }
    if (-not $found) {
        throw 'ISCC.exe (Inno Setup) was not found. Install Inno Setup 6/7 or pass -IsccPath.'
    }
    $IsccPath = $found
}
Write-Host "Using $IsccPath"

if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

Invoke-Checked $IsccPath @("/DMyAppVersion=$version", $issFile)

$setup = Join-Path $distDir "Folio-Setup-$version.exe"
if (-not (Test-Path $setup)) { throw "Installer was not produced: $setup" }
$setupBytes = (Get-Item $setup).Length
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash

Write-Host ''
Write-Host 'Build complete:' -ForegroundColor Green
Write-Host ("  Installer : {0} ({1:N1} MB)" -f $setup, ($setupBytes / 1MB))
Write-Host ("  SHA-256   : {0}" -f $hash)
Write-Host ("  Payload   : {0}" -f $publishDir)
