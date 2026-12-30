param(
    [string]$Version = "",
    [string]$OutExe = ""
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
chcp 65001 | Out-Null

$RepoRoot = $PSScriptRoot
if (-not $RepoRoot) { $RepoRoot = (Get-Location).Path }
$SrcCsDir = Join-Path $RepoRoot "src-cs"
$BuildDir = Join-Path $RepoRoot "build"
if (-not (Test-Path $BuildDir)) { New-Item -ItemType Directory -Force -Path $BuildDir | Out-Null }

if (-not $OutExe) {
    $OutExe = Join-Path $BuildDir "dekisugiwin.exe"
}
$outDir = Split-Path -Parent $OutExe
if ($outDir -and -not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
}

# Resolve application version from UpdateService.cs if omitted
$updateSvcPath = Join-Path $SrcCsDir "Core\UpdateService.cs"
$sourceVersion = "v1.0.0"
if (Test-Path $updateSvcPath) {
    $uText = [System.IO.File]::ReadAllText($updateSvcPath, [System.Text.Encoding]::UTF8)
    if ($uText -match 'public\s+const\s+string\s+CurrentVersion\s*=\s*"([^"]+)"') {
        $sourceVersion = $matches[1]
    }
}
if (-not $Version) {
    $Version = $sourceVersion
} elseif ($Version -ne $sourceVersion) {
    Write-Warning "Passed -Version '$Version' differs from UpdateService.CurrentVersion '$sourceVersion'."
}
$normVersion = if ($Version -match '^[vV]') { $Version } else { "v$Version" }
$asmVersion = "1.0.0.0"
if ($normVersion -match 'v?(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?') {
    $rev = if ($matches[4]) { $matches[4] } else { "0" }
    $asmVersion = "$($matches[1]).$($matches[2]).$($matches[3]).$rev"
}

$compiler = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
if (-not (Test-Path $compiler)) {
    throw "csc.exe not found at $compiler"
}

$refList = @(
    "System.dll",
    "System.Core.dll",
    "$fxDir\System.IO.Compression.dll",
    "System.IO.Compression.FileSystem.dll",
    "$fxDir\System.Windows.Forms.dll",
    "$fxDir\System.Drawing.dll",
    "$fxDir\System.Xml.dll",
    "$fxDir\System.Web.Extensions.dll",
    "$fxDir\System.Xaml.dll",
    "$fxDir\WPF\PresentationCore.dll",
    "$fxDir\WPF\PresentationFramework.dll",
    "$fxDir\WPF\WindowsBase.dll"
)

$sourceFiles = @(
    (Join-Path $SrcCsDir "Common\Theme.cs"),
    (Join-Path $SrcCsDir "Common\Win32Native.cs"),
    (Join-Path $SrcCsDir "Core\ConfigManager.cs"),
    (Join-Path $SrcCsDir "Core\CoreApiHelper.cs"),
    (Join-Path $SrcCsDir "Core\CoreLifecycleEngine.cs"),
    (Join-Path $SrcCsDir "Core\CoreLifecycleEngine.Process.cs"),
    (Join-Path $SrcCsDir "Core\CoreLifecycleEngine.Overrides.cs"),
    (Join-Path $SrcCsDir "Core\CoreLifecycleEngine.Network.cs"),
    (Join-Path $SrcCsDir "Core\CoreLifecycleEngine.SystemServices.cs"),
    (Join-Path $SrcCsDir "Core\CustomNodeParser.cs"),
    (Join-Path $SrcCsDir "Core\ProxyHelpers.cs"),
    (Join-Path $SrcCsDir "Core\UpdateService.cs"),
    (Join-Path $SrcCsDir "Core\YamlMergeEngine.cs"),
    (Join-Path $SrcCsDir "UI\Controls\GdiControls.cs"),
    (Join-Path $SrcCsDir "UI\Controls\GdiContainersAndMenus.cs"),
    (Join-Path $SrcCsDir "UI\Controls\GdiRenderHelpers.cs"),
    (Join-Path $SrcCsDir "UI\Controls\ProxyCards.cs"),
    (Join-Path $SrcCsDir "UI\Dialogs\CenterMsgBox.cs"),
    (Join-Path $SrcCsDir "UI\Dialogs\CustomNodesDialog.cs"),
    (Join-Path $SrcCsDir "UI\Dialogs\ExitConfirmDialog.cs"),
    (Join-Path $SrcCsDir "UI\Dialogs\YamlEditorDialog.cs"),
    (Join-Path $SrcCsDir "UI\Views\DashboardView.cs"),
    (Join-Path $SrcCsDir "UI\Views\DashboardView.ConfigAndService.cs"),
    (Join-Path $SrcCsDir "UI\Views\NodesView.cs"),
    (Join-Path $SrcCsDir "UI\Views\NodesView.Providers.cs"),
    (Join-Path $SrcCsDir "UI\Views\AdvancedView.cs"),
    (Join-Path $SrcCsDir "UI\TrayManager.cs"),
    (Join-Path $SrcCsDir "UI\FormMain.cs"),
    (Join-Path $SrcCsDir "Program.cs")
)

# Verify source list stays in sync with disk (prevents accidental omissions without blind globbing)
$listedSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
$missingOnDisk = New-Object System.Collections.Generic.List[string]
foreach ($sf in $sourceFiles) {
    $full = [System.IO.Path]::GetFullPath($sf)
    [void]$listedSet.Add($full)
    if (-not (Test-Path -LiteralPath $full)) {
        $missingOnDisk.Add($full)
    }
}
$unlistedOnDisk = New-Object System.Collections.Generic.List[string]
$diskFiles = Get-ChildItem -Path $SrcCsDir -Recurse -Filter "*.cs" -File
foreach ($df in $diskFiles) {
    $rel = $df.FullName.Substring($SrcCsDir.Length).TrimStart('\', '/')
    $segments = $rel -split '[\\/]'
    $isHidden = $false
    foreach ($seg in $segments) {
        if ($seg.StartsWith(".")) { $isHidden = $true; break }
    }
    if ($isHidden) { continue }
    $full = [System.IO.Path]::GetFullPath($df.FullName)
    if (-not $listedSet.Contains($full)) {
        $unlistedOnDisk.Add($full)
    }
}
if ($missingOnDisk.Count -gt 0 -or $unlistedOnDisk.Count -gt 0) {
    $msgLines = New-Object System.Collections.Generic.List[string]
    $msgLines.Add("build_pure_cs.ps1 sourceFiles list is out of sync with src-cs:")
    foreach ($m in $missingOnDisk) { $msgLines.Add("  [Missing on disk] $m") }
    foreach ($u in $unlistedOnDisk) { $msgLines.Add("  [Unlisted in script] $u") }
    throw ($msgLines -join "`r`n")
}

$icoPath = Join-Path $RepoRoot "app_icon.ico"
$manifestPath = Join-Path $RepoRoot "app.manifest"
$stageDir = Join-Path $BuildDir (".purecs_stage_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

try {
    $asmInfoPath = Join-Path $stageDir "AssemblyInfo.cs"
    $asmInfoContent = @"
using System.Reflection;

[assembly: AssemblyTitle("dekisugiwin")]
[assembly: AssemblyProduct("dekisugiwin")]
[assembly: AssemblyDescription("Pure Native Windows Mihomo / Clash Control Panel")]
[assembly: AssemblyCompany("dekisugiwin")]
[assembly: AssemblyCopyright("Copyright (c) 2026 dekisugiwin")]
[assembly: AssemblyVersion("$asmVersion")]
[assembly: AssemblyFileVersion("$asmVersion")]
[assembly: AssemblyInformationalVersion("$normVersion")]
"@
    [System.IO.File]::WriteAllText($asmInfoPath, $asmInfoContent, (New-Object System.Text.UTF8Encoding($true)))

    Write-Host "Compiling 100% Pure C# dekisugiwin ($normVersion, asm $asmVersion)..." -ForegroundColor Cyan

    $cmdArgs = New-Object System.Collections.Generic.List[string]
    $cmdArgs.Add("/target:winexe")
    $cmdArgs.Add("/platform:anycpu")
    $cmdArgs.Add("/optimize+")
    $cmdArgs.Add("/debug-")
    $cmdArgs.Add("/warn:4")
    $cmdArgs.Add("/codepage:65001")
    $cmdArgs.Add("/nologo")
    $cmdArgs.Add("/out:`"$OutExe`"")
    foreach ($r in $refList) {
        $cmdArgs.Add("/reference:`"$r`"")
    }
    if (-not (Test-Path $manifestPath)) {
        throw "Required app.manifest not found at $manifestPath"
    }
    if (Test-Path $icoPath) { $cmdArgs.Add("/win32icon:`"$icoPath`"") }
    $cmdArgs.Add("/win32manifest:`"$manifestPath`"")
    foreach ($src in $sourceFiles) {
        $cmdArgs.Add("`"$src`"")
    }
    $cmdArgs.Add("`"$asmInfoPath`"")

    $proc = Start-Process -FilePath $compiler -ArgumentList $cmdArgs -NoNewWindow -Wait -PassThru
    if ($proc.ExitCode -ne 0 -or -not (Test-Path $OutExe)) {
        throw "C# compilation failed with exit code $($proc.ExitCode)"
    }

    $hash = (Get-FileHash $OutExe -Algorithm SHA256).Hash
    $size = (Get-Item $OutExe).Length
    Write-Host "Pure C# Build Successful!" -ForegroundColor Green
    Write-Host "  Output: $OutExe"
    Write-Host "  Size  : $([Math]::Round($size / 1KB, 1)) KB"
    Write-Host "  SHA256: $hash"
} finally {
    if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue }
}
