param(
    [string]$Configuration = "Release",
    [string]$BarotraumaDir = "",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$msbuildArgs = @("-c", $Configuration)
if (-not [string]::IsNullOrWhiteSpace($BarotraumaDir)) {
    $msbuildArgs += "-p:BarotraumaDir=$BarotraumaDir"
}

Write-Host "=== Building ELN.Client ($Configuration) ===" -ForegroundColor Cyan
dotnet build (Join-Path $root "ClientSource\ELN.Client.csproj") @msbuildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "=== Building ELN.Server ($Configuration) ===" -ForegroundColor Cyan
dotnet build (Join-Path $root "ServerSource\ELN.Server.csproj") @msbuildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $SkipTests) {
    Write-Host "=== Running ELN.Tests ($Configuration) ===" -ForegroundColor Cyan
    dotnet test (Join-Path $root "Tests\ELN.Tests.csproj") @msbuildArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$clientDll = Join-Path $root "bin\Client\ELN.Client.dll"
$serverDll = Join-Path $root "bin\Server\ELN.Server.dll"

if (-not (Test-Path $clientDll)) { throw "Missing output: $clientDll" }
if (-not (Test-Path $serverDll)) { throw "Missing output: $serverDll" }

Write-Host "=== Build Succeeded ===" -ForegroundColor Green
Get-Item $clientDll, $serverDll | Select-Object FullName, Length, LastWriteTime
