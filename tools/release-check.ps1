param(
    [switch]$SkipUiPreview,
    [switch]$SkipServerE2E,
    [switch]$SkipHarmonyAudit
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$baroRoot = Split-Path -Parent (Split-Path -Parent $repoRoot)

# Prefer a writable temp directory on D: when C: is low on free space
if ((Test-Path "D:\Project\.tmp") -and ($env:TEMP -like "C:*")) {
    $fallbackTmp = "D:\Project\.tmp\t"
    New-Item -ItemType Directory -Force -Path $fallbackTmp | Out-Null
    $env:TEMP = $fallbackTmp
    $env:TMP = $fallbackTmp
}

if (Get-Process Barotrauma -ErrorAction SilentlyContinue) {
    Write-Error "Barotrauma.exe is currently running and may lock bin/Client DLLs. Close the game before running release-check.ps1."
    exit 1
}

$results = New-Object System.Collections.Generic.List[object]

function Run-Stage {
    param(
        [string]$Name,
        [scriptblock]$Action
    )
    Write-Host "`n==================== $Name ====================" -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & $Action
    $sw.Stop()
    if ($LASTEXITCODE -ne 0) {
        throw "$Name failed with exit code $LASTEXITCODE"
    }
    $results.Add([PSCustomObject]@{
        Stage = $Name
        Status = "PASS"
        Seconds = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
    })
}

Run-Stage "Stage 0: Build (Client+Server) + xUnit Tests" {
    Push-Location $repoRoot
    try {
        & (Join-Path $repoRoot "build.ps1") -SkipAudit
    }
    finally {
        Pop-Location
    }
}

Run-Stage "Stage 1: In-Repo Static, 13-Lang Placeholder, Version & Server IL Gate" {
    & python (Join-Path $repoRoot "tools\audit-static.py")
}

$previewScript = Join-Path $baroRoot "ModTools\XeUiPreview\preview-xe.ps1"
if (-not $SkipUiPreview -and (Test-Path $previewScript)) {
    Run-Stage "Stage 2: Offline UI Previews (EN+ZH 1080p + ZH 720p)" {
        & $previewScript -Lang all
        if ($LASTEXITCODE -ne 0) { return }
        & $previewScript -Lang zh -Width 1280 -Height 720 -OutDir (Join-Path $baroRoot "ModTools\XeUiPreview\out_720p")
    }
}

$e2eScript = Join-Path $baroRoot "ModTools\XeQaSuite\run-server-e2e.ps1"
if (-not $SkipServerE2E -and (Test-Path $e2eScript)) {
    Run-Stage "Stage 3: Headless DedicatedServer E2E" {
        & $e2eScript
    }
}

$harmonyAuditProj = Join-Path $baroRoot "ModTools\XeQaSuite\HarmonyOverlapAudit\HarmonyOverlapAudit.csproj"
if (-not $SkipHarmonyAudit -and (Test-Path $harmonyAuditProj)) {
    Run-Stage "Stage 4: Multi-Mod HarmonyX Overlap Audit" {
        & dotnet run --project $harmonyAuditProj -c Release -- --fail-on-critical
    }
}

Write-Host "`n==================== RELEASE CHECK SUMMARY ====================" -ForegroundColor Green
$results | Format-Table -AutoSize
