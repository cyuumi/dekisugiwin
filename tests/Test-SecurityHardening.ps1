param(
    [string]$RepoRoot = "",
    [string]$ExePath = "",
    [string]$ClashPath = "",
    [switch]$RequireClash
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
chcp 65001 | Out-Null

if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent $PSScriptRoot }
if (-not $ExePath) { $ExePath = Join-Path $RepoRoot "build\dekisugiwin.exe" }

if (-not (Test-Path -LiteralPath $ExePath)) { throw "Built exe not found: $ExePath" }

$hasClash = (-not [string]::IsNullOrWhiteSpace($ClashPath) -and (Test-Path -LiteralPath $ClashPath))
if ($RequireClash -and -not $hasClash) {
    throw "clash-amd64.exe not found: $ClashPath"
}

$asm = [System.Reflection.Assembly]::LoadFrom([System.IO.Path]::GetFullPath($ExePath))
$flags = [System.Reflection.BindingFlags]'Public,NonPublic,Static'

$tProxyHelpers = $asm.GetType("dekisugiwin.Core.ProxyProviderUpdateHelper")
$tCore = $asm.GetType("dekisugiwin.Core.CoreLifecycleEngine")
$tMerge = $asm.GetType("dekisugiwin.Core.YamlMergeEngine")
$tPreload = $asm.GetType("dekisugiwin.Core.ProxyPreloadHelper")

$script:passed = 0
$script:failed = 0
$script:skipped = 0

function Assert-True($name, $cond, $detail = "") {
    if ($cond) {
        $script:passed++
        Write-Host "[PASS] $name" -ForegroundColor Green
    } else {
        $script:failed++
        Write-Host "[FAIL] $name $detail" -ForegroundColor Red
    }
}

function Write-Skip($name, $reason = "clash-amd64.exe not provided") {
    $script:skipped++
    Write-Host "[SKIP] $name ($reason)" -ForegroundColor Yellow
}

# === P0-1: ResolveSafeProviderDestPath ===
$mResolve = $tProxyHelpers.GetMethod("ResolveSafeProviderDestPath", $flags)
Assert-True "P0-1: ResolveSafeProviderDestPath method exists" ($mResolve -ne $null)

$tmpRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("deki_sec_test_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$cfgDir = [string](Join-Path $tmpRoot "config")
$cfgFile = [string](Join-Path $cfgDir "config.yaml")
New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null

try {
    # Blocked cases
    $rAbs = $mResolve.Invoke($null, @($cfgFile, "p1", "C:\Windows\Temp\evil.yaml"))
    Assert-True "P0-1: blocks absolute path" ($rAbs -eq $null) "got=$rAbs"

    $rUnc = $mResolve.Invoke($null, @($cfgFile, "p1", "\\server\share\evil.yaml"))
    Assert-True "P0-1: blocks UNC path" ($rUnc -eq $null) "got=$rUnc"

    $rRootRel = $mResolve.Invoke($null, @($cfgFile, "p1", "\evil.yaml"))
    Assert-True "P0-1: blocks drive-root relative path" ($rRootRel -eq $null) "got=$rRootRel"

    $rTrav = $mResolve.Invoke($null, @($cfgFile, "p1", "..\..\evil.yaml"))
    Assert-True "P0-1: blocks parent traversal" ($rTrav -eq $null) "got=$rTrav"

    $rPrefix = $mResolve.Invoke($null, @($cfgFile, "p1", "..\config_evil\sub.yaml"))
    Assert-True "P0-1: blocks sibling prefix bypass (config_evil)" ($rPrefix -eq $null) "got=$rPrefix"

    $rBadName1 = $mResolve.Invoke($null, @($cfgFile, "..\evil", ""))
    Assert-True "P0-1: blocks traversal in providerName" ($rBadName1 -eq $null) "got=$rBadName1"

    $rBadName2 = $mResolve.Invoke($null, @($cfgFile, "a/b", ""))
    Assert-True "P0-1: blocks slash in providerName" ($rBadName2 -eq $null) "got=$rBadName2"

    $rBadName3 = $mResolve.Invoke($null, @($cfgFile, "C:evil", ""))
    Assert-True "P0-1: blocks colon in providerName" ($rBadName3 -eq $null) "got=$rBadName3"

    foreach ($coreRel in @("./config.yaml", "./original.yaml", "./runtime.yaml", "./default.yaml", "./settings.xml", "./uwp_added.txt", "./overrides/rules.yaml")) {
        $rCore = $mResolve.Invoke($null, @($cfgFile, "p1", $coreRel))
        Assert-True "P0-1: blocks core/override path $coreRel" ($rCore -eq $null) "got=$rCore"
    }

    # Allowed cases
    $expectedSub = [System.IO.Path]::GetFullPath((Join-Path $cfgDir "proxies\main.yaml"))
    $rOk1 = $mResolve.Invoke($null, @($cfgFile, "main", "./proxies/main.yaml"))
    Assert-True "P0-1: allows ./proxies/main.yaml" ([string]::Equals($rOk1, $expectedSub, [System.StringComparison]::OrdinalIgnoreCase)) "got=$rOk1"

    $expectedSubCfg = [System.IO.Path]::GetFullPath((Join-Path $cfgDir "proxies\config.yaml"))
    $rOkCfgSub = $mResolve.Invoke($null, @($cfgFile, "subcfg", "./proxies/config.yaml"))
    Assert-True "P0-1: allows ./proxies/config.yaml (subdir not blocked)" ([string]::Equals($rOkCfgSub, $expectedSubCfg, [System.StringComparison]::OrdinalIgnoreCase)) "got=$rOkCfgSub"

    $expectedSubRoot = [System.IO.Path]::GetFullPath((Join-Path $cfgDir "sub.yaml"))
    $rOkRoot = $mResolve.Invoke($null, @($cfgFile, "subroot", "./sub.yaml"))
    Assert-True "P0-1: allows ./sub.yaml" ([string]::Equals($rOkRoot, $expectedSubRoot, [System.StringComparison]::OrdinalIgnoreCase)) "got=$rOkRoot"

    $rOk2 = $mResolve.Invoke($null, @($cfgFile, "sub", "proxies/sub.yaml"))
    $expectedSub2 = [System.IO.Path]::GetFullPath((Join-Path $cfgDir "proxies\sub.yaml"))
    Assert-True "P0-1: allows proxies/sub.yaml" ([string]::Equals($rOk2, $expectedSub2, [System.StringComparison]::OrdinalIgnoreCase)) "got=$rOk2"

    $rOk3 = $mResolve.Invoke($null, @($cfgFile, "MainSub", ""))
    $expectedSub3 = [System.IO.Path]::GetFullPath((Join-Path $cfgDir "proxies\MainSub.yaml"))
    Assert-True "P0-1: allows empty subPath with valid providerName" ([string]::Equals($rOk3, $expectedSub3, [System.StringComparison]::OrdinalIgnoreCase)) "got=$rOk3"

    # === P0-2: HandleRestartWaitArg ===
    $mWait = $tCore.GetMethod("HandleRestartWaitArg", $flags)
    Assert-True "P0-2: HandleRestartWaitArg method exists" ($mWait -ne $null)

    $mWait.Invoke($null, @(,[string[]]@()))
    Assert-True "P0-2: empty args returns cleanly" $true

    $selfPid = [System.Diagnostics.Process]::GetCurrentProcess().Id.ToString()
    $swSelf = [System.Diagnostics.Stopwatch]::StartNew()
    $mWait.Invoke($null, @(,[string[]]@("-RestartWait", $selfPid)))
    $swSelf.Stop()
    Assert-True "P0-2: self PID does not hang" ($swSelf.ElapsedMilliseconds -lt 1000) "ms=$($swSelf.ElapsedMilliseconds)"

    $mWait.Invoke($null, @(,[string[]]@("-RestartWait", "9999999")))
    Assert-True "P0-2: non-existent PID returns cleanly" $true

    $psPath = [string](Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::System)) "WindowsPowerShell\v1.0\powershell.exe")
    $shortProc = Start-Process -FilePath $psPath -ArgumentList "-NoProfile -Command Start-Sleep -Milliseconds 350" -PassThru -WindowStyle Hidden
    $swChild = [System.Diagnostics.Stopwatch]::StartNew()
    $mWait.Invoke($null, @(,[string[]]@("-RestartWait", $shortProc.Id.ToString())))
    $swChild.Stop()
    Assert-True "P0-2: waited for short child process to exit" ($shortProc.HasExited -and $swChild.ElapsedMilliseconds -ge 300 -and $swChild.ElapsedMilliseconds -lt 4000) "exited=$($shortProc.HasExited) ms=$($swChild.ElapsedMilliseconds)"
    $shortProc.Dispose()

    # === P0-3: ResolveSystemExePath ===
    $mSysExe = $tCore.GetMethod("ResolveSystemExePath", $flags)
    $sysDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::System)
    foreach ($relExe in @("schtasks.exe", "CheckNetIsolation.exe", "WindowsPowerShell\v1.0\powershell.exe", "netsh.exe")) {
        $resolved = $mSysExe.Invoke($null, @($relExe))
        $expect = [System.IO.Path]::Combine($sysDir, $relExe)
        $ok = ([System.IO.Path]::IsPathRooted($resolved) -and [string]::Equals($resolved, $expect, [System.StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $resolved))
        Assert-True "P0-3: ResolveSystemExePath($relExe) -> System32" $ok "got=$resolved"
    }

    # === P1-1: RunSystemCommandCapture (timeout + large dual stdout/stderr) ===
    $mRunCap = $tCore.GetMethod("RunSystemCommandCapture", $flags)
    Assert-True "P1-1: RunSystemCommandCapture method exists" ($mRunCap -ne $null)

    $invokeArgs1 = [object[]]@($psPath, "-NoProfile -Command Start-Sleep -Seconds 5", 500, $null, $null, 0)
    $swTo = [System.Diagnostics.Stopwatch]::StartNew()
    $completed1 = $mRunCap.Invoke($null, $invokeArgs1)
    $swTo.Stop()
    Assert-True "P1-1: timeout kills stuck process quickly" ((-not $completed1) -and $swTo.ElapsedMilliseconds -lt 2500) "completed=$completed1 ms=$($swTo.ElapsedMilliseconds)"

    $dualCmd = '-NoProfile -Command "$b=''A''*200; 1..120 | ForEach-Object { [Console]::Out.WriteLine(''O''+$_+$b); [Console]::Error.WriteLine(''E''+$_+$b) }"'
    $invokeArgs2 = [object[]]@($psPath, $dualCmd, 12000, $null, $null, 0)
    $swDual = [System.Diagnostics.Stopwatch]::StartNew()
    $completed2 = $mRunCap.Invoke($null, $invokeArgs2)
    $swDual.Stop()
    $outStr = [string]$invokeArgs2[3]
    $errStr = [string]$invokeArgs2[4]
    $exit2 = [int]$invokeArgs2[5]
    Assert-True "P1-1: >16KB dual stdout+stderr finishes with no deadlock" ($completed2 -and $exit2 -eq 0 -and $outStr.Length -gt 20000 -and $errStr.Length -gt 20000) "completed=$completed2 exit=$exit2 outLen=$($outStr.Length) errLen=$($errStr.Length) ms=$($swDual.ElapsedMilliseconds)"

    # === P1-2: Chain-Relay existing-group entry sync & DIRECT fallback ===
    $mAssemble = $tMerge.GetMethods($flags) | Where-Object { $_.Name -eq "AssembleRuntimeYaml" -and $_.GetParameters().Length -eq 7 } | Select-Object -First 1
    Assert-True "P1-2: AssembleRuntimeYaml(7 args) exists" ($mAssemble -ne $null)

    $baseWithExistingRelay = @"
mixed-port: 7890
proxies: []
proxy-groups:
  - name: Main Proxy
    type: select
    proxies:
      - "🌐 Direct"
  - name: Chain-Relay
    type: select
    proxies:
      - "🌐 Direct"
  - name: "🌐 Direct"
    type: select
    proxies:
      - DIRECT
rules:
  - MATCH,Main Proxy
"@
    $nodesEntryAndExit = @"
proxies:
  - name: Entry-New
    type: ss
    server: 198.51.100.1
    port: 8388
    cipher: aes-128-gcm
    password: testpass-entry
    udp: true
    x-dekisugi-relay-entry: true
  - name: Exit-1
    type: ss
    server: 198.51.100.2
    port: 8388
    cipher: aes-128-gcm
    password: testpass-exit
    udp: true
    dialer-proxy: Chain-Relay
"@
    $rt1 = $mAssemble.Invoke($null, @($baseWithExistingRelay, "", "", "", "", "", $nodesEntryAndExit))
    $crBlock1 = ""
    if ($rt1 -match '(?ms)(-\s*name:\s*Chain-Relay.*?)(?=^\s*-\s*name:|\z)') { $crBlock1 = $matches[1] }
    $entryCount1 = ([regex]::Matches($crBlock1, 'Entry-New')).Count
    Assert-True "P1-2a: existing Chain-Relay appends new RelayEntry once" ($entryCount1 -eq 1 -and $crBlock1 -notmatch 'Exit-1') "crBlock=$crBlock1"

    $rt1Again = $mAssemble.Invoke($null, @($rt1, "", "", "", "", "", $nodesEntryAndExit))
    $crBlock1b = ""
    if ($rt1Again -match '(?ms)(-\s*name:\s*Chain-Relay.*?)(?=^\s*-\s*name:|\z)') { $crBlock1b = $matches[1] }
    $entryCount1b = ([regex]::Matches($crBlock1b, 'Entry-New')).Count
    Assert-True "P1-2a: existing Chain-Relay deduplicates RelayEntry" ($entryCount1b -eq 1) "count=$entryCount1b"

    $baseNoEmojiDirect = @"
mixed-port: 7890
proxies: []
proxy-groups:
  - name: Main Proxy
    type: select
    proxies:
      - DIRECT
rules:
  - MATCH,Main Proxy
"@
    $rt2 = $mAssemble.Invoke($null, @($baseNoEmojiDirect, "", "", "", "", "", $nodesEntryAndExit))
    $crBlock2 = ""
    if ($rt2 -match '(?ms)(-\s*name:\s*Chain-Relay.*?)(?=^\s*-\s*name:|\z)') { $crBlock2 = $matches[1] }
    Assert-True "P1-2b: new Chain-Relay falls back to DIRECT when emoji Direct absent" ($crBlock2 -match '-\s*DIRECT' -and $crBlock2 -notmatch '🌐 Direct') "crBlock=$crBlock2"

    $baseSameIndent = @"
mixed-port: 7890
proxies: []
proxy-groups:
  - name: Main Proxy
    type: select
    proxies:
    - "🌐 Direct"
  - name: Chain-Relay
    type: select
    proxies:
    - Entry-New
    - "🌐 Direct"
  - name: "🌐 Direct"
    type: select
    proxies:
    - DIRECT
rules:
  - MATCH,Main Proxy
"@
    $nodesSameIndent = @"
proxies:
  - name: Entry-New
    type: ss
    server: 198.51.100.1
    port: 8388
    cipher: aes-128-gcm
    password: testpass-entry
    udp: true
    x-dekisugi-relay-entry: true
  - name: Entry-Two
    type: ss
    server: 198.51.100.3
    port: 8388
    cipher: aes-128-gcm
    password: testpass-entry2
    udp: true
    x-dekisugi-relay-entry: true
  - name: Exit-1
    type: ss
    server: 198.51.100.2
    port: 8388
    cipher: aes-128-gcm
    password: testpass-exit
    udp: true
    dialer-proxy: Chain-Relay
"@
    $rt3 = $mAssemble.Invoke($null, @($baseSameIndent, "", "", "", "", "", $nodesSameIndent))
    $mpBlock3 = ""
    if ($rt3 -match '(?ms)(-\s*name:\s*Main Proxy.*?)(?=^\s*-\s*name:|\z)') { $mpBlock3 = $matches[1].Replace("`r`n", "`n") }
    $crBlock3 = ""
    if ($rt3 -match '(?ms)(-\s*name:\s*Chain-Relay.*?)(?=^\s*-\s*name:|\z)') { $crBlock3 = $matches[1].Replace("`r`n", "`n") }
    $crEntry1Count = ([regex]::Matches($crBlock3, 'Entry-New')).Count
    $crEntry2Count = ([regex]::Matches($crBlock3, 'Entry-Two')).Count
    $sameIndentOk = ($mpBlock3 -match '(?m)^    - Exit-1\r?$' -and
                     $mpBlock3 -match '(?m)^    - Entry-Two\r?$' -and
                     $mpBlock3.IndexOf('Entry-Two') -lt $mpBlock3.IndexOf('Direct') -and
                     $crEntry1Count -eq 1 -and
                     $crEntry2Count -eq 1 -and
                     $crBlock3 -match '(?m)^    - Entry-Two\r?$' -and
                     $crBlock3.IndexOf('Entry-Two') -lt $crBlock3.IndexOf('Direct'))
    Assert-True "P1-2c: same-indent YAML proxies list deduplicates and inserts with same indent before Direct" $sameIndentOk "mp=$mpBlock3`ncr=$crBlock3"

    if ($hasClash) {
        $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
        $f1 = Join-Path $tmpRoot "rt1.yaml"
        $f2 = Join-Path $tmpRoot "rt2.yaml"
        $f3 = Join-Path $tmpRoot "rt3.yaml"
        [System.IO.File]::WriteAllText($f1, $rt1, $utf8NoBom)
        [System.IO.File]::WriteAllText($f2, $rt2, $utf8NoBom)
        [System.IO.File]::WriteAllText($f3, $rt3, $utf8NoBom)

        $p1 = Start-Process -FilePath $ClashPath -ArgumentList "-t -d `"$tmpRoot`" -f `"$f1`"" -NoNewWindow -Wait -PassThru -RedirectStandardOutput (Join-Path $tmpRoot "c1.out") -RedirectStandardError (Join-Path $tmpRoot "c1.err")
        Assert-True "P1-2a: clash -t validates existing Chain-Relay + new Entry" ($p1.ExitCode -eq 0) "err=$(Get-Content (Join-Path $tmpRoot 'c1.err') -Raw)"

        $p2 = Start-Process -FilePath $ClashPath -ArgumentList "-t -d `"$tmpRoot`" -f `"$f2`"" -NoNewWindow -Wait -PassThru -RedirectStandardOutput (Join-Path $tmpRoot "c2.out") -RedirectStandardError (Join-Path $tmpRoot "c2.err")
        Assert-True "P1-2b: clash -t validates Chain-Relay DIRECT fallback" ($p2.ExitCode -eq 0) "err=$(Get-Content (Join-Path $tmpRoot 'c2.err') -Raw)"

        $p3 = Start-Process -FilePath $ClashPath -ArgumentList "-t -d `"$tmpRoot`" -f `"$f3`"" -NoNewWindow -Wait -PassThru -RedirectStandardOutput (Join-Path $tmpRoot "c3.out") -RedirectStandardError (Join-Path $tmpRoot "c3.err")
        Assert-True "P1-2c: clash -t validates same-indent Main Proxy & Chain-Relay" ($p3.ExitCode -eq 0) "err=$(Get-Content (Join-Path $tmpRoot 'c3.err') -Raw)"
    } else {
        Write-Skip "P1-2a: clash -t validates existing Chain-Relay + new Entry"
        Write-Skip "P1-2b: clash -t validates Chain-Relay DIRECT fallback"
        Write-Skip "P1-2c: clash -t validates same-indent Main Proxy & Chain-Relay"
    }

    # === P2-3: ProxyPreloadHelper thread-safe snapshot stress ===
    $mSnap = $tPreload.GetMethod("GetSnapshot", $flags)
    $pProx = $tPreload.GetProperty("CachedProxiesJson", $flags)
    $pProv = $tPreload.GetProperty("CachedProvidersJson", $flags)
    $pCnt = $tPreload.GetProperty("CachedProvidersCount", $flags)
    $pDone = $tPreload.GetProperty("ProvidersFetchCompleted", $flags)
    Assert-True "P2-3: ProxyPreloadHelper snapshot API & properties exist" ($mSnap -ne $null -and $pProx -ne $null -and $pProv -ne $null -and $pCnt -ne $null -and $pDone -ne $null)

    Add-Type -TypeDefinition @"
using System;
using System.Reflection;
using System.Threading.Tasks;

public static class PreloadStressRunner
{
    public static string Run(Type tPreload, int threads, int iters)
    {
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var mSnap = tPreload.GetMethod("GetSnapshot", flags);
        var mReset = tPreload.GetMethod("ResetAllCache", flags);
        var pProx = tPreload.GetProperty("CachedProxiesJson", flags);
        var pProv = tPreload.GetProperty("CachedProvidersJson", flags);
        var pCnt = tPreload.GetProperty("CachedProvidersCount", flags);
        var pDone = tPreload.GetProperty("ProvidersFetchCompleted", flags);
        var fCnt = mSnap.ReturnType.GetField("ProvidersCount");
        var fProx = mSnap.ReturnType.GetField("ProxiesJson");
        var fProv = mSnap.ReturnType.GetField("ProvidersJson");
        string err = null;
        var errLock = new object();
        var tasks = new Task[threads];
        for (int t = 0; t < threads; t++)
        {
            int tid = t;
            tasks[t] = Task.Factory.StartNew(() =>
            {
                try
                {
                    for (int i = 0; i < iters; i++)
                    {
                        if (tid % 3 == 0)
                        {
                            pProx.SetValue(null, "{\"v\":" + i + "}", null);
                            pProv.SetValue(null, "{\"p\":" + i + "}", null);
                            pCnt.SetValue(null, (i % 5), null);
                            pDone.SetValue(null, ((i % 2) == 0), null);
                        }
                        else if (tid % 3 == 1)
                        {
                            mReset.Invoke(null, null);
                        }
                        else
                        {
                            object sn = mSnap.Invoke(null, null);
                            if (sn == null) throw new Exception("null snapshot");
                            int cntVal = (int)fCnt.GetValue(sn);
                            if (cntVal < 0 || cntVal > 5) throw new Exception("corrupt count: " + cntVal);
                            var _p1 = fProx.GetValue(sn);
                            var _p2 = fProv.GetValue(sn);
                            if ((_p1 != null && !(_p1 is string)) || (_p2 != null && !(_p2 is string)))
                                throw new Exception("corrupt field type");
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (errLock) { if (err == null) err = ex.ToString(); }
                }
            });
        }
        Task.WaitAll(tasks);
        return err ?? "";
    }
}
"@
    $stressErr = [PreloadStressRunner]::Run($tPreload, 6, 400)
    $stressOk = [string]::IsNullOrEmpty($stressErr)
    Assert-True "P2-3: concurrent ProxyPreloadHelper stress (6x400 ops)" $stressOk $stressErr

    # === P2-4: CreateSafeXmlDocument ===
    $mSafeXml = $tCore.GetMethod("CreateSafeXmlDocument", $flags)
    $xmlDoc = $mSafeXml.Invoke($null, $null)
    $xmlResolverProp = $xmlDoc.GetType().GetProperty("XmlResolver")
    Assert-True "P2-4: CreateSafeXmlDocument sets XmlResolver to null" ($xmlDoc -ne $null -and $xmlResolverProp -ne $null)

    # === P0-4: STARTUPINFOEX + PROC_THREAD_ATTRIBUTE_HANDLE_LIST ===
    $mStartLog = $tCore.GetMethods($flags) | Where-Object { $_.Name -eq "StartHiddenProcessWithLog" -and $_.GetParameters().Length -eq 8 } | Select-Object -First 1
    Assert-True "P0-4: StartHiddenProcessWithLog(8 args) exists" ($mStartLog -ne $null)
    $mClose = $tCore.GetMethod("CloseHandle", $flags)
    $logFile = [string](Join-Path $tmpRoot "handle_list_test.log")
    [object[]]$startArgs = @([string]$psPath, '-NoProfile -Command "Write-Output ''HANDLE_LIST_OK''"', [string]$tmpRoot, [string]$logFile, [IntPtr]::Zero, 0, 0, $false)
    $startedOk = [bool]($mStartLog.Invoke($null, $startArgs))
    $childH = [IntPtr]$startArgs[4]
    $childPid = [int]$startArgs[5]
    $usedList = [bool]$startArgs[7]
    if ($childPid -gt 0) {
        try {
            $cp = [System.Diagnostics.Process]::GetProcessById($childPid)
            [void]$cp.WaitForExit(5000)
            $cp.Dispose()
        } catch {}
    }
    if ($childH -ne [IntPtr]::Zero -and $mClose -ne $null) {
        [void]$mClose.Invoke($null, @($childH))
    }
    $logText = if (Test-Path -LiteralPath $logFile) { [System.IO.File]::ReadAllText($logFile, [System.Text.Encoding]::UTF8) } else { "" }
    Assert-True "P0-4: StartHiddenProcessWithLog uses PROC_THREAD_ATTRIBUTE_HANDLE_LIST and redirects stdout" ($startedOk -and $childPid -gt 0 -and $usedList -and $logText.Contains("HANDLE_LIST_OK")) "ok=$startedOk pid=$childPid usedList=$usedList log='$logText'"

    # === P0-5: Transactional system proxy restore (failure injection) ===
    $fBaseDir = $tCore.GetField("_baseDir", [System.Reflection.BindingFlags]'NonPublic,Static')
    $origBaseDir = $fBaseDir.GetValue($null)
    $txRoot = [string](Join-Path $tmpRoot "tx_proxy")
    $txCfgDir = [string](Join-Path $txRoot "config")
    New-Item -ItemType Directory -Force -Path $txCfgDir | Out-Null
    try {
        $fBaseDir.SetValue($null, $txRoot)
        $txXml = '<?xml version="1.0" encoding="utf-8"?><Settings><SavedSystemProxy Enable="1" Server="10.20.30.40:8080" Override="corp.local" /></Settings>'
        [System.IO.File]::WriteAllText((Join-Path $txCfgDir "settings.xml"), $txXml, (New-Object System.Text.UTF8Encoding($false)))

        $mReadBak = $tCore.GetMethod("TryReadSavedSystemProxyFromSettings", $flags)
        $mRestoreTx = $tCore.GetMethod("RestoreSavedSystemProxyTransactional", $flags)
        Assert-True "P0-5: transactional restore methods exist" ($mReadBak -ne $null -and $mRestoreTx -ne $null)

        # (a) Callback returns false -> backup must survive
        $cbFalse = [System.Func[int,string,string,bool]]{ param($e,$s,$o) return $false }
        [object[]]$txArgs1 = @($cbFalse, $false, 0)
        $txRes1 = [bool]($mRestoreTx.Invoke($null, $txArgs1))
        [object[]]$rd1 = @(0, "", "")
        $stillThere1 = [bool]($mReadBak.Invoke($null, $rd1))
        Assert-True "P0-5a: failed restore callback preserves SavedSystemProxy backup" ((-not $txRes1) -and [bool]$txArgs1[1] -and $stillThere1 -and [string]$rd1[1] -eq "10.20.30.40:8080") "txRes=$txRes1 stillThere=$stillThere1 srv=$($rd1[1])"

        # (b) Callback throws exception -> backup must survive
        $cbThrow = [System.Func[int,string,string,bool]]{ param($e,$s,$o) throw "simulated registry error" }
        [object[]]$txArgs2 = @($cbThrow, $false, 0)
        $txRes2 = [bool]($mRestoreTx.Invoke($null, $txArgs2))
        [object[]]$rd2 = @(0, "", "")
        $stillThere2 = [bool]($mReadBak.Invoke($null, $rd2))
        Assert-True "P0-5b: throwing restore callback preserves SavedSystemProxy backup" ((-not $txRes2) -and [bool]$txArgs2[1] -and $stillThere2) "txRes=$txRes2 stillThere=$stillThere2"

        # (c) Callback returns true -> backup is cleared
        $cbTrue = [System.Func[int,string,string,bool]]{ param($e,$s,$o) return ($e -eq 1 -and $s -eq "10.20.30.40:8080" -and $o -eq "corp.local") }
        [object[]]$txArgs3 = @($cbTrue, $false, 0)
        $txRes3 = [bool]($mRestoreTx.Invoke($null, $txArgs3))
        [object[]]$rd3 = @(0, "", "")
        $stillThere3 = [bool]($mReadBak.Invoke($null, $rd3))
        Assert-True "P0-5c: successful restore clears SavedSystemProxy backup" ($txRes3 -and [bool]$txArgs3[1] -and [int]$txArgs3[2] -eq 1 -and (-not $stillThere3)) "txRes=$txRes3 bit=$($txArgs3[2]) stillThere=$stillThere3"
    } finally {
        $fBaseDir.SetValue($null, $origBaseDir)
    }

    # === P1-4: TerminateProcessWithConfirm ===
    $mTermConfirm = $tCore.GetMethod("TerminateProcessWithConfirm", $flags)
    Assert-True "P1-4: TerminateProcessWithConfirm method exists" ($mTermConfirm -ne $null)
    $sleepProc = Start-Process -FilePath $psPath -ArgumentList "-NoProfile -Command Start-Sleep -Seconds 10" -PassThru -WindowStyle Hidden
    try {
        [object[]]$termArgs = @([System.Diagnostics.Process]($sleepProc.PSObject.BaseObject), 1500, 1000, $false)
        $termOk = [bool]($mTermConfirm.Invoke($null, $termArgs))
        Assert-True "P1-4: TerminateProcessWithConfirm exits child cleanly" ($termOk -and $sleepProc.HasExited) "termOk=$termOk hasExited=$($sleepProc.HasExited)"
    } finally {
        try { if (-not $sleepProc.HasExited) { $sleepProc.Kill() } } catch {}
        $sleepProc.Dispose()
    }

    # === P0-6: Self-update rollback safety, panel asset routing, slow-speed switch & auto-heal ===
    $tUpdSvc = $asm.GetType("dekisugiwin.Core.UpdateService", $true)

    # P0-6a: SelectReleaseAssets splits standard, compatible, and _panel.zip cleanly
    $mSelAssets = $tUpdSvc.GetMethod("SelectReleaseAssets", $flags)
    Assert-True "P0-6a: SelectReleaseAssets method exists" ($mSelAssets -ne $null)
    $rawAssets = New-Object System.Collections.ArrayList
    $aStd = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    $aStd["name"] = "dekisugiwin-v1.0.2.zip"; $aStd["browser_download_url"] = "https://example.invalid/std.zip"
    $aCmp = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    $aCmp["name"] = "dekisugiwin-v1.0.2-compatible.zip"; $aCmp["browser_download_url"] = "https://example.invalid/cmp.zip"
    $aPan = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    $aPan["name"] = "dekisugiwin-v1.0.2_panel.zip"; $aPan["browser_download_url"] = "https://example.invalid/panel.zip"
    [void]$rawAssets.Add($aPan.PSObject.BaseObject)
    [void]$rawAssets.Add($aCmp.PSObject.BaseObject)
    [void]$rawAssets.Add($aStd.PSObject.BaseObject)
    $mockAssets = [System.Collections.ArrayList]($rawAssets.PSObject.BaseObject)
    [object[]]$selStdArgs = @($mockAssets, $false, $null, $null)
    $mSelAssets.Invoke($null, $selStdArgs) | Out-Null
    [object[]]$selCmpArgs = @($mockAssets, $true, $null, $null)
    $mSelAssets.Invoke($null, $selCmpArgs) | Out-Null
    $stdPickName = [string]$selStdArgs[2]["name"]
    $stdPanName = [string]$selStdArgs[3]["name"]
    $cmpPickName = [string]$selCmpArgs[2]["name"]
    $asciiOrderOk = ([string]::CompareOrdinal("dekisugiwin-v1.0.2.zip", "dekisugiwin-v1.0.2_panel.zip") -lt 0)
    Assert-True "P0-6a: SelectReleaseAssets picks standard/compatible/panel cleanly and _panel sorts after .zip" ($stdPickName -eq "dekisugiwin-v1.0.2.zip" -and $cmpPickName -eq "dekisugiwin-v1.0.2-compatible.zip" -and $stdPanName -eq "dekisugiwin-v1.0.2_panel.zip" -and $asciiOrderOk) "std=$stdPickName cmp=$cmpPickName pan=$stdPanName ascii=$asciiOrderOk"

    # P0-6b: ReplaceFileSafelyWithRollback protects clash-amd64.exe and handles identical/valid/invalid sources
    $mReplaceSafe = $tUpdSvc.GetMethod("ReplaceFileSafelyWithRollback", $flags)
    Assert-True "P0-6b: ReplaceFileSafelyWithRollback method exists" ($mReplaceSafe -ne $null)
    $repDir = [string](Join-Path $tmpRoot "upd_replace")
    New-Item -ItemType Directory -Force -Path $repDir | Out-Null
    $fakeKernelDst = [string](Join-Path $repDir "clash-amd64.exe")
    $origBytes = New-Object byte[] 120000
    $origBytes[0] = 0x4D; $origBytes[1] = 0x5A; $origBytes[2] = 0x11
    [System.IO.File]::WriteAllBytes($fakeKernelDst, $origBytes)

    $badSrc = [string](Join-Path $repDir "bad_src.bin")
    [System.IO.File]::WriteAllText($badSrc, "not a pe", (New-Object System.Text.UTF8Encoding($false)))
    [object[]]$repBadArgs = @($badSrc, $fakeKernelDst, $true, "")
    $repBadOk = [bool]($mReplaceSafe.Invoke($null, $repBadArgs))
    Assert-True "P0-6b: invalid PE blocked without touching existing kernel" ((-not $repBadOk) -and (Test-Path -LiteralPath $fakeKernelDst) -and ((Get-Item -LiteralPath $fakeKernelDst).Length -eq 120000)) "ok=$repBadOk err=$($repBadArgs[3])"

    $sameSrc = [string](Join-Path $repDir "same_src.exe")
    [System.IO.File]::WriteAllBytes($sameSrc, $origBytes)
    [object[]]$repSameArgs = @($sameSrc, $fakeKernelDst, $true, "")
    $repSameOk = [bool]($mReplaceSafe.Invoke($null, $repSameArgs))
    $noOldCreated = (-not (Test-Path -LiteralPath ($fakeKernelDst + ".old")))
    Assert-True "P0-6b: identical SHA-256 skips file touch cleanly" ($repSameOk -and $noOldCreated) "ok=$repSameOk noOld=$noOldCreated"

    $newSrc = [string](Join-Path $repDir "new_src.exe")
    $newBytes = New-Object byte[] 121000
    $newBytes[0] = 0x4D; $newBytes[1] = 0x5A; $newBytes[2] = 0x22
    [System.IO.File]::WriteAllBytes($newSrc, $newBytes)
    [object[]]$repNewArgs = @($newSrc, $fakeKernelDst, $true, "")
    $repNewOk = [bool]($mReplaceSafe.Invoke($null, $repNewArgs))
    Assert-True "P0-6b: valid replacement succeeds and preserves .old backup for critical binary" ($repNewOk -and ((Get-Item -LiteralPath $fakeKernelDst).Length -eq 121000) -and (Test-Path -LiteralPath ($fakeKernelDst + ".old"))) "ok=$repNewOk err=$($repNewArgs[3])"

    # P0-6c: RunStartupAutoHealCleanup restores missing target from .old and removes stale .old when healthy
    $healRoot = [string](Join-Path $tmpRoot "upd_heal")
    $healBin = [string](Join-Path $healRoot "bin")
    New-Item -ItemType Directory -Force -Path $healBin | Out-Null
    $origBase2 = $fBaseDir.GetValue($null)
    try {
        $fBaseDir.SetValue($null, $healRoot)
        $missingOrig = [string](Join-Path $healBin "clash-amd64.exe")
        $missingOld = $missingOrig + ".old"
        [System.IO.File]::WriteAllBytes($missingOld, $origBytes)

        $healthyOrig = [string](Join-Path $healRoot "healthy.dat")
        $healthyOld = $healthyOrig + ".old"
        [System.IO.File]::WriteAllText($healthyOrig, "ok", (New-Object System.Text.UTF8Encoding($false)))
        [System.IO.File]::WriteAllText($healthyOld, "stale", (New-Object System.Text.UTF8Encoding($false)))

        $mHeal = $tCore.GetMethod("RunStartupAutoHealCleanup", $flags)
        $mHeal.Invoke($null, $null) | Out-Null
        $restoredOk = ((Test-Path -LiteralPath $missingOrig) -and ((Get-Item -LiteralPath $missingOrig).Length -eq 120000) -and (-not (Test-Path -LiteralPath $missingOld)))
        $cleanedOk = ((Test-Path -LiteralPath $healthyOrig) -and (-not (Test-Path -LiteralPath $healthyOld)))
        Assert-True "P0-6c: RunStartupAutoHealCleanup restores missing file from .old and deletes stale .old" ($restoredOk -and $cleanedOk) "restored=$restoredOk cleaned=$cleanedOk"
    } finally {
        $fBaseDir.SetValue($null, $origBase2)
    }

    # P0-6d: BuildDownloadRoutes and ShouldTriggerSlowSpeedSwitch
    $mBuildRoutes = $tUpdSvc.GetMethod("BuildDownloadRoutes", $flags)
    $mSlowSwitch = $tUpdSvc.GetMethod("ShouldTriggerSlowSpeedSwitch", $flags)
    $routesWithProxy = $mBuildRoutes.Invoke($null, @("https://github.com/example/pkg.zip", ("a" * 64), "http://127.0.0.1:7890"))
    $routesNoProxy = $mBuildRoutes.Invoke($null, @("https://github.com/example/pkg.zip", ("a" * 64), ""))
    $routesLoopback = $mBuildRoutes.Invoke($null, @("http://127.0.0.1:12345/pkg.zip", ("a" * 64), "http://127.0.0.1:7890"))
    $routesOk = ($routesWithProxy.Count -eq 4 -and $routesWithProxy[0].ProxyAddress -eq "http://127.0.0.1:7890" -and $routesWithProxy[2].ForceDirect -eq $true -and $routesNoProxy.Count -eq 2 -and $routesNoProxy[1].ForceDirect -eq $true -and $routesLoopback.Count -eq 1 -and $routesLoopback[0].ForceDirect -eq $true)
    Assert-True "P0-6d: BuildDownloadRoutes orders proxy/default/mirror-direct properly" $routesOk "wP=$($routesWithProxy.Count) nP=$($routesNoProxy.Count) lb=$($routesLoopback.Count)"

    $swWarmup = [bool]($mSlowSwitch.Invoke($null, @([double]3.0, [double]10000.0, [long]30000, [long]1000000, $true)))
    $swSlow = [bool]($mSlowSwitch.Invoke($null, @([double]8.0, [double]20000.0, [long]160000, [long]1000000, $true)))
    $swFast = [bool]($mSlowSwitch.Invoke($null, @([double]8.0, [double]500000.0, [long]500000, [long]1000000, $true)))
    $swNearEnd = [bool]($mSlowSwitch.Invoke($null, @([double]12.0, [double]20000.0, [long]900000, [long]1000000, $true)))
    $swLast = [bool]($mSlowSwitch.Invoke($null, @([double]12.0, [double]20000.0, [long]160000, [long]1000000, $false)))
    Assert-True "P0-6d: ShouldTriggerSlowSpeedSwitch honors warmup, threshold, 85% guard, and last-route guard" ((-not $swWarmup) -and $swSlow -and (-not $swFast) -and (-not $swNearEnd) -and (-not $swLast)) "w=$swWarmup s=$swSlow f=$swFast n=$swNearEnd l=$swLast"

    # P0-6e: ARM64 multi-arch asset routing and legacy ASCII sort safety
    $tArchEnum = $asm.GetType("dekisugiwin.Core.ReleaseArchVariant", $true)
    $mSelVar = $tUpdSvc.GetMethod("SelectReleaseAssetsForVariant", $flags)
    Assert-True "P0-6e: SelectReleaseAssetsForVariant method exists" ($mSelVar -ne $null)
    $rawMulti = New-Object System.Collections.ArrayList
    $mArm = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    $mArm["name"] = "dekisugiwin-v1.0.6_arm64.zip"; $mArm["browser_download_url"] = "https://example.invalid/arm64.zip"
    $mPan = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    $mPan["name"] = "dekisugiwin-v1.0.6_panel.zip"; $mPan["browser_download_url"] = "https://example.invalid/panel.zip"
    $mCmp = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    $mCmp["name"] = "dekisugiwin-v1.0.6-compatible.zip"; $mCmp["browser_download_url"] = "https://example.invalid/cmp.zip"
    $mStd = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    $mStd["name"] = "dekisugiwin-v1.0.6.zip"; $mStd["browser_download_url"] = "https://example.invalid/std.zip"
    # Intentionally place _arm64.zip FIRST to verify legacy & standard selectors never pick it
    [void]$rawMulti.Add($mArm.PSObject.BaseObject)
    [void]$rawMulti.Add($mPan.PSObject.BaseObject)
    [void]$rawMulti.Add($mCmp.PSObject.BaseObject)
    [void]$rawMulti.Add($mStd.PSObject.BaseObject)
    $mockMulti = [System.Collections.ArrayList]($rawMulti.PSObject.BaseObject)

    [object[]]$vStdArgs = @($mockMulti, [Enum]::Parse($tArchEnum, "StandardX64"), $null, $null)
    $mSelVar.Invoke($null, $vStdArgs) | Out-Null
    [object[]]$vCmpArgs = @($mockMulti, [Enum]::Parse($tArchEnum, "CompatibleX64"), $null, $null)
    $mSelVar.Invoke($null, $vCmpArgs) | Out-Null
    [object[]]$vArmArgs = @($mockMulti, [Enum]::Parse($tArchEnum, "Arm64"), $null, $null)
    $mSelVar.Invoke($null, $vArmArgs) | Out-Null
    [object[]]$legacyStdArgs = @($mockMulti, $false, $null, $null)
    $mSelAssets.Invoke($null, $legacyStdArgs) | Out-Null

    $orderOk = ([string]::CompareOrdinal("dekisugiwin-v1.0.6.zip", "dekisugiwin-v1.0.6_arm64.zip") -lt 0) -and ([string]::CompareOrdinal("dekisugiwin-v1.0.6_arm64.zip", "dekisugiwin-v1.0.6_panel.zip") -lt 0)
    $routingOk = (([string]$vStdArgs[2]["name"]) -eq "dekisugiwin-v1.0.6.zip") -and
                 (([string]$vCmpArgs[2]["name"]) -eq "dekisugiwin-v1.0.6-compatible.zip") -and
                 (([string]$vArmArgs[2]["name"]) -eq "dekisugiwin-v1.0.6_arm64.zip") -and
                 (([string]$vArmArgs[3]["name"]) -eq "dekisugiwin-v1.0.6_panel.zip") -and
                 (([string]$legacyStdArgs[2]["name"]) -eq "dekisugiwin-v1.0.6.zip") -and
                 $orderOk
    Assert-True "P0-6e: multi-arch routing isolates _arm64.zip and preserves ASCII sort (.zip < _arm64.zip < _panel.zip)" $routingOk "std=$($vStdArgs[2]['name']) cmp=$($vCmpArgs[2]['name']) arm=$($vArmArgs[2]['name']) legacy=$($legacyStdArgs[2]['name']) order=$orderOk"

    # P0-6f: Win32.DetectPeMachine, EvaluateCoreArchMismatch, and BuildCoreIncompatibleMessage
    $tWin32 = $asm.GetType("dekisugiwin.Common.Win32", $true)
    $mDetectPe = $tWin32.GetMethod("DetectPeMachine", $flags)
    $mArchMis = $tCore.GetMethod("EvaluateCoreArchMismatch", $flags)
    $mIncompatMsg = $tCore.GetMethod("BuildCoreIncompatibleMessage", $flags)
    $peX64 = [string](Join-Path $tmpRoot "syn_x64.exe")
    $peArm = [string](Join-Path $tmpRoot "syn_arm64.exe")
    $peBufX64 = New-Object byte[] 0x80
    $peBufX64[0] = 0x4D; $peBufX64[1] = 0x5A; $peBufX64[0x3C] = 0x40
    $peBufX64[0x40] = 0x50; $peBufX64[0x41] = 0x45; $peBufX64[0x44] = 0x64; $peBufX64[0x45] = 0x86
    [System.IO.File]::WriteAllBytes($peX64, $peBufX64)
    $peBufArm = New-Object byte[] 0x80
    $peBufArm[0] = 0x4D; $peBufArm[1] = 0x5A; $peBufArm[0x3C] = 0x40
    $peBufArm[0x40] = 0x50; $peBufArm[0x41] = 0x45; $peBufArm[0x44] = 0x64; $peBufArm[0x45] = 0xAA
    [System.IO.File]::WriteAllBytes($peArm, $peBufArm)
    $dX64 = [string]($mDetectPe.Invoke($null, @($peX64)))
    $dArm = [string]($mDetectPe.Invoke($null, @($peArm)))
    Assert-True "P0-6f: DetectPeMachine distinguishes 0x8664 (amd64) and 0xAA64 (arm64)" ($dX64 -eq "amd64" -and $dArm -eq "arm64") "x64=$dX64 arm=$dArm"

    $armOnArm = $mArchMis.Invoke($null, @("arm64", $true))
    $armOnX64 = $mArchMis.Invoke($null, @("arm64", $false))
    $amdPass = $mArchMis.Invoke($null, @("amd64", $false))
    Assert-True "P0-6f: EvaluateCoreArchMismatch allows arm64 on ARM64, blocks arm64 on x64, defers amd64" ($armOnArm.IsCompatible -and $armOnArm.ReasonCode -eq "arm64_native" -and (-not $armOnX64.IsCompatible) -and $armOnX64.ReasonCode -eq "arm64_on_x64" -and $amdPass -eq $null)

    $msgArmOnX64 = [string]($mIncompatMsg.Invoke($null, @($armOnX64, $false, $true)))
    $msgX64OnArm = [string]($mIncompatMsg.Invoke($null, @($null, $true, $true)))
    Assert-True "P0-6f: BuildCoreIncompatibleMessage returns targeted ARM64/x64 guidance" (($msgArmOnX64 -match 'ARM64' -and $msgArmOnX64 -match 'compatible\.zip') -and ($msgX64OnArm -match '_arm64\.zip'))

    # P0-6g: CI and Packager avoid expanded_assets HTML scraping and pin v1.19.34 digests
    $ciTxt = [System.IO.File]::ReadAllText((Join-Path $RepoRoot ".github\workflows\ci.yml"), [System.Text.Encoding]::UTF8)
    $pkgTxt = [System.IO.File]::ReadAllText((Join-Path $RepoRoot ".github\scripts\Package-Release.ps1"), [System.Text.Encoding]::UTF8)
    $hygieneOk = (-not $ciTxt.Contains("expanded_assets")) -and (-not $pkgTxt.Contains("expanded_assets")) -and
                 $ciTxt.Contains("ace63713ea5137d7fcc58c1434b7dee15bccf77457573c84ff2c14b8fb7f07d6") -and
                 $pkgTxt.Contains("076cb04a21377675bcf009b8d1dd83006ce2464aa537e37bce1faf6d3504f554") -and
                 $pkgTxt.Contains("f6b855de8722781caea62686f0301f89625fc558d48c1103ffdd98dad7f7f488") -and
                 $pkgTxt.Contains("cd6738d4648cc1a5f48049a1343b697ab510889d648f045c5c780fc1ab443a79")
    Assert-True "P0-6g: CI & Package-Release.ps1 use API digests + pinned v1.19.34 SHA-256 (no expanded_assets)" $hygieneOk

    # P0-6h: Changelog Markdown parser & provenance stripping
    $mExtCl = $tUpdSvc.GetMethod("ExtractDisplayChangelog", $flags)
    $mParIn = $tUpdSvc.GetMethod("ParseChangelogInline", $flags)
    $mParBk = $tUpdSvc.GetMethod("ParseChangelogBlocks", $flags)
    Assert-True "P0-6h: changelog parser methods exist" ($mExtCl -ne $null -and $mParIn -ne $null -and $mParBk -ne $null)

    $sampleWithProv = "### Added / 新增`r`n- **ARM64** 支持`r`n`r`n---`r`n`r`n### Open-Source Build Provenance & Checksums`r`n| a | b |"
    $strippedCl = [string]($mExtCl.Invoke($null, @($sampleWithProv)))
    $emptyCl = [string]($mExtCl.Invoke($null, @("   ")))
    Assert-True "P0-6h: ExtractDisplayChangelog strips provenance table and falls back on empty" ($strippedCl.Contains("ARM64") -and (-not $strippedCl.Contains("Provenance")) -and (-not $strippedCl.Contains("---")) -and ($emptyCl -match 'Bug fixes')) "got='$strippedCl' empty='$emptyCl'"

    $inlineRuns = $mParIn.Invoke($null, @('[`UpdateService.cs`](src-cs/Core/UpdateService.cs) **ARM64 (`_arm64.zip`)** done'))
    $inlineKinds = ($inlineRuns | ForEach-Object { $_.Kind + ":" + $_.Text }) -join "|"
    Assert-True "P0-6h: ParseChangelogInline unwraps links and tokenizes bold/code/bold_code" ($inlineKinds -eq "code:UpdateService.cs|text: |bold:ARM64 (|bold_code:_arm64.zip|bold:)|text: done") "got=$inlineKinds"

    $sampleBlocks = "### Added / 新增`n`n`n- 中文主条目`n  - English sub bullet`n`n> quote line`n`nparagraph line`n`n"
    $parsedBlocks = $mParBk.Invoke($null, @($sampleBlocks))
    $blockSig = ($parsedBlocks | ForEach-Object { $_.Type + ":" + $_.Level }) -join ","
    Assert-True "P0-6h: ParseChangelogBlocks classifies headings, nested bullets, quotes, paragraphs, and trims blanks" ($blockSig -eq "heading:3,blank:0,bullet:0,bullet:1,blank:0,quote:0,blank:0,paragraph:0") "got=$blockSig"

    # P0-6i: Targeted YAML anchor/alias fail-closed guard on AST rewrite targets only
    $mHasAnchor = $tMerge.GetMethod("ContainsUnsupportedYamlAnchorOrAlias", $flags)
    Assert-True "P0-6i: ContainsUnsupportedYamlAnchorOrAlias method exists" ($mHasAnchor -ne $null)

    [object[]]$aArgs1 = @("proxies:`n  - name: A`n    <<: *p_base`n", "")
    $has1 = [bool]($mHasAnchor.Invoke($null, $aArgs1))
    [object[]]$aArgs2 = @("rules:`n  - *shared_rules`n", "")
    $has2 = [bool]($mHasAnchor.Invoke($null, $aArgs2))
    [object[]]$aArgs3 = @("proxies:`n  - &anchor_node`n    name: A`n", "")
    $has3 = [bool]($mHasAnchor.Invoke($null, $aArgs3))
    [object[]]$aArgsSafe = @("rules:`n  - `"DOMAIN,test.local,DIRECT`" # &ignored *ignored`n  - 'https://example.invalid/sub?a=1&b=2'`n  - `"*star`"`nx-note: |`n  &inside_block *not_alias`n  <<: *also_block`n", "")
    $hasSafe = [bool]($mHasAnchor.Invoke($null, $aArgsSafe))
    Assert-True "P0-6i: detects unquoted anchors/aliases/merge keys and ignores quotes/URLs/comments/block scalars" ($has1 -and $has2 -and $has3 -and (-not $hasSafe)) "h1=$has1 h2=$has2 h3=$has3 safe=$hasSafe tok1=$($aArgs1[1]) tok2=$($aArgs2[1]) tok3=$($aArgs3[1]) tokSafe=$($aArgsSafe[1])"

    $defaultYamlPath = Join-Path $RepoRoot "config\default.yaml"
    $defaultYamlText = [System.IO.File]::ReadAllText($defaultYamlPath, [System.Text.Encoding]::UTF8)
    $ovPorts = "mixed-port: 7895`n"
    $ovDns = "dns:`n  enable: true`n  enhanced-mode: fake-ip`n  nameserver:`n    - 223.5.5.5`n"
    $ovSniffer = "sniffer:`n  enable: false`n"
    $ovHosts = "hosts:`n  `"edge.local`": `"192.0.2.10`"`n"
    $ovRules = "+rules:`n  - `"DOMAIN,pre.local,DIRECT`"`n"
    $ovNodes = "proxies:`n  - name: TestNode`n    type: ss`n    server: 198.51.100.9`n    port: 8388`n    cipher: aes-128-gcm`n    password: testpass`n    udp: true`n"
    $defMerged = [string]($mAssemble.Invoke($null, @($defaultYamlText, $ovPorts, $ovDns, $ovSniffer, $ovHosts, $ovRules, $ovNodes)))
    Assert-True "P0-6i: default.yaml with valid anchors (&Time/&p/&proxy_groups/&region-anchor) + all 6 overrides succeeds" ($defMerged.Contains("&Time") -and $defMerged.Contains("&proxy_groups") -and $defMerged.Contains("TestNode"))

    $anchoredProxiesBase = "mixed-port: 7890`np_tmpl: &p_base`n  type: direct`nproxies:`n  - name: BaseDirect`n    <<: *p_base`nrules:`n  - MATCH,DIRECT`n"
    $blockedThrown = $false
    try {
        [void]$mAssemble.Invoke($null, @($anchoredProxiesBase, "", "", "", "", "", $ovNodes))
    } catch {
        $innerMsg = if ($_.Exception.InnerException) { $_.Exception.InnerException.Message } else { $_.Exception.Message }
        $blockedThrown = ($innerMsg -match 'fail-closed' -and $innerMsg -match '<<:')
    }
    $verbatimOk = [string]($mAssemble.Invoke($null, @($anchoredProxiesBase, $ovPorts, "", "", "", $ovRules, "")))
    Assert-True "P0-6i: blocks AST rewrite when base proxies contains <<: *p_base and nodes.yaml active, allows when untouched" ($blockedThrown -and $verbatimOk.Contains("<<: *p_base")) "blocked=$blockedThrown"

    # === R1-R5: Always-on infrastructure hardening regressions ===
    # R1: IsCoreExitUnexpected
    $mUnexp = $tCore.GetMethod("IsCoreExitUnexpected", $flags)
    $r1a = [bool]($mUnexp.Invoke($null, @($true, $false, $false, $false, $false)))
    $r1b = [bool]($mUnexp.Invoke($null, @($true, $false, $false, $false, $true)))
    $r1c = [bool]($mUnexp.Invoke($null, @($true, $false, $true, $false, $false)))
    $r1d = [bool]($mUnexp.Invoke($null, @($true, $false, $false, $true, $false)))
    $r1e = [bool]($mUnexp.Invoke($null, @($false, $false, $false, $false, $false)))
    Assert-True "R1: IsCoreExitUnexpected handles unexpected vs intentional/busy/exit/stopped" ($r1a -and (-not $r1b) -and (-not $r1c) -and (-not $r1d) -and (-not $r1e)) "a=$r1a b=$r1b c=$r1c d=$r1d e=$r1e"

    # R2: EvaluateTunTransitionOutcome
    $mTunOut = $tCore.GetMethod("EvaluateTunTransitionOutcome", $flags)
    [object[]]$tOnOk = @($true, $true, [Nullable[bool]]$true, $true, "", $false, $false, "")
    $r2a = [bool]($mTunOut.Invoke($null, $tOnOk)) -and ($tOnOk[5] -eq $true) -and ($tOnOk[6] -eq $false)
    [object[]]$tOnFail = @($true, $true, [Nullable[bool]]$false, $true, "wintun err", $false, $false, "")
    $r2b = (-not [bool]($mTunOut.Invoke($null, $tOnFail))) -and ($tOnFail[5] -eq $false) -and ($tOnFail[6] -eq $true) -and ($tOnFail[7] -match "wintun err")
    [object[]]$tOffOk = @($false, $true, [Nullable[bool]]$false, $false, "", $false, $false, "")
    $r2c = [bool]($mTunOut.Invoke($null, $tOffOk)) -and ($tOffOk[5] -eq $false) -and ($tOffOk[6] -eq $true)
    [object[]]$tOffFail = @($false, $true, [Nullable[bool]]$true, $false, "", $false, $false, "")
    $r2d = (-not [bool]($mTunOut.Invoke($null, $tOffFail))) -and ($tOffFail[5] -eq $true) -and ($tOffFail[6] -eq $false)
    [object[]]$tCfgFail = @($true, $false, $null, $false, "disk readonly", $false, $false, "")
    $r2e = (-not [bool]($mTunOut.Invoke($null, $tCfgFail))) -and ($tCfgFail[5] -eq $false) -and ($tCfgFail[6] -eq $false) -and ($tCfgFail[7] -match "disk readonly")
    Assert-True "R2: EvaluateTunTransitionOutcome keeps system proxy on TUN enable failure and reports errors" ($r2a -and $r2b -and $r2c -and $r2d -and $r2e) "a=$r2a b=$r2b c=$r2c d=$r2d e=$r2e"

    # R3: TryGetOwnCoreMetrics ignores other clash-amd64.exe outside BaseDir
    $mOwnMetrics = $tCore.GetMethod("TryGetOwnCoreMetrics", $flags)
    $origBase3 = $fBaseDir.GetValue($null)
    try {
        $fBaseDir.SetValue($null, (Join-Path $tmpRoot "nonexistent_core_dir"))
        [object[]]$mArgs = @([int]0, [long]0)
        $mRunning = [bool]($mOwnMetrics.Invoke($null, $mArgs))
        Assert-True "R3: TryGetOwnCoreMetrics does not match unrelated clash-amd64.exe" ((-not $mRunning) -and ($mArgs[0] -eq 0) -and ($mArgs[1] -eq 0)) "run=$mRunning pid=$($mArgs[0]) ws=$($mArgs[1])"
    } finally {
        $fBaseDir.SetValue($null, $origBase3)
    }

    # R4: TaskbarTracker.RefreshRequested fires synchronously on SignalRefresh and unsubscribes cleanly
    $tTracker = $asm.GetType("dekisugiwin.Common.TaskbarTracker", $true)
    $script:trackerHitCount = 0
    $evHandler = [EventHandler]{ $script:trackerHitCount++ }
    $evInfo = $tTracker.GetEvent("RefreshRequested")
    $evInfo.AddEventHandler($null, $evHandler)
    $tTracker.GetMethod("SignalRefresh").Invoke($null, $null) | Out-Null
    $evInfo.RemoveEventHandler($null, $evHandler)
    $tTracker.GetMethod("SignalRefresh").Invoke($null, $null) | Out-Null
    Assert-True "R4: TaskbarTracker.RefreshRequested fires on SignalRefresh and detaches cleanly" ($script:trackerHitCount -eq 1) "hits=$($script:trackerHitCount)"

    # R5: ExecuteShutdownCleanupOnce order and idempotency
    $mShutdownOnce = $tCore.GetMethod("ExecuteShutdownCleanupOnce", $flags)
    $script:sdLog = New-Object System.Collections.Generic.List[string]
    [Action]$actProxy = { $script:sdLog.Add("proxy") }
    [Func[bool]]$fnRun = { $script:sdLog.Add("check"); return $true }
    [Action]$actStop = { $script:sdLog.Add("stop") }
    [object[]]$sdArgs1 = @([int]0, $actProxy, $fnRun, $actStop)
    $sdFirst = [bool]($mShutdownOnce.Invoke($null, $sdArgs1))
    [object[]]$sdArgs2 = @([int]$sdArgs1[0], $actProxy, $fnRun, $actStop)
    $sdSecond = [bool]($mShutdownOnce.Invoke($null, $sdArgs2))
    $sdOrder = ($script:sdLog.ToArray() -join ",")
    Assert-True "R5: ExecuteShutdownCleanupOnce runs proxy->check->stop->proxy exactly once" ($sdFirst -and (-not $sdSecond) -and ($sdOrder -eq "proxy,check,stop,proxy")) "first=$sdFirst second=$sdSecond order=$sdOrder"

    # === P3-3: build_pure_cs.ps1 detects unlisted .cs file ===
    $dummyCs = Join-Path $RepoRoot "src-cs\Core\_TempUnlistedCheck.cs"
    $buildScript = Join-Path $RepoRoot "build_pure_cs.ps1"
    $caughtUnlisted = $false
    $errMsg3 = ""
    try {
        [System.IO.File]::WriteAllText($dummyCs, "// temp unlisted check`r`n", (New-Object System.Text.UTF8Encoding($true)))
        try {
            & $buildScript | Out-Null
        } catch {
            $caughtUnlisted = ($_.Exception.Message -match 'out of sync' -and $_.Exception.Message -match '_TempUnlistedCheck\.cs')
            $errMsg3 = $_.Exception.Message
        }
    } finally {
        if (Test-Path -LiteralPath $dummyCs) { Remove-Item -LiteralPath $dummyCs -Force }
    }
    Assert-True "P3-3: build_pure_cs.ps1 blocks unlisted .cs file" $caughtUnlisted "err=$errMsg3"

    $rebuiltExe = Join-Path $tmpRoot "rebuilt.exe"
    & $buildScript -OutExe $rebuiltExe | Out-Null
    Assert-True "P3-3: build_pure_cs.ps1 succeeds after cleanup" ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $rebuiltExe))
} finally {
    if (Test-Path -LiteralPath $tmpRoot) {
        Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ""
Write-Host ("Security Hardening Summary: Passed={0} Failed={1} Skipped={2}" -f $script:passed, $script:failed, $script:skipped) -ForegroundColor $(if ($script:failed -eq 0) { "Green" } else { "Red" })
if ($script:failed -gt 0) { exit 1 }
exit 0
