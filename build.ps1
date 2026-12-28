param(
    [string]$Configuration = "Release",
    [string]$BarotraumaDir = "",
    [switch]$SkipTests,
    [switch]$SkipAudit
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$msbuildArgs = @("-c", $Configuration)
if (-not [string]::IsNullOrWhiteSpace($BarotraumaDir)) {
    $msbuildArgs += "-p:BarotraumaDir=$BarotraumaDir"
}

Write-Host "=== Building XenoEnergistics.Client ($Configuration) ===" -ForegroundColor Cyan
dotnet build (Join-Path $root "ClientSource\XenoEnergistics.Client.csproj") @msbuildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "=== Building XenoEnergistics.Server ($Configuration) ===" -ForegroundColor Cyan
dotnet build (Join-Path $root "ServerSource\XenoEnergistics.Server.csproj") @msbuildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $SkipTests) {
    Write-Host "=== Running XenoEnergistics.Tests ($Configuration) ===" -ForegroundColor Cyan
    dotnet test (Join-Path $root "Tests\XenoEnergistics.Tests.csproj") @msbuildArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "=== Running XenoEnergistics.ClientTests ($Configuration) ===" -ForegroundColor Cyan
    dotnet test (Join-Path $root "Tests.Client\XenoEnergistics.ClientTests.csproj") @msbuildArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if (-not $SkipAudit -and (Get-Command python -ErrorAction SilentlyContinue)) {
    Write-Host "=== Running tools/audit-static.py ===" -ForegroundColor Cyan
    & python (Join-Path $root "tools\audit-static.py")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$clientDll = Join-Path $root "bin\Client\XenoEnergistics.Client.dll"
$serverDll = Join-Path $root "bin\Server\XenoEnergistics.Server.dll"

if (-not (Test-Path $clientDll)) { throw "Missing output: $clientDll" }
if (-not (Test-Path $serverDll)) { throw "Missing output: $serverDll" }

Write-Host "=== Build Succeeded ===" -ForegroundColor Green
Get-Item $clientDll, $serverDll | Select-Object FullName, Length, LastWriteTime
