<#
.SYNOPSIS
    Single-source multi-platform Mihomo profile synchronizer & validator.
    Reads config/default.yaml as the single source of truth and deterministically derives:
      - config/config.yaml
      - profiles/androidbox4.yaml
      - profiles/routerMC2.yaml
#>
param(
    [switch]$Check,
    [switch]$SkipKernelTest,
    [string]$KernelPath = "",
    [string]$ExportDir = "",
    [ValidateSet("Main", "Back", "Extra")][string[]]$ActiveSlots = @("Main", "Back", "Extra")
)

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
chcp 65001 | Out-Null
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $PSScriptRoot
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$Utf8Strict = New-Object System.Text.UTF8Encoding($false, $true)

function Normalize-Lf {
    param([string]$Text)
    if ($null -eq $Text) { return "" }
    if ($Text.Length -gt 0 -and $Text[0] -eq [char]0xFEFF) {
        $Text = $Text.Substring(1)
    }
    $norm = $Text -replace "`r`n", "`n" -replace "`r", "`n"
    return ($norm.TrimEnd("`n") + "`n")
}

function Replace-Required {
    param(
        [string]$Text,
        [string]$Pattern,
        [string]$Replacement,
        [string]$Description,
        [int]$ExpectedCount = 1,
        [int]$MinCount = -1
    )
    $rxMatches = [regex]::Matches($Text, $Pattern)
    $count = $rxMatches.Count
    if ($MinCount -ge 0) {
        if ($count -lt $MinCount) {
            throw "Transform assertion failed ($Description): expected at least $MinCount matches, got $count."
        }
    } elseif ($count -ne $ExpectedCount) {
        throw "Transform assertion failed ($Description): expected $ExpectedCount matches, got $count."
    }
    $updated = [regex]::Replace($Text, $Pattern, $Replacement)
    return [PSCustomObject]@{
        Text  = $updated
        Count = $count
    }
}

function Enable-SubscriptionSlots {
    param(
        [string]$Text,
        [string[]]$Slots = @("Main", "Back", "Extra")
    )

    $slotMap = @{
        Main  = @{ Provider = "1.Main";  Prefix = "Main-"  }
        Back  = @{ Provider = "2.Back";  Prefix = "Back-"  }
        Extra = @{ Provider = "3.Extra"; Prefix = "Extra-" }
    }

    $t = $Text
    foreach ($slot in $Slots) {
        if (-not $slotMap.ContainsKey($slot)) {
            throw "Unknown slot '$slot'."
        }
        $prov = $slotMap[$slot].Provider
        $pfx = $slotMap[$slot].Prefix
        $provEsc = [regex]::Escape($prov)
        $pfxEsc = [regex]::Escape($pfx)

        $t = (Replace-Required -Text $t -Pattern "(?m)^([ \t]*)#[ \t]*-[ \t]+(${pfxEsc}[^\n]+)" -Replacement '${1}- ${2}' -Description "uncomment ${pfx}* entries in Main Proxy" -ExpectedCount 7).Text
        $t = (Replace-Required -Text $t -Pattern "(?m)^([ \t]*${provEsc}:\n)[ \t]*hidden:[ \t]*true\n" -Replacement '${1}' -Description "unhide ${prov} provider" -ExpectedCount 1).Text
        $t = (Replace-Required -Text $t -Pattern "(?m)^([ \t]*- name: ${pfxEsc}[^\n]+\n)[ \t]*hidden:[ \t]*true\n" -Replacement '${1}' -Description "unhide ${pfx}* proxy groups" -ExpectedCount 7).Text
    }

    if ($Slots.Count -eq 3) {
        if ($t -match '(?m)^[ \t]*hidden:[ \t]*true\b') {
            throw "Post-check failed: profile still contains hidden: true."
        }
        if ($t -match '(?m)^[ \t]*#[ \t]*-[ \t]+(?:Main|Back|Extra)-') {
            throw "Post-check failed: profile still contains commented slot entry."
        }
    }
    return $t
}

function Derive-AndroidProfile {
    param(
        [string]$BaseYaml,
        [string[]]$Slots = @("Main", "Back", "Extra")
    )

    $tunMatches = [regex]::Matches($BaseYaml, '(?ms)^tun:\n(?:[ \t]+[^\n]*\n?)*')
    if ($tunMatches.Count -ne 1) {
        throw "Transform assertion failed (android tun block): expected 1 match, got $($tunMatches.Count)."
    }

    $tunBlock = $tunMatches[0].Value
    $r1 = Replace-Required -Text $tunBlock -Pattern '(?m)^([ \t]+enable:\s*)false\b' -Replacement '${1}true' -Description "android tun.enable -> true" -ExpectedCount 1
    $r2 = Replace-Required -Text $r1.Text -Pattern '(?m)^([ \t]+stack:\s*)gvisor\b' -Replacement '${1}system' -Description "android tun.stack -> system" -ExpectedCount 1
    $newTunBlock = $r2.Text

    $body = $BaseYaml.Substring(0, $tunMatches[0].Index) + $newTunBlock + $BaseYaml.Substring($tunMatches[0].Index + $tunMatches[0].Length)
    $body = Enable-SubscriptionSlots -Text $body -Slots $Slots
    return (Normalize-Lf $body)
}

function Derive-RouterProfile {
    param(
        [string]$BaseYaml,
        [string[]]$Slots = @("Main", "Back", "Extra")
    )

    $t = Enable-SubscriptionSlots -Text $BaseYaml -Slots $Slots
    $t = (Replace-Required -Text $t -Pattern '(?m)^find-process-mode:\s*strict\b' -Replacement 'find-process-mode: off' -Description "router find-process-mode -> off" -ExpectedCount 1).Text
    $t = (Replace-Required -Text $t -Pattern '(?m)^external-controller:\s*127\.0\.0\.1:9090\b' -Replacement 'external-controller: 0.0.0.0:9090' -Description "router external-controller -> 0.0.0.0:9090" -ExpectedCount 1).Text

    $procRes = Replace-Required -Text $t -Pattern '(?m)^[ \t]+-[ \t]+PROCESS-NAME,[^\n]*(?:\n|$)' -Replacement '' -Description "router remove PROCESS-NAME rules" -MinCount 1
    $t = $procRes.Text
    if ($t -match 'PROCESS-NAME,') {
        throw "Post-check failed: router profile still contains PROCESS-NAME rules."
    }

    Write-Host "    [Router] 已移除 $($procRes.Count) 条 Android PROCESS-NAME 规则（保留 ipv6/tun/external-ui/log-level）。" -ForegroundColor DarkGray
    return (Normalize-Lf $t)
}

function Invoke-LeakScan {
    param(
        [string]$Label,
        [string]$Content,
        [System.Collections.ArrayList]$Patterns
    )
    foreach ($p in $Patterns) {
        if ($Content -match $p.Rx) {
            throw "Leak scan failed ($($p.Name)) in $Label"
        }
    }

    $ppMatch = [regex]::Match($Content, '(?ms)^proxy-providers:\n(?:[ \t]+[^\n]*\n?)*')
    if (-not $ppMatch.Success) {
        throw "Leak scan structure check failed: missing proxy-providers section in $Label"
    }
    foreach ($line in ($ppMatch.Value -split "`n")) {
        if ($line -match '^[ \t]+url:') {
            if ($line -notmatch '^[ \t]+url:[ \t]*(?:""|'''')[ \t]*(?:#.*)?$') {
                throw "Leak scan failed (Non-empty proxy-providers url) in $Label"
            }
        }
    }
}

function Resolve-MihomoKernel {
    param([string]$PreferredPath)
    $candidates = New-Object System.Collections.Generic.List[string]
    if ($PreferredPath) { [void]$candidates.Add($PreferredPath) }
    [void]$candidates.Add((Join-Path $Root "build\bin\clash-amd64.exe"))
    [void]$candidates.Add((Join-Path $Root "bin\clash-amd64.exe"))
    [void]$candidates.Add("C:\dekisugiwin\bin\clash-amd64.exe")

    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) {
            return (Resolve-Path $c).Path
        }
    }
    throw "Mihomo kernel (clash-amd64.exe) not found in any expected location. Pass -KernelPath or -SkipKernelTest."
}

function Test-YamlWithKernel {
    param(
        [string]$KernelExe,
        [string]$ConfigDir,
        [string]$YamlPath,
        [string]$Label
    )
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $KernelExe
    $psi.Arguments = "-t -d `"$ConfigDir`" -f `"$YamlPath`""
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
        throw "Kernel validation timed out for $Label ($YamlPath)"
    }
    $combined = ($outT.Result + "`n" + $errT.Result).Trim()
    if ($p.ExitCode -ne 0 -or ($combined -notmatch 'successful')) {
        throw "Kernel validation failed for $Label (exit=$($p.ExitCode)):`n$combined"
    }
    Write-Host "    [Kernel -t OK] $Label" -ForegroundColor Green
}

try {
    $defaultPath = Join-Path $Root "config\default.yaml"
    $configPath = Join-Path $Root "config\config.yaml"
    $profilesDir = Join-Path $Root "profiles"
    $androidPath = Join-Path $profilesDir "androidbox4.yaml"
    $routerPath = Join-Path $profilesDir "routerMC2.yaml"
    $configDir = Join-Path $Root "config"

    if (-not (Test-Path $defaultPath)) {
        throw "Source of truth not found: $defaultPath"
    }

    $rawDefaultBytes = [System.IO.File]::ReadAllBytes($defaultPath)
    if ($rawDefaultBytes.Length -ge 3 -and $rawDefaultBytes[0] -eq 0xEF -and $rawDefaultBytes[1] -eq 0xBB -and $rawDefaultBytes[2] -eq 0xBF) {
        throw "Encoding policy violation: config/default.yaml must NOT contain a UTF-8 BOM."
    }
    $rawDefaultText = $Utf8Strict.GetString($rawDefaultBytes)
    if ($rawDefaultText.Contains("`r")) {
        throw "Line-ending policy violation: config/default.yaml must use pure LF (no CR characters)."
    }

    $slotOrder = @("Main", "Back", "Extra")
    $normalizedSlots = @($slotOrder | Where-Object { $ActiveSlots -contains $_ })
    if ($normalizedSlots.Count -eq 0) {
        throw "ActiveSlots must contain at least one of: Main, Back, Extra."
    }

    $isExport = -not [string]::IsNullOrWhiteSpace($ExportDir)
    if ($isExport -and $Check) {
        throw "-ExportDir and -Check cannot be used together."
    }
    if (-not $isExport -and $normalizedSlots.Count -ne 3) {
        throw "Reduced -ActiveSlots ($($normalizedSlots -join ', ')) can only be used with -ExportDir so tracked templates in profiles/ stay unchanged."
    }

    $resolvedExportDir = ""
    if ($isExport) {
        $rawExport = $ExportDir.Trim()
        if ([System.IO.Path]::IsPathRooted($rawExport)) {
            $resolvedExportDir = [System.IO.Path]::GetFullPath($rawExport).TrimEnd('\', '/')
        } else {
            $resolvedExportDir = [System.IO.Path]::GetFullPath((Join-Path (Get-Location).Path $rawExport)).TrimEnd('\', '/')
        }
        $rootFull = [System.IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
        $cfgFull = [System.IO.Path]::GetFullPath($configDir).TrimEnd('\', '/')
        $prfFull = [System.IO.Path]::GetFullPath($profilesDir).TrimEnd('\', '/')
        if ($resolvedExportDir.Equals($rootFull, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "ExportDir '$resolvedExportDir' cannot overwrite repository root '$rootFull'."
        }
        foreach ($fb in @($cfgFull, $prfFull)) {
            if ($resolvedExportDir.Equals($fb, [System.StringComparison]::OrdinalIgnoreCase) -or
                $resolvedExportDir.StartsWith("$fb\", [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "ExportDir '$resolvedExportDir' cannot target or sit inside tracked directory '$fb'."
            }
        }
    }

    $baseText = Normalize-Lf $rawDefaultText
    $configExpected = $baseText
    $androidExpected = Derive-AndroidProfile -BaseYaml $baseText -Slots $normalizedSlots
    $routerExpected = Derive-RouterProfile -BaseYaml $baseText -Slots $normalizedSlots

    $patterns = New-Object System.Collections.ArrayList
    [void]$patterns.Add(@{ Name = "GitHub token";                      Rx = 'gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}' })
    [void]$patterns.Add(@{ Name = "URL carrying a token/key";          Rx = 'https?://[^\s"''<>]+[?&](token|key|sub|password)=[^\s"''<>&]+' })
    [void]$patterns.Add(@{ Name = "Non-empty controller secret";       Rx = '(?m)^\s*secret\s*:\s*["'']?[^\s"''#]+' })
    [void]$patterns.Add(@{ Name = "Proxy node (server/password/uuid)"; Rx = '(?m)^\s*-?\s*(server|password|uuid)\s*:\s*["'']?[^\s"''#]+' })
    $denyListPath = Join-Path $PSScriptRoot ".private-denylist.txt"
    if (Test-Path $denyListPath) {
        foreach ($line in (Get-Content $denyListPath -Encoding UTF8)) {
            $trimmed = $line.Trim()
            if ($trimmed -and -not $trimmed.StartsWith("#")) {
                [void]$patterns.Add(@{ Name = "Local deny-list"; Rx = $trimmed })
            }
        }
    }

    if ($isExport) {
        $expAndroidPath = Join-Path $resolvedExportDir "androidbox4.yaml"
        $expRouterPath = Join-Path $resolvedExportDir "routerMC2.yaml"
        $targets = @(
            @{ Label = $expAndroidPath; Path = $expAndroidPath; Expected = $androidExpected; WriteTarget = $true },
            @{ Label = $expRouterPath;  Path = $expRouterPath;  Expected = $routerExpected;  WriteTarget = $true }
        )
        if (-not (Test-Path $resolvedExportDir)) {
            $null = New-Item -ItemType Directory -Force -Path $resolvedExportDir
        }
        Write-Host "==> 正在导出定制槽位 ($($normalizedSlots -join ', ')) 的多端配置至: $resolvedExportDir" -ForegroundColor Cyan
        foreach ($item in $targets) {
            Invoke-LeakScan -Label $item.Label -Content $item.Expected -Patterns $patterns
            [System.IO.File]::WriteAllText($item.Path, $item.Expected, $Utf8NoBom)
            Write-Host "    [Exported] $($item.Label)" -ForegroundColor Green
        }
    } else {
        $targets = @(
            @{ Label = "config/default.yaml";        Path = $defaultPath; Expected = $baseText;        WriteTarget = $false },
            @{ Label = "config/config.yaml";         Path = $configPath;  Expected = $configExpected;  WriteTarget = $true  },
            @{ Label = "profiles/androidbox4.yaml";  Path = $androidPath; Expected = $androidExpected; WriteTarget = $true  },
            @{ Label = "profiles/routerMC2.yaml";    Path = $routerPath;  Expected = $routerExpected;  WriteTarget = $true  }
        )

        if (-not $Check) {
            if (-not (Test-Path $profilesDir)) {
                $null = New-Item -ItemType Directory -Force -Path $profilesDir
            }
            Write-Host "==> 正在基于 config/default.yaml 派生并校验多端配置..." -ForegroundColor Cyan
            foreach ($item in $targets) {
                Invoke-LeakScan -Label $item.Label -Content $item.Expected -Patterns $patterns
                if ($item.WriteTarget) {
                    [System.IO.File]::WriteAllText($item.Path, $item.Expected, $Utf8NoBom)
                    Write-Host "    [Synced] $($item.Label)" -ForegroundColor Green
                }
            }
        } else {
            Write-Host "==> 正在校验多端配置是否与 config/default.yaml 严格同步 (-Check)..." -ForegroundColor Cyan
            $driftList = New-Object System.Collections.Generic.List[string]
            foreach ($item in $targets) {
                if (-not (Test-Path $item.Path)) {
                    [void]$driftList.Add("缺失文件: $($item.Label)")
                    continue
                }
                $diskBytes = [System.IO.File]::ReadAllBytes($item.Path)
                if ($diskBytes.Length -ge 3 -and $diskBytes[0] -eq 0xEF -and $diskBytes[1] -eq 0xBB -and $diskBytes[2] -eq 0xBF) {
                    [void]$driftList.Add("编码违规 (含 UTF-8 BOM): $($item.Label)")
                    continue
                }
                $diskText = $Utf8Strict.GetString($diskBytes)
                if ($diskText.Contains("`r")) {
                    [void]$driftList.Add("换行符违规 (含 CR/CRLF): $($item.Label)")
                    continue
                }
                $expectedBytes = $Utf8NoBom.GetBytes($item.Expected)
                if ($diskBytes.Length -ne $expectedBytes.Length -or $diskText -cne $item.Expected) {
                    [void]$driftList.Add("内容与单源派生不一致: $($item.Label)")
                    continue
                }
                Invoke-LeakScan -Label $item.Label -Content $diskText -Patterns $patterns
                Write-Host "    [Check OK] $($item.Label)" -ForegroundColor Green
            }
            if ($driftList.Count -gt 0) {
                foreach ($d in $driftList) {
                    Write-Host "  [DRIFT] $d" -ForegroundColor Red
                }
                throw "Multi-platform profile check failed ($($driftList.Count) issue(s)). Run scripts/sync_profiles.ps1 to re-sync."
            }
        }
    }

    if (-not $SkipKernelTest) {
        $kernelExe = Resolve-MihomoKernel -PreferredPath $KernelPath
        Write-Host "==> 使用 Mihomo 内核执行全配置合法性校验: $kernelExe" -ForegroundColor Cyan
        foreach ($item in $targets) {
            Test-YamlWithKernel -KernelExe $kernelExe -ConfigDir $configDir -YamlPath $item.Path -Label $item.Label
        }
    } else {
        Write-Host "==> 已跳过 Mihomo 内核校验 (-SkipKernelTest)。" -ForegroundColor DarkGray
    }

    Write-Host "==> 全部多端配置同步与安全校验通过。" -ForegroundColor Green
    exit 0
} catch {
    Write-Host "[ERROR] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
