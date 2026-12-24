param(
    [string]$ExePath = "",
    [string]$ClashPath = "",
    [string]$GeoDir = "",
    [switch]$BuildIfMissing,
    [switch]$RequireClash
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
chcp 65001 | Out-Null

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ExePath) { $ExePath = Join-Path $repoRoot "build\dekisugiwin.exe" }

if (-not (Test-Path -LiteralPath $ExePath)) {
    if ($BuildIfMissing) {
        Write-Host "==> Building dekisugiwin.exe before running tests..." -ForegroundColor Cyan
        & (Join-Path $repoRoot "build_pure_cs.ps1") -OutExe $ExePath
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } else {
        throw "Built exe not found: $ExePath (pass -BuildIfMissing to compile automatically)"
    }
}

$psExe = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::System)) "WindowsPowerShell\v1.0\powershell.exe"
$suites = @(
    @{
        Name = "Overrides & Nodes Regression Suite"
        Path = (Join-Path $PSScriptRoot "Test-OverridesAndNodes.ps1")
        PassGeo = $true
    },
    @{
        Name = "Security & Stability Hardening Suite"
        Path = (Join-Path $PSScriptRoot "Test-SecurityHardening.ps1")
        PassGeo = $false
    }
)

$anyFailed = $false
foreach ($s in $suites) {
    Write-Host ""
    Write-Host "========================================" -ForegroundColor Cyan
    Write-Host "  $($s.Name)" -ForegroundColor Cyan
    Write-Host "========================================" -ForegroundColor Cyan

    $cmdArgs = New-Object System.Collections.Generic.List[string]
    $cmdArgs.Add("-NoProfile")
    $cmdArgs.Add("-ExecutionPolicy")
    $cmdArgs.Add("Bypass")
    $cmdArgs.Add("-File")
    $cmdArgs.Add($s.Path)
    $cmdArgs.Add("-RepoRoot")
    $cmdArgs.Add($repoRoot)
    $cmdArgs.Add("-ExePath")
    $cmdArgs.Add($ExePath)
    if (-not [string]::IsNullOrWhiteSpace($ClashPath)) {
        $cmdArgs.Add("-ClashPath")
        $cmdArgs.Add($ClashPath)
    }
    if ($s.PassGeo -and -not [string]::IsNullOrWhiteSpace($GeoDir)) {
        $cmdArgs.Add("-GeoDir")
        $cmdArgs.Add($GeoDir)
    }
    if ($RequireClash) {
        $cmdArgs.Add("-RequireClash")
    }

    & $psExe @cmdArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Host "[SUITE FAILED] $($s.Name) (exit=$LASTEXITCODE)" -ForegroundColor Red
        $anyFailed = $true
    }
}

Write-Host ""
if ($anyFailed) {
    Write-Host "All Tests Result: FAILED" -ForegroundColor Red
    exit 1
}
Write-Host "All Tests Result: PASSED" -ForegroundColor Green
exit 0
