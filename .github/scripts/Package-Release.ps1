<#
.SYNOPSIS
    Assembles dual-variant dekisugiwin release packages from a prebuilt dekisugiwin.exe,
    automatically fetching and verifying official upstream stable Mihomo cores (v3 & compatible v1),
    Zashboard WebUI, and MetaCubeX geoip.metadb/GeoSite.dat, validating with `clash -t`,
    running secret leak scans, and generating SHA-256 sums.
#>
param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$MihomoTag = "v1.19.34",
    [string]$ZashboardTag = "",
    [string]$GeoTag = "latest",
    [string]$OutDir = "",
    [string]$CacheRoot = "",
    [switch]$SyncLocalRuntime,
    [switch]$EmitMirrorFolders,
    [string]$PrivateDenyListPath = "",
    [string]$ManifestOutPath = ""
)

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
chcp 65001 | Out-Null
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ($Version -notmatch '^[vV]') { $Version = "v$Version" }
if (-not $OutDir) { $OutDir = Join-Path $Root "dist" }
if (-not $CacheRoot) { $CacheRoot = Join-Path $Root ".tools\upstream_cache" }

$null = New-Item -ItemType Directory -Force -Path $OutDir
$null = New-Item -ItemType Directory -Force -Path $CacheRoot
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor 3072
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Assert-ValidPeExe {
    param([string]$Path)
    if (-not (Test-Path $Path)) { throw "Executable not found: $Path" }
    $len = (Get-Item $Path).Length
    if ($len -lt 102400) { throw "Executable suspiciously small ($len bytes): $Path" }
    $hdr = New-Object byte[] 2
    $fs = [System.IO.File]::OpenRead($Path)
    try { $null = $fs.Read($hdr, 0, 2) } finally { $fs.Dispose() }
    if ($hdr[0] -ne 0x4D -or $hdr[1] -ne 0x5A) {
        throw "File is not a valid PE executable (missing MZ header): $Path"
    }
}

function Resolve-LatestReleaseTag {
    param(
        [string]$Repo,
        [string]$RequiredPattern = '^v\d+\.\d+\.\d+$'
    )
    $req = [System.Net.HttpWebRequest]::Create("https://github.com/$Repo/releases/latest")
    $req.AllowAutoRedirect = $false
    $req.Timeout = 20000
    $req.UserAgent = "dekisugiwin-packager"
    $loc = ""
    try {
        $resp = $req.GetResponse()
        $loc = $resp.Headers["Location"]
        if (-not $loc -and $resp.ResponseUri) { $loc = $resp.ResponseUri.AbsoluteUri }
        $resp.Close()
    } catch [System.Net.WebException] {
        $r2 = $_.Exception.Response
        if ($r2) { $loc = $r2.Headers["Location"]; $r2.Close() }
        if (-not $loc) { throw }
    }
    if ($loc -match '/releases/tag/([^/?#]+)$') {
        $tag = $matches[1].Trim()
        if ($RequiredPattern -and ($tag -notmatch $RequiredPattern)) {
            throw "Latest tag '$tag' for $Repo did not match required pattern '$RequiredPattern'"
        }
        return $tag
    }
    throw "Unable to resolve latest release tag for $Repo from '$loc'"
}

function Get-ExpandedAssetsHtml {
    param([string]$Repo, [string]$Tag)
    $wc = New-Object System.Net.WebClient
    $wc.Encoding = [System.Text.Encoding]::UTF8
    $wc.Headers.Add("User-Agent", "dekisugiwin-packager")
    return $wc.DownloadString("https://github.com/$Repo/releases/expanded_assets/$Tag")
}

function Download-VerifiedAssetZip {
    param(
        [string]$Repo,
        [string]$Tag,
        [string]$AssetName,
        [string]$AssetsHtml,
        [string]$DestZipPath
    )
    $rxHref = [regex]::Escape("/$Repo/releases/download/$Tag/$AssetName")
    if ($AssetsHtml -notmatch $rxHref) {
        throw "Asset '$AssetName' not found in $Repo release $Tag"
    }
    $rxSha = 'sha256:([0-9a-f]{64})"\s+aria-label="Copy to clipboard digest for ' + [regex]::Escape($AssetName)
    if ($AssetsHtml -notmatch $rxSha) {
        throw "Official SHA-256 digest not found for '$AssetName' in $Repo release $Tag"
    }
    $expectedSha = $matches[1].ToLower()
    $url = "https://github.com/$Repo/releases/download/$Tag/$AssetName"
    $wc = New-Object System.Net.WebClient
    $wc.Headers.Add("User-Agent", "dekisugiwin-packager")
    Write-Host "    Downloading $Repo ($Tag): $AssetName..." -ForegroundColor Cyan
    $wc.DownloadFile($url, $DestZipPath)
    $actualSha = (Get-FileHash $DestZipPath -Algorithm SHA256).Hash.ToLower()
    if ($actualSha -ne $expectedSha) {
        throw "SHA-256 verification failed for ${AssetName}! Expected=$expectedSha Actual=$actualSha"
    }
    Write-Host "    SHA-256 verified: $actualSha" -ForegroundColor Green
    return $expectedSha
}

function Get-BinaryGoAmd64Tag {
    param([string]$Path)
    if (-not $Path -or -not (Test-Path $Path)) { return "" }
    $needleGoAmd64 = [System.Text.Encoding]::ASCII.GetBytes("GOAMD64=")
    $needleGoArch = [System.Text.Encoding]::ASCII.GetBytes("GOARCH=amd64")
    $bufSize = 1048576
    $overlap = 48
    $buf = New-Object byte[] ($bufSize + $overlap)
    $carry = 0
    $sawAmd64 = $false
    $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    try {
        while ($true) {
            $read = 0
            while ($read -lt $bufSize) {
                $r = $fs.Read($buf, $carry + $read, $bufSize - $read)
                if ($r -le 0) { break }
                $read += $r
            }
            if ($read -le 0 -and $carry -eq 0) { break }
            $total = $carry + $read
            $isEof = ($read -lt $bufSize)
            $scanLimit = if ($isEof) { $total - 8 } else { $total - $overlap }
            for ($i = 0; $i -le $scanLimit; $i++) {
                if ($buf[$i] -ne 0x47) { continue }
                if (($i + $needleGoAmd64.Length) -le $total) {
                    $m = $true
                    for ($j = 1; $j -lt $needleGoAmd64.Length; $j++) {
                        if ($buf[$i + $j] -ne $needleGoAmd64[$j]) { $m = $false; break }
                    }
                    if ($m) {
                        $k = $i + $needleGoAmd64.Length
                        $sb = New-Object System.Text.StringBuilder
                        while ($k -lt $total -and $sb.Length -lt 16) {
                            $c = $buf[$k++]
                            if ($c -ge 0x21 -and $c -le 0x7E) { [void]$sb.Append([char]$c) }
                            else { break }
                        }
                        if ($sb.Length -gt 0) { return $sb.ToString() }
                    }
                }
                if (-not $sawAmd64 -and (($i + $needleGoArch.Length) -le $total)) {
                    $m2 = $true
                    for ($j = 1; $j -lt $needleGoArch.Length; $j++) {
                        if ($buf[$i + $j] -ne $needleGoArch[$j]) { $m2 = $false; break }
                    }
                    if ($m2) { $sawAmd64 = $true }
                }
            }
            if ($isEof) { break }
            [Array]::Copy($buf, $total - $overlap, $buf, 0, $overlap)
            $carry = $overlap
        }
    } finally {
        $fs.Dispose()
    }
    if ($sawAmd64) { return "v1" }
    return ""
}

function Test-KernelDefaultYaml {
    param([string]$KernelExe, [string]$ConfigDir)
    $defYaml = Join-Path $ConfigDir "default.yaml"
    if (-not (Test-Path $defYaml)) { throw "Missing $defYaml" }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $KernelExe
    $psi.Arguments = "-d `"$ConfigDir`" -f `"$defYaml`" -t"
    $psi.WorkingDirectory = $ConfigDir
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    $outT = $p.StandardOutput.ReadToEndAsync()
    $errT = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit(25000)) {
        try { $p.Kill() } catch {}
        throw "Kernel config preflight timed out: $KernelExe"
    }
    $combined = ($outT.Result + "`n" + $errT.Result).Trim()
    if ($p.ExitCode -ne 0) {
        throw "Kernel '$KernelExe' failed '-t default.yaml' (exit=$($p.ExitCode)):`n$combined"
    }
}

function Sync-MihomoPair {
    param([string]$Tag)
    if (-not $Tag -or $Tag -eq "latest") {
        $Tag = Resolve-LatestReleaseTag -Repo "MetaCubeX/mihomo" -RequiredPattern '^v\d+\.\d+\.\d+$'
    } elseif ($Tag -notmatch '^v\d+\.\d+\.\d+$') {
        throw "Only stable Mihomo tags (vX.Y.Z) are permitted; got '$Tag'"
    }
    Write-Host "==> Syncing stable MetaCubeX/mihomo ($Tag)" -ForegroundColor Cyan
    $dir = Join-Path $CacheRoot ("mihomo\" + $Tag)
    $mfPath = Join-Path $dir "manifest.json"
    $stdExe = Join-Path $dir "mihomo-windows-amd64.exe"
    $cmpExe = Join-Path $dir "mihomo-windows-amd64-compatible.exe"

    if ((Test-Path $mfPath) -and (Test-Path $stdExe) -and (Test-Path $cmpExe)) {
        try {
            $mf = (Get-Content $mfPath -Raw -Encoding UTF8) | ConvertFrom-Json
            $h1 = (Get-FileHash $stdExe -Algorithm SHA256).Hash.ToLower()
            $h2 = (Get-FileHash $cmpExe -Algorithm SHA256).Hash.ToLower()
            if ($mf.Tag -eq $Tag -and $mf.StandardExeSha256 -eq $h1 -and $mf.CompatExeSha256 -eq $h2) {
                Write-Host "    Using cached Mihomo $Tag ($($mf.StandardGoAmd64) & $($mf.CompatGoAmd64))" -ForegroundColor DarkGray
                return $mf
            }
        } catch {}
    }

    $null = New-Item -ItemType Directory -Force -Path $dir
    $html = Get-ExpandedAssetsHtml -Repo "MetaCubeX/mihomo" -Tag $Tag
    $stdZipName = "mihomo-windows-amd64-$Tag.zip"
    $cmpZipName = "mihomo-windows-amd64-compatible-$Tag.zip"
    $tmp = Join-Path $dir (".tmp_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
    $null = New-Item -ItemType Directory -Force -Path $tmp
    try {
        $z1 = Join-Path $tmp $stdZipName
        $z2 = Join-Path $tmp $cmpZipName
        $z1Sha = Download-VerifiedAssetZip -Repo "MetaCubeX/mihomo" -Tag $Tag -AssetName $stdZipName -AssetsHtml $html -DestZipPath $z1
        $z2Sha = Download-VerifiedAssetZip -Repo "MetaCubeX/mihomo" -Tag $Tag -AssetName $cmpZipName -AssetsHtml $html -DestZipPath $z2

        $ex1 = Join-Path $tmp "ex1"; $ex2 = Join-Path $tmp "ex2"
        [System.IO.Compression.ZipFile]::ExtractToDirectory($z1, $ex1)
        [System.IO.Compression.ZipFile]::ExtractToDirectory($z2, $ex2)
        $e1 = Get-ChildItem $ex1 -Filter "*.exe" | Select-Object -First 1
        $e2 = Get-ChildItem $ex2 -Filter "*.exe" | Select-Object -First 1
        if (-not $e1 -or -not $e2) { throw "Extracted Mihomo zip missing .exe" }
        Copy-Item $e1.FullName $stdExe -Force
        Copy-Item $e2.FullName $cmpExe -Force
    } finally {
        if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    }

    $stdGo = Get-BinaryGoAmd64Tag -Path $stdExe
    $cmpGo = Get-BinaryGoAmd64Tag -Path $cmpExe
    if ($stdGo -eq "v1") { throw "Standard Mihomo binary unexpectedly tagged GOAMD64=v1" }
    if ($cmpGo -ne "v1") { throw "Compatible Mihomo binary expected GOAMD64=v1, got '$cmpGo'" }

    Write-Host "==> Running 'clash -t default.yaml' validation on both $Tag kernels..." -ForegroundColor Cyan
    $cfgDir = Join-Path $Root "config"
    Test-KernelDefaultYaml -KernelExe $stdExe -ConfigDir $cfgDir
    Test-KernelDefaultYaml -KernelExe $cmpExe -ConfigDir $cfgDir

    $mfObj = [ordered]@{
        Tag               = $Tag
        StandardZip       = $stdZipName
        StandardZipSha256 = $z1Sha
        StandardExeSha256 = (Get-FileHash $stdExe -Algorithm SHA256).Hash.ToLower()
        StandardGoAmd64   = $stdGo
        StandardExePath   = $stdExe
        CompatZip         = $cmpZipName
        CompatZipSha256   = $z2Sha
        CompatExeSha256   = (Get-FileHash $cmpExe -Algorithm SHA256).Hash.ToLower()
        CompatGoAmd64     = $cmpGo
        CompatExePath     = $cmpExe
    }
    [System.IO.File]::WriteAllText($mfPath, ($mfObj | ConvertTo-Json -Depth 4), (New-Object System.Text.UTF8Encoding($false)))
    return [PSCustomObject]$mfObj
}

function Sync-ZashboardBundle {
    param([string]$Tag)
    if (-not $Tag) {
        $Tag = Resolve-LatestReleaseTag -Repo "Zephyruso/zashboard" -RequiredPattern '^v\d+\.\d+\.\d+.*$'
    }
    Write-Host "==> Syncing Zephyruso/zashboard ($Tag)" -ForegroundColor Cyan
    $dir = Join-Path $CacheRoot ("zashboard\" + $Tag)
    $mfPath = Join-Path $dir "manifest.json"
    $zashDir = Join-Path $dir "Zash"
    $indexFile = Join-Path $zashDir "index.html"

    if ((Test-Path $mfPath) -and (Test-Path $indexFile)) {
        try {
            $mf = (Get-Content $mfPath -Raw -Encoding UTF8) | ConvertFrom-Json
            if ($mf.Tag -eq $Tag) {
                Write-Host "    Using cached Zashboard $Tag" -ForegroundColor DarkGray
                return $mf
            }
        } catch {}
    }

    $null = New-Item -ItemType Directory -Force -Path $dir
    $html = Get-ExpandedAssetsHtml -Repo "Zephyruso/zashboard" -Tag $Tag
    $tmp = Join-Path $dir (".tmp_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
    $null = New-Item -ItemType Directory -Force -Path $tmp
    try {
        $zp = Join-Path $tmp "dist.zip"
        $zipSha = Download-VerifiedAssetZip -Repo "Zephyruso/zashboard" -Tag $Tag -AssetName "dist.zip" -AssetsHtml $html -DestZipPath $zp
        $ex = Join-Path $tmp "extracted"
        [System.IO.Compression.ZipFile]::ExtractToDirectory($zp, $ex)
        $srcRoot = if (Test-Path (Join-Path $ex "dist\index.html")) { Join-Path $ex "dist" }
                   elseif (Test-Path (Join-Path $ex "index.html")) { $ex }
                   else { throw "Zashboard dist.zip missing index.html" }
        if (Test-Path $zashDir) { Remove-Item $zashDir -Recurse -Force }
        Copy-Item $srcRoot $zashDir -Recurse -Force
    } finally {
        if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    }

    $mfObj = [ordered]@{
        Tag       = $Tag
        ZipSha256 = $zipSha
        ZashDir   = $zashDir
    }
    [System.IO.File]::WriteAllText($mfPath, ($mfObj | ConvertTo-Json -Depth 3), (New-Object System.Text.UTF8Encoding($false)))
    return [PSCustomObject]$mfObj
}

function Sync-GeoDataPair {
    param([string]$Tag = "latest")
    if (-not $Tag) { $Tag = "latest" }
    Write-Host "==> Syncing MetaCubeX/meta-rules-dat ($Tag)" -ForegroundColor Cyan
    $dir = Join-Path $CacheRoot ("geodata\" + $Tag)
    $mfPath = Join-Path $dir "manifest.json"
    $geoIpDst = Join-Path $dir "geoip.metadb"
    $geoSiteDst = Join-Path $dir "GeoSite.dat"

    $null = New-Item -ItemType Directory -Force -Path $dir
    $html = Get-ExpandedAssetsHtml -Repo "MetaCubeX/meta-rules-dat" -Tag $Tag

    $rxGeoIp = 'sha256:([0-9a-f]{64})"\s+aria-label="Copy to clipboard digest for ' + [regex]::Escape("geoip.metadb")
    if ($html -notmatch $rxGeoIp) {
        throw "Official SHA-256 digest not found for 'geoip.metadb' in MetaCubeX/meta-rules-dat ($Tag)"
    }
    $expectedIpSha = $matches[1].ToLower()

    $rxGeoSite = 'sha256:([0-9a-f]{64})"\s+aria-label="Copy to clipboard digest for ' + [regex]::Escape("geosite.dat")
    if ($html -notmatch $rxGeoSite) {
        throw "Official SHA-256 digest not found for 'geosite.dat' in MetaCubeX/meta-rules-dat ($Tag)"
    }
    $expectedSiteSha = $matches[1].ToLower()

    $ipReady = (Test-Path $geoIpDst) -and ((Get-FileHash $geoIpDst -Algorithm SHA256).Hash.ToLower() -eq $expectedIpSha)
    $siteReady = (Test-Path $geoSiteDst) -and ((Get-FileHash $geoSiteDst -Algorithm SHA256).Hash.ToLower() -eq $expectedSiteSha)

    if ($ipReady -and $siteReady) {
        Write-Host "    Using cached MetaCubeX/meta-rules-dat ($Tag, SHA-256 matched live release)" -ForegroundColor DarkGray
    } else {
        $tmp = Join-Path $dir (".tmp_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
        $null = New-Item -ItemType Directory -Force -Path $tmp
        try {
            if (-not $ipReady) {
                $tmpIp = Join-Path $tmp "geoip.metadb"
                $null = Download-VerifiedAssetZip -Repo "MetaCubeX/meta-rules-dat" -Tag $Tag -AssetName "geoip.metadb" -AssetsHtml $html -DestZipPath $tmpIp
                if ((Get-Item $tmpIp).Length -lt 102400) { throw "Downloaded geoip.metadb suspiciously small" }
                Copy-Item $tmpIp $geoIpDst -Force
            }
            if (-not $siteReady) {
                $tmpSite = Join-Path $tmp "geosite.dat"
                $null = Download-VerifiedAssetZip -Repo "MetaCubeX/meta-rules-dat" -Tag $Tag -AssetName "geosite.dat" -AssetsHtml $html -DestZipPath $tmpSite
                if ((Get-Item $tmpSite).Length -lt 102400) { throw "Downloaded geosite.dat suspiciously small" }
                Copy-Item $tmpSite $geoSiteDst -Force
            }
        } finally {
            if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }

    $mfObj = [ordered]@{
        Tag           = $Tag
        GeoIpSha256   = $expectedIpSha
        GeoIpPath     = $geoIpDst
        GeoSiteSha256 = $expectedSiteSha
        GeoSitePath   = $geoSiteDst
    }
    [System.IO.File]::WriteAllText($mfPath, ($mfObj | ConvertTo-Json -Depth 3), (New-Object System.Text.UTF8Encoding($false)))
    return [PSCustomObject]$mfObj
}

function Update-ThirdPartyNoticeText {
    param([string]$NoticeText, $MihomoInfo, $ZashInfo)
    $mStart = "<!-- MIHOMO_KERNEL_TABLE_START -->"
    $mEnd = "<!-- MIHOMO_KERNEL_TABLE_END -->"
    if ($NoticeText.Contains($mStart) -and $NoticeText.Contains($mEnd)) {
        $mBlock = @"
$mStart
| Package Variant | Shipped Binary | Upstream Stable Release | License |
| --- | --- | --- | --- |
| Standard (``dekisugiwin-<ver>.zip``) | ``bin/clash-amd64.exe`` (unmodified ``GOAMD64=$($MihomoInfo.StandardGoAmd64)``) | [$($MihomoInfo.Tag)](https://github.com/MetaCubeX/mihomo/releases/tag/$($MihomoInfo.Tag)) (``$($MihomoInfo.StandardZip)``) | GNU General Public License v3.0 |
| Compatible (``dekisugiwin-<ver>-compatible.zip``) | ``bin/clash-amd64.exe`` (unmodified ``GOAMD64=$($MihomoInfo.CompatGoAmd64)`` compatible) | [$($MihomoInfo.Tag)](https://github.com/MetaCubeX/mihomo/releases/tag/$($MihomoInfo.Tag)) (``$($MihomoInfo.CompatZip)``) | GNU General Public License v3.0 |
$mEnd
"@
        $NoticeText = [regex]::Replace($NoticeText, [regex]::Escape($mStart) + "[\s\S]*?" + [regex]::Escape($mEnd), $mBlock.Trim())
    }
    $zStart = "<!-- ZASHBOARD_TABLE_START -->"
    $zEnd = "<!-- ZASHBOARD_TABLE_END -->"
    if ($NoticeText.Contains($zStart) -and $NoticeText.Contains($zEnd)) {
        $zBlock = @"
$zStart
| | |
| --- | --- |
| Shipped as | ``config/Web/Zash/`` (upstream release [``$($ZashInfo.Tag)``](https://github.com/Zephyruso/zashboard/releases/tag/$($ZashInfo.Tag)), unmodified) |
| License | MIT ([``licenses/MIT-zashboard.txt``](licenses/MIT-zashboard.txt)) |
| Source | <https://github.com/Zephyruso/zashboard> |
$zEnd
"@
        $NoticeText = [regex]::Replace($NoticeText, [regex]::Escape($zStart) + "[\s\S]*?" + [regex]::Escape($zEnd), $zBlock.Trim())
    }
    $norm = ($NoticeText -replace "`r`n", "`n" -replace "`r", "`n").TrimEnd("`n") + "`n"
    return $norm
}

Assert-ValidPeExe -Path $ExePath
$exeSha = (Get-FileHash $ExePath -Algorithm SHA256).Hash.ToLower()
Write-Host "==> Target dekisugiwin.exe verified ($([Math]::Round((Get-Item $ExePath).Length / 1KB, 1)) KB, SHA256: $exeSha)" -ForegroundColor Green

$mihomo = Sync-MihomoPair -Tag $MihomoTag
$zash = Sync-ZashboardBundle -Tag $ZashboardTag
$geodata = Sync-GeoDataPair -Tag $GeoTag

# Stamp updated THIRD_PARTY_NOTICES.md in workspace if applicable
$noticePath = Join-Path $Root "THIRD_PARTY_NOTICES.md"
$updatedNotice = Update-ThirdPartyNoticeText -NoticeText ([System.IO.File]::ReadAllText($noticePath, [System.Text.Encoding]::UTF8)) -MihomoInfo $mihomo -ZashInfo $zash
[System.IO.File]::WriteAllText($noticePath, $updatedNotice, (New-Object System.Text.UTF8Encoding($false)))

if ($SyncLocalRuntime) {
    $binDir = Join-Path $Root "bin"
    $null = New-Item -ItemType Directory -Force -Path $binDir
    foreach ($pair in @(
        @{ Src = $mihomo.StandardExePath; Dst = (Join-Path $binDir "clash-amd64.exe") },
        @{ Src = $mihomo.CompatExePath; Dst = (Join-Path $binDir "clash-amd64-compatible.exe") }
    )) {
        try {
            if (-not (Test-Path $pair.Dst) -or ((Get-FileHash $pair.Src -Algorithm SHA256).Hash -ne (Get-FileHash $pair.Dst -Algorithm SHA256).Hash)) {
                Copy-Item $pair.Src $pair.Dst -Force -ErrorAction Stop
            }
        } catch {
            Write-Warning "Skipped overwriting locked $($pair.Dst) (packaging uses upstream cache)."
        }
    }
    $localZash = Join-Path $Root "config\Web\Zash"
    try {
        if (Test-Path $localZash) { Remove-Item $localZash -Recurse -Force -ErrorAction Stop }
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $localZash)
        Copy-Item $zash.ZashDir $localZash -Recurse -Force -ErrorAction Stop
    } catch {
        Write-Warning "Skipped updating local config\Web\Zash (files in use?): $_"
    }
    $localCfgDir = Join-Path $Root "config"
    foreach ($gp in @(
        @{ Src = $geodata.GeoIpPath; Dst = (Join-Path $localCfgDir "geoip.metadb") },
        @{ Src = $geodata.GeoSitePath; Dst = (Join-Path $localCfgDir "GeoSite.dat") }
    )) {
        try {
            if (-not (Test-Path $gp.Dst) -or ((Get-FileHash $gp.Src -Algorithm SHA256).Hash -ne (Get-FileHash $gp.Dst -Algorithm SHA256).Hash)) {
                Copy-Item $gp.Src $gp.Dst -Force -ErrorAction Stop
            }
        } catch {
            Write-Warning "Skipped overwriting locked $($gp.Dst) (packaging uses upstream cache)."
        }
    }
}

# Build leak-scan rule list
$textExt = ".yaml", ".yml", ".xml", ".json", ".txt", ".md", ".ps1", ".list", ".conf"
$patterns = New-Object System.Collections.ArrayList
[void]$patterns.Add(@{ Name = "GitHub token";                    Rx = 'gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}' })
[void]$patterns.Add(@{ Name = "URL carrying a token/key";        Rx = 'https?://[^\s"''<>]+[?&](token|key|sub|password)=[^\s"''<>&]+' })
[void]$patterns.Add(@{ Name = "Non-empty controller secret";     Rx = '(?m)^\s*secret\s*:\s*["'']?[^\s"''#]+' })
[void]$patterns.Add(@{ Name = "Proxy node (server/password/uuid)"; Rx = '(?m)^\s*-?\s*(server|password|uuid)\s*:\s*["'']?[^\s"''#]+' })
if ($PrivateDenyListPath -and (Test-Path $PrivateDenyListPath)) {
    foreach ($line in (Get-Content $PrivateDenyListPath -Encoding UTF8)) {
        if ($line.Trim() -and -not $line.TrimStart().StartsWith("#")) {
            [void]$patterns.Add(@{ Name = "Local deny-list"; Rx = $line.Trim() })
        }
    }
}

function New-StagedZipPackage {
    param(
        [string]$PkgName,
        [string]$KernelSourcePath,
        [string]$VariantLabel
    )
    $stage = Join-Path $OutDir (".stage-" + $PkgName + "-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
    $zip = Join-Path $OutDir "$PkgName.zip"
    foreach ($f in @($zip, "$zip.sha256")) { if (Test-Path $f) { Remove-Item $f -Force } }
    $null = New-Item -ItemType Directory -Force -Path $stage
    try {
        Write-Host "==> Staging [$VariantLabel] $PkgName" -ForegroundColor Cyan
        Copy-Item $ExePath (Join-Path $stage "dekisugiwin.exe") -Force
        $binDst = Join-Path $stage "bin"
        $null = New-Item -ItemType Directory -Force -Path $binDst
        Copy-Item $KernelSourcePath (Join-Path $binDst "clash-amd64.exe") -Force

        $cfgSrc = Join-Path $Root "config"
        $cfgDst = Join-Path $stage "config"
        $null = New-Item -ItemType Directory -Force -Path $cfgDst
        Copy-Item (Join-Path $cfgSrc "default.yaml") (Join-Path $cfgDst "default.yaml") -Force
        Copy-Item (Join-Path $cfgSrc "default.yaml") (Join-Path $cfgDst "config.yaml") -Force
        Copy-Item $geodata.GeoIpPath (Join-Path $cfgDst "geoip.metadb") -Force
        Copy-Item $geodata.GeoSitePath (Join-Path $cfgDst "GeoSite.dat") -Force
        Copy-Item (Join-Path $cfgSrc "rules") (Join-Path $cfgDst "rules") -Recurse -Force
        $null = New-Item -ItemType Directory -Force -Path (Join-Path $cfgDst "Web")
        Copy-Item $zash.ZashDir (Join-Path $cfgDst "Web\Zash") -Recurse -Force

        foreach ($f in "LICENSE", "THIRD_PARTY_NOTICES.md", "app_icon.ico") {
            $srcFile = Join-Path $Root $f
            if (-not (Test-Path $srcFile)) { throw "Required repository file missing: $srcFile" }
            Copy-Item $srcFile $stage -Force
        }
        $licSrc = Join-Path $Root "licenses"
        if (-not (Test-Path $licSrc)) { throw "Missing licenses directory: $licSrc" }
        Copy-Item $licSrc (Join-Path $stage "licenses") -Recurse -Force
        Copy-Item (Join-Path $Root "LICENSE") (Join-Path $stage "licenses\GPL-3.0.txt") -Force

        Write-Host "==> Scanning [$VariantLabel] staged text files ($($patterns.Count) rules)..." -ForegroundColor Cyan
        $hits = @()
        foreach ($file in (Get-ChildItem $stage -Recurse -File | Where-Object { $textExt -contains $_.Extension.ToLower() })) {
            $content = [System.IO.File]::ReadAllText($file.FullName, [System.Text.Encoding]::UTF8)
            foreach ($p in $patterns) {
                if ($content -match $p.Rx) { $hits += "$($p.Name): $($file.FullName.Substring($stage.Length + 1))" }
            }
        }
        if ($hits.Count -gt 0) {
            $hits | ForEach-Object { Write-Host "  LEAK? $_" -ForegroundColor Red }
            throw "Leak scan failed on $PkgName"
        }

        Write-Host "==> Writing $PkgName.zip" -ForegroundColor Cyan
        $zipStream = [System.IO.File]::Open($zip, [System.IO.FileMode]::Create)
        $archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($file in (Get-ChildItem $stage -Recurse -File)) {
                $rel = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
                $entry = $archive.CreateEntry($rel, [System.IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = $file.LastWriteTime
                $entryStream = $entry.Open()
                $inStream = [System.IO.File]::OpenRead($file.FullName)
                try { $inStream.CopyTo($entryStream) } finally { $inStream.Close(); $entryStream.Close() }
            }
        } finally {
            $archive.Dispose()
            $zipStream.Close()
        }

        $z = [System.IO.Compression.ZipFile]::OpenRead($zip)
        try { $names = @($z.Entries | ForEach-Object { $_.FullName }) } finally { $z.Dispose() }
        foreach ($m in "dekisugiwin.exe", "app_icon.ico", "bin/clash-amd64.exe", "config/default.yaml", "config/config.yaml", "config/geoip.metadb", "config/GeoSite.dat", "config/Web/Zash/index.html", "LICENSE", "THIRD_PARTY_NOTICES.md", "licenses/GPL-3.0.txt", "licenses/MIT-zashboard.txt") {
            if ($names -notcontains $m) { throw "Package $PkgName missing required entry '$m'" }
        }
        $bad = @($names | Where-Object { $_ -match '(?i)settings\.xml$|original.*\.yaml$|\.log$|\.ps1$|\.cs$|cache\.db$|\\' })
        if ($bad.Count -gt 0) { throw "Package $PkgName contains forbidden entries: $($bad -join ', ')" }

        $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
        [System.IO.File]::WriteAllText("$zip.sha256", "$hash  $PkgName.zip`n", [System.Text.Encoding]::ASCII)

        if ($EmitMirrorFolders) {
            $mirrorDir = Join-Path $OutDir $PkgName
            try {
                if (Test-Path $mirrorDir) { Remove-Item $mirrorDir -Recurse -Force -ErrorAction Stop }
                Copy-Item $stage $mirrorDir -Recurse -Force -ErrorAction Stop
            } catch {
                Write-Host "    (Skipped refreshing unpacked folder '$mirrorDir' - locked)" -ForegroundColor DarkGray
            }
        }

        $mb = [Math]::Round((Get-Item $zip).Length / 1MB, 1)
        Write-Host "  Built [$VariantLabel]: $zip ($mb MB, $($names.Count) entries)" -ForegroundColor Green
        Write-Host "  SHA-256: $hash"
        return [PSCustomObject]@{ Zip = $zip; Sha256File = "$zip.sha256"; Sha256 = $hash; Entries = $names.Count }
    } finally {
        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

function New-PanelZipPackage {
    param([string]$PkgName)
    $stage = Join-Path $OutDir (".stage-" + $PkgName + "-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
    $zip = Join-Path $OutDir "$PkgName.zip"
    foreach ($f in @($zip, "$zip.sha256")) { if (Test-Path $f) { Remove-Item $f -Force } }
    $null = New-Item -ItemType Directory -Force -Path $stage
    try {
        Write-Host "==> Staging [panel-only] $PkgName" -ForegroundColor Cyan
        Copy-Item $ExePath (Join-Path $stage "dekisugiwin.exe") -Force

        $cfgSrc = Join-Path $Root "config"
        $cfgDst = Join-Path $stage "config"
        $null = New-Item -ItemType Directory -Force -Path $cfgDst
        Copy-Item (Join-Path $cfgSrc "default.yaml") (Join-Path $cfgDst "default.yaml") -Force
        Copy-Item (Join-Path $cfgSrc "rules") (Join-Path $cfgDst "rules") -Recurse -Force

        foreach ($f in "LICENSE", "THIRD_PARTY_NOTICES.md", "app_icon.ico") {
            $srcFile = Join-Path $Root $f
            if (-not (Test-Path $srcFile)) { throw "Required repository file missing: $srcFile" }
            Copy-Item $srcFile $stage -Force
        }
        $licSrc = Join-Path $Root "licenses"
        if (-not (Test-Path $licSrc)) { throw "Missing licenses directory: $licSrc" }
        Copy-Item $licSrc (Join-Path $stage "licenses") -Recurse -Force
        Copy-Item (Join-Path $Root "LICENSE") (Join-Path $stage "licenses\GPL-3.0.txt") -Force

        Write-Host "==> Scanning [panel-only] staged text files ($($patterns.Count) rules)..." -ForegroundColor Cyan
        $hits = @()
        foreach ($file in (Get-ChildItem $stage -Recurse -File | Where-Object { $textExt -contains $_.Extension.ToLower() })) {
            $content = [System.IO.File]::ReadAllText($file.FullName, [System.Text.Encoding]::UTF8)
            foreach ($p in $patterns) {
                if ($content -match $p.Rx) { $hits += "$($p.Name): $($file.FullName.Substring($stage.Length + 1))" }
            }
        }
        if ($hits.Count -gt 0) {
            $hits | ForEach-Object { Write-Host "  LEAK? $_" -ForegroundColor Red }
            throw "Leak scan failed on $PkgName"
        }

        Write-Host "==> Writing $PkgName.zip" -ForegroundColor Cyan
        $zipStream = [System.IO.File]::Open($zip, [System.IO.FileMode]::Create)
        $archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($file in (Get-ChildItem $stage -Recurse -File)) {
                $rel = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
                $entry = $archive.CreateEntry($rel, [System.IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = $file.LastWriteTime
                $entryStream = $entry.Open()
                $inStream = [System.IO.File]::OpenRead($file.FullName)
                try { $inStream.CopyTo($entryStream) } finally { $inStream.Close(); $entryStream.Close() }
            }
        } finally {
            $archive.Dispose()
            $zipStream.Close()
        }

        $z = [System.IO.Compression.ZipFile]::OpenRead($zip)
        try { $names = @($z.Entries | ForEach-Object { $_.FullName }) } finally { $z.Dispose() }
        foreach ($m in "dekisugiwin.exe", "app_icon.ico", "config/default.yaml", "LICENSE", "THIRD_PARTY_NOTICES.md", "licenses/GPL-3.0.txt", "licenses/MIT-zashboard.txt") {
            if ($names -notcontains $m) { throw "Panel package $PkgName missing required entry '$m'" }
        }
        $bad = @($names | Where-Object { $_ -match '(?i)^bin/clash-amd64\.exe$|^config/geoip\.metadb$|^config/GeoSite\.dat$|^config/Web/Zash/|settings\.xml$|original.*\.yaml$|\.log$|\.ps1$|\.cs$|cache\.db$|\\' })
        if ($bad.Count -gt 0) { throw "Panel package $PkgName contains forbidden entries: $($bad -join ', ')" }

        $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
        [System.IO.File]::WriteAllText("$zip.sha256", "$hash  $PkgName.zip`n", [System.Text.Encoding]::ASCII)

        $kb = [Math]::Round((Get-Item $zip).Length / 1KB, 1)
        Write-Host "  Built [panel-only]: $zip ($kb KB, $($names.Count) entries)" -ForegroundColor Green
        Write-Host "  SHA-256: $hash"
        return [PSCustomObject]@{ Zip = $zip; Sha256File = "$zip.sha256"; Sha256 = $hash; Entries = $names.Count }
    } finally {
        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

$stdPkg = New-StagedZipPackage -PkgName "dekisugiwin-$Version" -KernelSourcePath $mihomo.StandardExePath -VariantLabel "standard ($($mihomo.Tag) $($mihomo.StandardGoAmd64))"
$cmpPkg = New-StagedZipPackage -PkgName "dekisugiwin-$Version-compatible" -KernelSourcePath $mihomo.CompatExePath -VariantLabel "compatible ($($mihomo.Tag) $($mihomo.CompatGoAmd64))"
$panelPkg = New-PanelZipPackage -PkgName "dekisugiwin-${Version}_panel"

$result = [ordered]@{
    Version            = $Version
    ExeSha256          = $exeSha
    MihomoTag          = $mihomo.Tag
    MihomoStdZipSha256 = $mihomo.StandardZipSha256
    MihomoCmpZipSha256 = $mihomo.CompatZipSha256
    ZashboardTag       = $zash.Tag
    ZashboardZipSha256 = $zash.ZipSha256
    GeoDataTag         = $geodata.Tag
    GeoIpSha256        = $geodata.GeoIpSha256
    GeoSiteSha256      = $geodata.GeoSiteSha256
    StandardZip        = $stdPkg.Zip
    StandardZipSha256  = $stdPkg.Sha256
    CompatZip          = $cmpPkg.Zip
    CompatZipSha256    = $cmpPkg.Sha256
    PanelZip           = $panelPkg.Zip
    PanelZipSha256     = $panelPkg.Sha256
}
if ($ManifestOutPath) {
    [System.IO.File]::WriteAllText($ManifestOutPath, ($result | ConvertTo-Json -Depth 4), (New-Object System.Text.UTF8Encoding($false)))
}
return [PSCustomObject]$result
