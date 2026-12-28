param(
    [string]$RepoRoot = "",
    [string]$ExePath = "",
    [string]$ClashPath = "",
    [string]$GeoDir = "",
    [switch]$RequireClash
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
chcp 65001 | Out-Null

if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent $PSScriptRoot }
if (-not $ExePath) { $ExePath = Join-Path $RepoRoot "build\dekisugiwin.exe" }
$defaultYamlPath = Join-Path $RepoRoot "config\default.yaml"

if (-not (Test-Path -LiteralPath $ExePath)) { throw "Built exe not found: $ExePath" }
if (-not (Test-Path -LiteralPath $defaultYamlPath)) { throw "default.yaml not found: $defaultYamlPath" }

$hasClash = (-not [string]::IsNullOrWhiteSpace($ClashPath) -and (Test-Path -LiteralPath $ClashPath))
if ($RequireClash -and -not $hasClash) {
    throw "clash-amd64.exe not found: $ClashPath"
}

Add-Type -AssemblyName System.Windows.Forms
$asm = [System.Reflection.Assembly]::LoadFrom([System.IO.Path]::GetFullPath($ExePath))
$eng = $asm.GetType("dekisugiwin.Core.YamlMergeEngine", $true)
$portsType = $asm.GetType("dekisugiwin.Core.OverridePortsModel", $true)
$parseExType = $asm.GetType("dekisugiwin.Core.YamlParseException", $true)

$script:passed = 0
$script:failed = 0
$script:skipped = 0

function Assert-True {
    param([bool]$Cond, [string]$Name, [string]$Detail = "")
    if ($Cond) {
        $script:passed++
        Write-Host "[PASS] $Name" -ForegroundColor Green
    } else {
        $script:failed++
        Write-Host "[FAIL] $Name  $Detail" -ForegroundColor Red
    }
}

function Write-Skip {
    param([string]$Name, [string]$Reason = "clash-amd64.exe not provided")
    $script:skipped++
    Write-Host "[SKIP] $Name ($Reason)" -ForegroundColor Yellow
}

function Invoke-Assemble {
    param(
        [string]$BaseYaml,
        [string]$PortsYaml = "",
        [string]$DnsYaml = "",
        [string]$SnifferYaml = "",
        [string]$HostsYaml = "",
        [string]$RulesYaml = ""
    )
    $m6 = $eng.GetMethods() | Where-Object { $_.Name -eq "AssembleRuntimeYaml" -and $_.GetParameters().Count -eq 6 } | Select-Object -First 1
    return [string]($m6.Invoke($null, @($BaseYaml, $PortsYaml, $DnsYaml, $SnifferYaml, $HostsYaml, $RulesYaml)))
}

function Invoke-ExtractRaw {
    param([string]$BaseYaml, [string]$KeyName)
    return [string]($eng.GetMethod("ExtractTopLevelBlockRaw").Invoke($null, @($BaseYaml, $KeyName)))
}

function Invoke-Equivalent {
    param([string]$A, [string]$B)
    return [bool]($eng.GetMethod("AreYamlBlocksEquivalent").Invoke($null, @($A, $B)))
}

function Invoke-ValidatePart {
    param([string]$PartName, [string]$Content)
    $eng.GetMethod("ValidateOverridePart").Invoke($null, @($PartName, $Content)) | Out-Null
}

function Invoke-HasEffective {
    param([string]$OvYaml)
    return [bool]($eng.GetMethod("HasEffectiveOverrideContent").Invoke($null, @($OvYaml)))
}

function Invoke-ExtractPorts {
    param([string]$OvYaml)
    return $eng.GetMethod("ExtractPortsModel").Invoke($null, @($OvYaml))
}

function Invoke-ApplyPorts {
    param([string]$OvYaml, $Model)
    return [string]($eng.GetMethod("ApplyPortsModelToOverride").Invoke($null, @($OvYaml, $Model)))
}

function Invoke-TryPort {
    param([string]$Raw)
    [object[]]$callArgs = @($Raw, "", "")
    $ok = [bool]($eng.GetMethod("TryNormalizePortInput").Invoke($null, $callArgs))
    return @{ Ok = $ok; Normalized = [string]$callArgs[1]; Error = [string]$callArgs[2] }
}

function Invoke-TryCtrl {
    param([string]$Raw)
    [object[]]$callArgs = @($Raw, "", "")
    $ok = [bool]($eng.GetMethod("TryNormalizeControllerInput").Invoke($null, $callArgs))
    return @{ Ok = $ok; Normalized = [string]$callArgs[1]; Error = [string]$callArgs[2] }
}

function Invoke-SplitLegacy {
    param([string]$LegacyYaml, [string]$BaseYaml)
    [object[]]$callArgs = @($LegacyYaml, $BaseYaml, "", "", "", "", "")
    $eng.GetMethod("SplitLegacyOverrideToParts").Invoke($null, $callArgs) | Out-Null
    return @{
        Ports = [string]$callArgs[2]
        Dns = [string]$callArgs[3]
        Sniffer = [string]$callArgs[4]
        Hosts = [string]$callArgs[5]
        Rules = [string]$callArgs[6]
    }
}

function Test-ThrowsYamlParse {
    param([scriptblock]$Action, [string]$Name, [switch]$RequireLine)
    try {
        & $Action | Out-Null
        Assert-True $false $Name "Expected YamlParseException but succeeded"
    } catch {
        $inner = $_.Exception
        while ($inner.InnerException -ne $null) {
            if ($inner.GetType().FullName -eq $parseExType.FullName) { break }
            $inner = $inner.InnerException
        }
        $isYamlEx = ($inner.GetType().FullName -eq $parseExType.FullName)
        if ($RequireLine -and $isYamlEx) {
            $ln = [int]$inner.LineNumber
            Assert-True ($ln -gt 0) $Name "LineNumber=$ln msg=$($inner.Message)"
        } else {
            Assert-True $isYamlEx $Name "Got $($inner.GetType().FullName): $($inner.Message)"
        }
    }
}

$baseDefault = [System.IO.File]::ReadAllText($defaultYamlPath, [System.Text.Encoding]::UTF8)

# Case 1: ExtractTopLevelBlockRaw preserves verbatim dns/sniffer/hosts blocks
$rawDns = Invoke-ExtractRaw $baseDefault "dns"
$rawSniffer = Invoke-ExtractRaw $baseDefault "sniffer"
$rawHosts = Invoke-ExtractRaw $baseDefault "hosts"
Assert-True ($rawDns.StartsWith("dns:") -and $rawDns.Contains("listen: 0.0.0.0:1053") -and $rawDns.Contains("https://223.5.5.5/dns-query#🌐 Direct") -and $rawDns.Contains("rule-set:CN_Domain,Private_Domain")) "C1a: ExtractTopLevelBlockRaw dns verbatim"
Assert-True ($rawSniffer.StartsWith("sniffer:") -and $rawSniffer.Contains("ports: [80, 8080-8880]") -and $rawSniffer.Contains("+.io.mi.com")) "C1b: ExtractTopLevelBlockRaw sniffer verbatim"
Assert-True ($rawHosts.StartsWith("hosts:") -and $rawHosts.Contains("services.googleapis.cn: services.googleapis.com")) "C1c: ExtractTopLevelBlockRaw hosts verbatim"
Assert-True ((Invoke-ExtractRaw $baseDefault "nonexistent-key") -eq "") "C1d: ExtractTopLevelBlockRaw missing key returns empty"

# Case 2: Whole-block replacement (NO ghost fields!) for dns / sniffer / hosts
$newDns = @"
dns:
  enable: true
  enhanced-mode: redir-host
  nameserver:
    - 1.1.1.1
"@
$asmDns = Invoke-Assemble $baseDefault "" $newDns "" "" ""
$asmDnsBlock = Invoke-ExtractRaw $asmDns "dns"
Assert-True ($asmDnsBlock.Contains("enhanced-mode: redir-host") -and $asmDnsBlock.Contains("- 1.1.1.1")) "C2a: dns whole-block applies new values"
Assert-True (-not $asmDnsBlock.Contains("listen: 0.0.0.0:1053") -and -not $asmDnsBlock.Contains("myqnapcloud.com") -and -not $asmDnsBlock.Contains("nameserver-policy:") -and $asmDns.Contains("DOMAIN-SUFFIX,myqnapcloud.com,🌐 Direct")) "C2b: dns whole-block leaves zero ghost fields and preserves rules"

$newDnsBang = @"
dns!:
  enable: true
  enhanced-mode: fake-ip
  nameserver:
    - 223.5.5.5
"@
$asmDnsBang = Invoke-Assemble $baseDefault "" $newDnsBang "" "" ""
Assert-True (-not $asmDnsBang.Contains("dns!:") -and $asmDnsBang.Contains("`ndns:`n") -and -not $asmDnsBang.Contains("listen: 0.0.0.0:1053")) "C2c: dns!: stripped to dns: and replaces whole block"

$newHosts = @"
hosts:
  nas.local: 192.168.1.50
"@
$asmHosts = Invoke-Assemble $baseDefault "" "" "" $newHosts ""
Assert-True ($asmHosts.Contains("nas.local: 192.168.1.50") -and -not $asmHosts.Contains("services.googleapis.cn")) "C2d: hosts whole-block replaces and actually deletes old entries"

$newSniffer = @"
sniffer:
  enable: false
"@
$asmSniffer = Invoke-Assemble $baseDefault "" "" $newSniffer "" ""
Assert-True ($asmSniffer.Contains("sniffer:`n  enable: false") -and -not $asmSniffer.Contains("override-destination:")) "C2e: sniffer whole-block leaves zero ghost fields"

# Case 3: Rules (+rules prepend, rules+ smart insert BEFORE MATCH, simultaneous, no-MATCH fallback, bare rules replace)
$ovR1 = @"
+rules:
  - "DOMAIN-SUFFIX,prepend1.test,🌐 Direct"
  - "DOMAIN-SUFFIX,prepend2.test,🌐 Direct"
"@
$mR1 = Invoke-Assemble $baseDefault "" "" "" "" $ovR1
$iHdr = $mR1.IndexOf("`nrules:")
$iPre1 = $mR1.IndexOf("DOMAIN-SUFFIX,prepend1.test,🌐 Direct")
$iPre2 = $mR1.IndexOf("DOMAIN-SUFFIX,prepend2.test,🌐 Direct")
$iMatch1 = $mR1.IndexOf("MATCH,Final")
Assert-True ($iPre1 -gt $iHdr -and $iPre2 -gt $iPre1 -and $iMatch1 -gt $iPre2) "C3a: +rules prepends in order at top"

$ovR2 = @"
rules+:
  - "DOMAIN-SUFFIX,before-match.test,Main Proxy"
"@
$mR2 = Invoke-Assemble $baseDefault "" "" "" "" $ovR2
$iApp2 = $mR2.IndexOf("DOMAIN-SUFFIX,before-match.test,Main Proxy")
$iMatch2 = $mR2.IndexOf("MATCH,Final")
Assert-True ($iApp2 -gt 0 -and $iMatch2 -gt $iApp2) "C3b: rules+ inserts BEFORE MATCH,Final"
Assert-True ($mR2.TrimEnd().EndsWith("- MATCH,Final")) "C3c: MATCH,Final remains the very last rule"

$ovR3 = @"
+rules:
  - "DOMAIN-SUFFIX,top.test,🌐 Direct"
rules+:
  - "DOMAIN-SUFFIX,tail-before-match.test,Main Proxy"
"@
$mR3 = Invoke-Assemble $baseDefault "" "" "" "" $ovR3
$iTop3 = $mR3.IndexOf("DOMAIN-SUFFIX,top.test,🌐 Direct")
$iMid3 = $mR3.IndexOf("RULE-SET,CN_IP,🌐 Direct")
$iTail3 = $mR3.IndexOf("DOMAIN-SUFFIX,tail-before-match.test,Main Proxy")
$iMatch3 = $mR3.IndexOf("MATCH,Final")
Assert-True ($iTop3 -gt 0 -and $iMid3 -gt $iTop3 -and $iTail3 -gt $iMid3 -and $iMatch3 -gt $iTail3) "C3d: simultaneous +rules and rules+ order exact"

$noMatchBase = @"
mixed-port: 7890
rules:
  - DOMAIN-SUFFIX,alpha.test,DIRECT
"@
$mNoMatch = Invoke-Assemble $noMatchBase "" "" "" "" "rules+:`n  - `"DOMAIN-SUFFIX,beta.test,DIRECT`"`n"
Assert-True ($mNoMatch.IndexOf("beta.test") -gt $mNoMatch.IndexOf("alpha.test")) "C3e: rules+ appends at end when base has no MATCH"

$ovR4 = @"
rules:
  - "DOMAIN-SUFFIX,only.test,🌐 Direct"
  - "MATCH,Final"
"@
$mR4 = Invoke-Assemble $baseDefault "" "" "" "" $ovR4
$rTail = $mR4.Substring($mR4.IndexOf("`nrules:"))
$rCount = ([regex]::Matches($rTail, "(?m)^  - ")).Count
Assert-True ($rCount -eq 2 -and $rTail.Contains("only.test")) "C3f: bare rules: replaces entire list"

# Case 4: Anchors, all 21 commented region group refs, and LF preserved
$anchors = @("&Time", "&p", "<<: *p", "&A", "&proxy_groups", "&Filter_JP")
foreach ($a in $anchors) {
    Assert-True ($asmDns.Contains($a)) "C4 anchor preserved: $a"
}
$regions = @("JP", "TW", "HK", "US", "SG", "KR", "Others")
$prefixes = @("Main-", "Back-", "Extra-")
$commentCount = 0
foreach ($reg in $regions) {
    foreach ($pre in $prefixes) {
        if ($asmDns.Contains("# - $pre$reg")) { $commentCount++ }
    }
}
Assert-True ($commentCount -eq 21) "C4: all 21 commented region group refs preserved" "count=$commentCount"
Assert-True (-not $asmDns.Contains("`r")) "C4: LF line ending preserved from default.yaml"

# Case 5: AreYamlBlocksEquivalent (CRLF vs LF & trailing newlines)
$rawDnsCrlf = $rawDns.Replace("`n", "`r`n") + "`r`n`r`n"
Assert-True (Invoke-Equivalent $rawDns $rawDnsCrlf) "C5a: AreYamlBlocksEquivalent ignores CRLF vs LF"
Assert-True (-not (Invoke-Equivalent $rawDns $newDns)) "C5b: AreYamlBlocksEquivalent detects real edits"

# Case 6: ValidateOverridePart rejects foreign keys, +dns:, and malformed YAML
Invoke-ValidatePart "ports" "mixed-port: 7895`nsecret: `"`"`n"
Assert-True $true "C6a: ValidateOverridePart accepts valid ports"
Invoke-ValidatePart "dns" "dns:`n  enable: true`n"
Assert-True $true "C6b: ValidateOverridePart accepts valid dns:"
Invoke-ValidatePart "rules" "+rules:`n  - `"DOMAIN,a.com,DIRECT`"`nrules+:`n  - `"DOMAIN,b.com,DIRECT`"`n"
Assert-True $true "C6c: ValidateOverridePart accepts +rules and rules+"
Test-ThrowsYamlParse { Invoke-ValidatePart "ports" "dns:`n  enable: true`n" } "C6d: ports rejects dns key"
Test-ThrowsYamlParse { Invoke-ValidatePart "dns" "hosts:`n  a.local: 1.2.3.4`n" } "C6e: dns rejects hosts key"
Test-ThrowsYamlParse { Invoke-ValidatePart "dns" "+dns:`n  enable: true`n" } "C6f: dns rejects +dns modifier"
Test-ThrowsYamlParse { Invoke-ValidatePart "sniffer" "sniffer+:`n  enable: true`n" } "C6g: sniffer rejects sniffer+ modifier"
Test-ThrowsYamlParse { Invoke-ValidatePart "rules" "hosts:`n  a.local: 1.2.3.4`n" } "C6h: rules rejects hosts key"
Test-ThrowsYamlParse { Invoke-ValidatePart "dns" "dns:`n`tenable: true`n" } "C6i: tab indent rejected with line number" -RequireLine
Test-ThrowsYamlParse { Invoke-ValidatePart "hosts" "hosts:`n  a.local: `"unclosed`n" } "C6j: unclosed quote rejected with line number" -RequireLine
Test-ThrowsYamlParse { Invoke-ValidatePart "sniffer" "sniffer:`n  skip-domain: [a, b`n" } "C6k: unclosed flow list rejected with line number" -RequireLine

# Case 7: Ports model round-trip & input validation
$rPortOk = Invoke-TryPort "7899"
$rPortBad = Invoke-TryPort "99999"
$rCtrlDigits = Invoke-TryCtrl "9099"
$rCtrlHost = Invoke-TryCtrl "0.0.0.0:9099"
$rCtrlIpv6 = Invoke-TryCtrl "[::1]:9099"
$rCtrlBad = Invoke-TryCtrl "0.0.0.0:99999"
Assert-True ($rPortOk.Ok -and $rPortOk.Normalized -eq "7899") "C7: valid port 7899"
Assert-True (-not $rPortBad.Ok) "C7: port 99999 rejected"
Assert-True ($rCtrlDigits.Ok -and $rCtrlDigits.Normalized -eq "127.0.0.1:9099") "C7: controller 9099 -> 127.0.0.1:9099"
Assert-True ($rCtrlHost.Ok -and $rCtrlHost.Normalized -eq "0.0.0.0:9099") "C7: controller 0.0.0.0:9099 kept"
Assert-True ($rCtrlIpv6.Ok -and $rCtrlIpv6.Normalized -eq "[::1]:9099") "C7: controller [::1]:9099 kept"
Assert-True (-not $rCtrlBad.Ok) "C7: controller 0.0.0.0:99999 rejected"

$pm = [Activator]::CreateInstance($portsType)
$pm.MixedPort = "7899"
$pm.TProxyPort = "1537"
$pm.ExternalController = "127.0.0.1:9099"
$pm.HasSecretOverride = $true
$pm.Secret = ""
$portsYaml = Invoke-ApplyPorts "" $pm
Assert-True ($portsYaml.Contains("mixed-port: 7899") -and $portsYaml.Contains('secret: ""') -and -not $portsYaml.Contains("redir-port:")) "C7: ApplyPorts formats ports.yaml"
$pmBack = Invoke-ExtractPorts $portsYaml
Assert-True ($pmBack.MixedPort -eq "7899" -and $pmBack.TProxyPort -eq "1537" -and $pmBack.ExternalController -eq "127.0.0.1:9099" -and $pmBack.HasSecretOverride -and $pmBack.Secret -eq "") "C7: ExtractPorts round-trip matches"

# Case 8 & 9: Real clash-amd64.exe -t validation + legacy migration in isolated temp dir
$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("dekisugi_b1_test_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null
try {
    if (-not [string]::IsNullOrWhiteSpace($GeoDir) -and (Test-Path -LiteralPath $GeoDir)) {
        foreach ($f in @("geoip.metadb", "GeoSite.dat")) {
            $src = Join-Path $GeoDir $f
            if (Test-Path -LiteralPath $src) { Copy-Item -Path $src -Destination (Join-Path $tempDir $f) -Force }
        }
    }
    $rulesSrc = Join-Path $RepoRoot "config\rules"
    if (Test-Path -LiteralPath $rulesSrc) {
        Copy-Item -Path $rulesSrc -Destination (Join-Path $tempDir "rules") -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $tempDir "proxies") | Out-Null

    function Run-ClashTest {
        param([string]$FileName, [string]$YamlText)
        $path = Join-Path $tempDir $FileName
        [System.IO.File]::WriteAllText($path, $YamlText, (New-Object System.Text.UTF8Encoding($false)))
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $ClashPath
        $psi.Arguments = "-d `"$tempDir`" -f `"$path`" -t"
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        $out = $p.StandardOutput.ReadToEnd()
        $err = $p.StandardError.ReadToEnd()
        $p.WaitForExit(15000) | Out-Null
        return @{ Code = $p.ExitCode; Output = ($out + "`n" + $err).Trim() }
    }

    $c8aYaml = Invoke-Assemble $baseDefault "mixed-port: 7895`n" @"
dns:
  enable: true
  enhanced-mode: fake-ip
  listen: 0.0.0.0:1053
  nameserver:
    - 223.5.5.5
"@ @"
sniffer:
  enable: false
"@ @"
hosts:
  nas.local: 192.168.1.50
"@ ""
    if ($hasClash) {
        $tA = Run-ClashTest "case_a.yaml" $c8aYaml
        Assert-True ($tA.Code -eq 0) "C8a: clash -t enhanced + ports + whole-block dns/sniffer/hosts" "code=$($tA.Code) out=$($tA.Output)"
    } else { Write-Skip "C8a: clash -t enhanced + ports + whole-block dns/sniffer/hosts" }

    $c8bYaml = Invoke-Assemble $baseDefault "" "" "" "" @"
+rules:
  - "DOMAIN-SUFFIX,top.local,🌐 Direct"
rules+:
  - "DOMAIN-SUFFIX,before-match.local,Main Proxy"
"@
    if ($hasClash) {
        $tB = Run-ClashTest "case_b.yaml" $c8bYaml
        Assert-True ($tB.Code -eq 0) "C8b: clash -t enhanced + +rules & rules+ before MATCH" "code=$($tB.Code) out=$($tB.Output)"
    } else { Write-Skip "C8b: clash -t enhanced + +rules & rules+ before MATCH" }

    $c8cYaml = Invoke-Assemble $baseDefault "" "" "" "" @"
rules:
  - "DOMAIN-SUFFIX,only.local,🌐 Direct"
  - "MATCH,Final"
"@
    if ($hasClash) {
        $tC = Run-ClashTest "case_c.yaml" $c8cYaml
        Assert-True ($tC.Code -eq 0) "C8c: clash -t enhanced + bare rules:" "code=$($tC.Code) out=$($tC.Output)"
    } else { Write-Skip "C8c: clash -t enhanced + bare rules:" }

    $strictNativeBase = @"
mixed-port: 7890
allow-lan: false
mode: rule
external-controller: 127.0.0.1:9090
secret: ""
proxies:
  - { name: MyDirect, type: direct }
proxy-groups:
  - name: MyCustomProxy
    type: select
    proxies:
      - MyDirect
rules:
  - MATCH,MyCustomProxy
"@
    $c8dYaml = Invoke-Assemble $strictNativeBase "mixed-port: 7899`nexternal-controller: 127.0.0.1:9099`n" "" "" "" ""
    $c8eYaml = Invoke-Assemble $strictNativeBase "" "" "" "" "+rules:`n  - `"DOMAIN-SUFFIX,x.test,🌐 Direct`"`n"
    $c8fYaml = Invoke-Assemble $baseDefault "" "" "" "" "+rules:`n  - `"INVALID-RULE-TYPE,example.com,NoSuchGroup`"`n"
    if ($hasClash) {
        $tD = Run-ClashTest "case_d.yaml" $c8dYaml
        Assert-True ($tD.Code -eq 0) "C8d: clash -t native + ports.yaml only" "code=$($tD.Code) out=$($tD.Output)"
        $tE = Run-ClashTest "case_e.yaml" $c8eYaml
        Assert-True ($tE.Code -ne 0) "C8e: clash -t fails if enhanced rules leak into native" "code=$($tE.Code)"
        $tF = Run-ClashTest "case_f.yaml" $c8fYaml
        Assert-True ($tF.Code -ne 0) "C8f: clash -t rejects invalid Mihomo rule" "code=$($tF.Code)"
    } else {
        Write-Skip "C8d: clash -t native + ports.yaml only"
        Write-Skip "C8e: clash -t fails if enhanced rules leak into native"
        Write-Skip "C8f: clash -t rejects invalid Mihomo rule"
    }

    # Case 9: Legacy single-file override.yaml migration (SplitLegacyOverrideToParts)
    $legacyA = "redir-port: 7895`nsecret: `"test-secret-val`"`n"
    $spA = Invoke-SplitLegacy $legacyA $baseDefault
    Assert-True ($spA.Ports.Contains("redir-port: 7895") -and $spA.Ports.Contains('secret: "test-secret-val"')) "C9a: legacy ports+secret extracted"
    Assert-True (-not (Invoke-HasEffective $spA.Dns) -and -not (Invoke-HasEffective $spA.Sniffer) -and -not (Invoke-HasEffective $spA.Hosts) -and -not (Invoke-HasEffective $spA.Rules)) "C9a: legacy ports-only leaves block parts empty"
    if ($hasClash) {
        $t9a = Run-ClashTest "case_9a.yaml" (Invoke-Assemble $baseDefault $spA.Ports $spA.Dns $spA.Sniffer $spA.Hosts $spA.Rules)
        Assert-True ($t9a.Code -eq 0) "C9a: clash -t passes migrated ports+secret runtime" "code=$($t9a.Code) out=$($t9a.Output)"
    } else { Write-Skip "C9a: clash -t passes migrated ports+secret runtime" }

    $legacyB = @"
dns:
  +fake-ip-filter:
    - "+.legacy-test.local"
sniffer!:
  enable: false
hosts:
  legacy-nas.local: 192.168.1.99
+rules:
  - "DOMAIN-SUFFIX,legacy-top.local,🌐 Direct"
rules+:
  - "DOMAIN-SUFFIX,legacy-tail.local,Main Proxy"
"@
    $spB = Invoke-SplitLegacy $legacyB $baseDefault
    Assert-True (-not (Invoke-HasEffective $spB.Ports)) "C9b: legacy block-only leaves ports empty"
    Assert-True ($spB.Dns.Contains("enhanced-mode:") -and $spB.Dns.Contains("legacy-test.local") -and $spB.Dns.Contains("nameserver:") -and -not $spB.Dns.Contains("+fake-ip-filter:")) "C9b: deep-merge dns expanded into full Plan B1 dns block"
    Assert-True ($spB.Sniffer.TrimStart().StartsWith("sniffer:") -and -not $spB.Sniffer.Contains("sniffer!:")) "C9b: sniffer!: stripped to sniffer:"
    Assert-True ($spB.Hosts.Contains("legacy-nas.local")) "C9b: hosts extracted"
    Assert-True ($spB.Rules.Contains("+rules:") -and $spB.Rules.Contains("rules+:")) "C9b: +rules and rules+ preserved"
    if ($hasClash) {
        $t9b = Run-ClashTest "case_9b.yaml" (Invoke-Assemble $baseDefault $spB.Ports $spB.Dns $spB.Sniffer $spB.Hosts $spB.Rules)
        Assert-True ($t9b.Code -eq 0) "C9b: clash -t passes migrated deep-merge blocks runtime" "code=$($t9b.Code) out=$($t9b.Output)"
    } else { Write-Skip "C9b: clash -t passes migrated deep-merge blocks runtime" }

    $legacyC = @"
rules!:
  - "DOMAIN-SUFFIX,only-legacy.local,🌐 Direct"
  - "MATCH,Final"
"@
    $spC = Invoke-SplitLegacy $legacyC $baseDefault
    Assert-True ($spC.Rules.TrimStart().StartsWith("rules:") -and -not $spC.Rules.Contains("rules!:")) "C9c: rules!: normalized to rules:"
    if ($hasClash) {
        $t9c = Run-ClashTest "case_9c.yaml" (Invoke-Assemble $baseDefault $spC.Ports $spC.Dns $spC.Sniffer $spC.Hosts $spC.Rules)
        Assert-True ($t9c.Code -eq 0) "C9c: clash -t passes migrated rules!: runtime" "code=$($t9c.Code) out=$($t9c.Output)"
    } else { Write-Skip "C9c: clash -t passes migrated rules!: runtime" }
} finally {
    if (Test-Path -LiteralPath $tempDir) {
        Remove-Item -Path $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ""
# Case 10: DisabledOverrides CSV parsing & canonical formatting
$cle = $asm.GetType("dekisugiwin.Core.CoreLifecycleEngine", $true)
$parseCsv = $cle.GetMethod("ParseDisabledOverridesCsv")
$formatCsv = $cle.GetMethod("FormatDisabledOverridesCsv")
$parsedEmpty = $parseCsv.Invoke($null, @(""))
Assert-True ($parsedEmpty.Count -eq 0) "C10a: ParseDisabledOverridesCsv empty -> 0"
$parsedMixed = $parseCsv.Invoke($null, @("RULES, ports, invalid; dns , DNS , hosts"))
Assert-True ($parsedMixed.Count -eq 3 -and $parsedMixed.Contains("dns") -and $parsedMixed.Contains("hosts") -and $parsedMixed.Contains("rules") -and -not $parsedMixed.Contains("ports")) "C10b: ParseDisabledOverridesCsv filters ports/unknown & deduplicates"
$formatted = [string]($formatCsv.Invoke($null, @(,$parsedMixed)))
Assert-True ($formatted -eq "dns,hosts,rules") "C10c: FormatDisabledOverridesCsv canonical order"
$formattedWithJunk = [string]($formatCsv.Invoke($null, @(,[string[]]@("rules", "sniffer", "ports", "foo", "SNIFFER"))))
Assert-True ($formattedWithJunk -eq "sniffer,rules") "C10d: FormatDisabledOverridesCsv ignores ports/unknown & deduplicates"

# Case 11: YamlEditorDialog.TokenizeYamlLine syntax spans validation
$ed = $asm.GetType("dekisugiwin.UI.Dialogs.YamlEditorDialog", $true)
$tokMethod = $ed.GetMethod("TokenizeYamlLine")

function Assert-SpansValid {
    param([string]$Line, $Spans, [string]$Label)
    $prevEnd = 0
    $ok = $true
    foreach ($sp in $Spans) {
        if ($sp.Start -lt $prevEnd -or $sp.Length -le 0 -or ($sp.Start + $sp.Length) -gt $Line.Length) {
            $ok = $false
            break
        }
        $prevEnd = $sp.Start + $sp.Length
    }
    Assert-True $ok $Label "len=$($Line.Length)"
}

$ln1 = "# full comment line"
$sp1 = $tokMethod.Invoke($null, @($ln1))
Assert-SpansValid $ln1 $sp1 "C11a: comment bounds"
Assert-True ($sp1.Count -eq 1 -and $sp1[0].Kind.ToString() -eq "Comment") "C11a: full-line comment token"

$ln2 = "+rules:"
$sp2 = $tokMethod.Invoke($null, @($ln2))
Assert-SpansValid $ln2 $sp2 "C11b: +rules bounds"
Assert-True ($sp2.Count -eq 2 -and $sp2[0].Kind.ToString() -eq "OverrideKey" -and $sp2[1].Kind.ToString() -eq "Punct") "C11b: +rules highlighted as OverrideKey + Punct"

$ln3 = "rules+:"
$sp3 = $tokMethod.Invoke($null, @($ln3))
Assert-SpansValid $ln3 $sp3 "C11c: rules+ bounds"
Assert-True ($sp3.Count -eq 2 -and $sp3[0].Kind.ToString() -eq "OverrideKey" -and $sp3[1].Kind.ToString() -eq "Punct") "C11c: rules+ highlighted as OverrideKey + Punct"

$ln4 = "  enable: true # toggle"
$sp4 = $tokMethod.Invoke($null, @($ln4))
Assert-SpansValid $ln4 $sp4 "C11d: key+bool+comment bounds"
$kinds4 = ($sp4 | ForEach-Object { $_.Kind.ToString() }) -join ","
Assert-True ($kinds4 -eq "Key,Punct,BoolNull,Comment") "C11d: enable: true # toggle tokens" "got=$kinds4"

$ln5 = "  listen: 0.0.0.0:1053"
$sp5 = $tokMethod.Invoke($null, @($ln5))
Assert-SpansValid $ln5 $sp5 "C11e: ip:port bounds"
$kinds5 = ($sp5 | ForEach-Object { $_.Kind.ToString() }) -join ","
Assert-True ($kinds5 -eq "Key,Punct,Number") "C11e: listen IP:port tokens" "got=$kinds5"

$ln6 = '  - "DOMAIN-SUFFIX,top.local,🌐 Direct" # 中文注释'
$sp6 = $tokMethod.Invoke($null, @($ln6))
Assert-SpansValid $ln6 $sp6 "C11f: emoji+CN string+comment bounds"
$kinds6 = ($sp6 | ForEach-Object { $_.Kind.ToString() }) -join ","
Assert-True ($kinds6 -eq "Punct,String,Comment") "C11f: list+string+inline CN comment tokens" "got=$kinds6"

$ln7 = "vless://11111111-2222-3333-4444-555555555555@203.0.113.12:443?security=reality&sni=example.com#🇺🇸 US-Reality"
$sp7 = $tokMethod.Invoke($null, @($ln7))
Assert-SpansValid $ln7 $sp7 "C11g: URI bounds"
$hasKey7 = $false
foreach ($s in $sp7) { if ($s.Kind.ToString() -eq "Key") { $hasKey7 = $true; break } }
Assert-True ($sp7.Count -ge 4 -and $sp7[0].Kind.ToString() -eq "OverrideKey" -and $hasKey7 -and $sp7[$sp7.Count - 1].Kind.ToString() -eq "String") "C11g: URI scheme/key/fragment tokens" "count=$($sp7.Count) first=$($sp7[0].Kind) last=$($sp7[$sp7.Count - 1].Kind)"

# Case 12: CustomNodeParser multi-protocol parsing unit tests (100% synthetic RFC 5737 fixtures)
$cnp = $asm.GetType("dekisugiwin.Core.CustomNodeParser", $true)
function Invoke-ParseImport {
    param([string]$InputText, [bool]$DefaultRelay = $true, [string[]]$Existing = @())
    $outList = $null
    $outErr = ""
    [object[]]$callArgs = @($InputText, $DefaultRelay, [string[]]$Existing, $outList, $outErr)
    $ok = [bool]($cnp.GetMethod("ParseImportText").Invoke($null, $callArgs))
    return @{ Ok = $ok; Entries = $callArgs[3]; Error = [string]$callArgs[4] }
}
function Invoke-SerializeNodes {
    param($Entries)
    return [string]($cnp.GetMethod("SerializeNodesYamlFile").Invoke($null, @(,$Entries)))
}
function Invoke-Assemble7 {
    param([string]$BaseYaml, [string]$NodesYaml)
    $m7 = $eng.GetMethods() | Where-Object { $_.Name -eq "AssembleRuntimeYaml" -and $_.GetParameters().Count -eq 7 } | Select-Object -First 1
    return [string]($m7.Invoke($null, @($BaseYaml, "", "", "", "", "", $NodesYaml)))
}

$b64Ss = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes("aes-256-gcm:test-pass-123"))
$vmessJson = '{"v":"2","ps":"VMess-Test","add":"203.0.113.30","port":"443","id":"11111111-2222-3333-4444-555555555555","aid":"0","scy":"auto","net":"ws","host":"example.com","path":"/ws","tls":"tls","sni":"example.com"}'
$b64Vmess = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($vmessJson))
$b64Ss2022Key = [Convert]::ToBase64String((New-Object byte[] 16))
$b64Ss2022User = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes("2022-blake3-aes-128-gcm:$b64Ss2022Key"))

$dummyPbk = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
$dummySid = "0123456789abcdef"

$uriBatch = @(
    "ss://$b64Ss@203.0.113.10:8388#SS-Classic",
    "ss://$b64Ss2022User@203.0.113.11:9998#SS-2022",
    "vless://11111111-2222-3333-4444-555555555555@203.0.113.12:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=example.com&fp=chrome&pbk=$dummyPbk&sid=$dummySid&type=tcp#VLESS-Real",
    "vmess://$b64Vmess",
    "trojan://trojan-pwd@203.0.113.13:443?sni=example.com&fp=chrome#Trojan-Test",
    "hy2://hy2-pwd@203.0.113.14:443?sni=example.com&insecure=1&obfs=salamander&obfs-password=obfspwd#Hy2-Test",
    "tuic://11111111-2222-3333-4444-555555555555:tuicpwd@203.0.113.15:443?sni=example.com&alpn=h3&congestion_control=bbr&udp_relay_mode=native#TUIC-Test",
    "anytls://anytlspwd@203.0.113.16:443?sni=example.com&insecure=1#AnyTLS-Test",
    "socks5://user1:pass1@203.0.113.17:1080#SOCKS5-Uri",
    "203.0.113.18:1081:resuser:respass#SOCKS5-Raw",
    "https://httpuser:httppass@203.0.113.19:8443#HTTPS-Test"
) -join "`n"

$pRes = Invoke-ParseImport $uriBatch $false @()
Assert-True $pRes.Ok "C12a: ParseImportText accepts all 11 protocol URIs" $pRes.Error
Assert-True ($pRes.Entries.Count -eq 11) "C12a: parsed exact count 11" "got=$($pRes.Entries.Count)"

$yamlImport = @"
- name: YAML-SS
  type: ss
  server: 203.0.113.20
  port: 9001
  cipher: aes-256-gcm
  password: "yaml-password"
  udp: true
- name: YAML-SS
  type: socks5
  server: 203.0.113.21
  port: 1080
"@
$pYaml = Invoke-ParseImport $yamlImport $true @("SS-Classic")
Assert-True ($pYaml.Ok -and $pYaml.Entries.Count -eq 2) "C12b: ParseImportText parses multi-node YAML" $pYaml.Error
Assert-True ($pYaml.Entries[0].Name -eq "YAML-SS" -and $pYaml.Entries[1].Name -eq "YAML-SS-2") "C12b: duplicate names auto-suffixed" "$($pYaml.Entries[0].Name), $($pYaml.Entries[1].Name)"
Assert-True ($pYaml.Entries[0].UseChainRelay -and $pYaml.Entries[1].UseChainRelay) "C12b: defaultChainRelay applied"

$vlessSciSid = "vless://11111111-2222-3333-4444-555555555555@203.0.113.12:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=example.com&fp=chrome&pbk=$dummyPbk&sid=1234e567&type=tcp#VLESS-SciSid"
$pSci = Invoke-ParseImport $vlessSciSid $false @()
Assert-True ($pSci.Ok -and $pSci.Entries.Count -eq 1) "C12c: ParseImportText parses VLESS scientific short-id" $pSci.Error
$sciYaml = Invoke-SerializeNodes $pSci.Entries
Assert-True ($sciYaml.Contains('short-id: "1234e567"')) "C12c: short-id 1234e567 double-quoted to prevent YAML float trap" $sciYaml

$fencedYaml = "``````yaml`n`t  - name: Fenced-SS`n`t    type: ss`n`t    server: 203.0.113.30`n`t    port: 8388`n`t    cipher: aes-256-gcm`n`t    password: `"pwd123`"`n``````"
$pFenced = Invoke-ParseImport $fencedYaml $false @()
Assert-True ($pFenced.Ok -and $pFenced.Entries.Count -eq 1 -and $pFenced.Entries[0].Name -eq "Fenced-SS") "C12d: fenced + indented + tab YAML parses cleanly" $pFenced.Error

$dragYaml = "- name: Drag-1`n    type: vless`n    server: 203.0.113.12`n    port: 443`n    uuid: 11111111-2222-3333-4444-555555555555`n    network: tcp`n    tls: true`n    udp: true`n    flow: xtls-rprx-vision`n    packet-encoding: xudp`n    servername: example.com`n    client-fingerprint: chrome`n    reality-opts:`n      public-key: $dummyPbk`n      short-id: 1234e567`n  - name: Drag-2`n    type: ss`n    server: 203.0.113.10`n    port: 9998`n    cipher: aes-256-gcm`n    password: `"drag-pwd`""
$pDrag = Invoke-ParseImport $dragYaml $false @()
Assert-True ($pDrag.Ok -and $pDrag.Entries.Count -eq 2 -and $pDrag.Entries[0].RawYaml.Contains('short-id: "1234e567"')) "C12e: drag-selected 2-node YAML missing line-1 indent auto-aligns" $pDrag.Error

$typeFirstYaml = "type: shadowsocks`nserver: 203.0.113.31`nport: 8388`ncipher: aes-256-gcm`npassword: `"pwd`""
$flowMapYaml = "{ name: Flow-Hy2, type: hy2, server: 203.0.113.32, port: 443, password: `"pwd`" }"
$pTypeFirst = Invoke-ParseImport $typeFirstYaml $false @()
$pFlow = Invoke-ParseImport $flowMapYaml $false @()
Assert-True ($pTypeFirst.Ok -and $pTypeFirst.Entries.Count -eq 1 -and $pTypeFirst.Entries[0].Type -eq "ss" -and $pTypeFirst.Entries[0].Name -eq "SS-203.0.113.31:8388") "C12f: type-first nameless shadowsocks alias normalized" $pTypeFirst.Error
Assert-True ($pFlow.Ok -and $pFlow.Entries.Count -eq 1 -and $pFlow.Entries[0].Type -eq "hysteria2" -and $pFlow.Entries[0].Name -eq "Flow-Hy2") "C12f: dashless flow-map hy2 alias normalized" $pFlow.Error

# Case 13: Full AssembleRuntimeYaml + real clash-amd64.exe -t tests for custom nodes & Chain-Relay
$tempDir2 = Join-Path ([System.IO.Path]::GetTempPath()) ("dekisugi_nodes_test_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force -Path $tempDir2 | Out-Null
try {
    if (-not [string]::IsNullOrWhiteSpace($GeoDir) -and (Test-Path -LiteralPath $GeoDir)) {
        foreach ($f in @("geoip.metadb", "GeoSite.dat")) {
            $src = Join-Path $GeoDir $f
            if (Test-Path -LiteralPath $src) { Copy-Item -Path $src -Destination (Join-Path $tempDir2 $f) -Force }
        }
    }
    $rulesSrc = Join-Path $RepoRoot "config\rules"
    if (Test-Path -LiteralPath $rulesSrc) { Copy-Item -Path $rulesSrc -Destination (Join-Path $tempDir2 "rules") -Recurse -Force }
    New-Item -ItemType Directory -Force -Path (Join-Path $tempDir2 "proxies") | Out-Null

    function Run-ClashTest2 {
        param([string]$FileName, [string]$YamlText)
        $path = Join-Path $tempDir2 $FileName
        [System.IO.File]::WriteAllText($path, $YamlText, (New-Object System.Text.UTF8Encoding($false)))
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $ClashPath
        $psi.Arguments = "-d `"$tempDir2`" -f `"$path`" -t"
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        $out = $p.StandardOutput.ReadToEnd()
        $err = $p.StandardError.ReadToEnd()
        $p.WaitForExit(15000) | Out-Null
        return @{ Code = $p.ExitCode; Output = ($out + "`n" + $err).Trim() }
    }

    $relayNodesYaml = @"
proxies:
  - name: "🇺🇸 Test-Relay"
    type: ss
    server: 203.0.113.10
    port: 9998
    cipher: aes-256-gcm
    password: "test-password"
    udp: true
    dialer-proxy: Chain-Relay
  - name: "🇯🇵 Test-Entry"
    type: vless
    server: 203.0.113.10
    port: 443
    uuid: 11111111-2222-3333-4444-555555555555
    network: tcp
    tls: true
    udp: true
    flow: xtls-rprx-vision
    packet-encoding: xudp
    servername: example.com
    client-fingerprint: chrome
    reality-opts:
      public-key: $dummyPbk
      short-id: $dummySid
    x-dekisugi-relay-entry: true
  - name: "🇺🇸 Test-Direct"
    type: ss
    server: 203.0.113.15
    port: 8388
    cipher: aes-256-gcm
    password: "test-direct-password"
    udp: true
"@
    $asm13a = Invoke-Assemble7 $baseDefault $relayNodesYaml
    Assert-True ($asm13a.Contains("&proxy_groups") -and $asm13a.Contains("<<: *A_Select") -and $asm13a.Contains("- name: Chain-Relay")) "C13a: preserves anchors and creates Chain-Relay"
    $crMatchA = [regex]::Match($asm13a, '(?s)- name: Chain-Relay.*?(?=\r?\n  - name: )')
    Assert-True ($crMatchA.Success -and -not $crMatchA.Value.Contains("Main-HK")) "C13a: hidden Main-HK excluded from Chain-Relay on 0/1-sub base"
    Assert-True ($crMatchA.Success -and $crMatchA.Value.Contains("Test-Entry") -and -not $crMatchA.Value.Contains("Test-Direct") -and -not $crMatchA.Value.Contains("Test-Relay")) "C13a: Chain-Relay includes RelayEntry only, excludes Direct and RelayExit"
    Assert-True (-not $asm13a.Contains("x-dekisugi-relay-entry") -and -not $asm13a.Contains("x-dekisugi-disabled")) "C13a: runtime.yaml strips all internal metadata keys"
    if ($hasClash) {
        $t13a = Run-ClashTest2 "case_13a.yaml" $asm13a
        Assert-True ($t13a.Code -eq 0) "C13a: clash -t passes relay+entry+direct nodes" "code=$($t13a.Code) out=$($t13a.Output)"
        $asm13sci = Invoke-Assemble7 $baseDefault $sciYaml
        $t13sci = Run-ClashTest2 "case_13_scisid.yaml" $asm13sci
        Assert-True ($t13sci.Code -eq 0) "C13e: clash -t passes quoted scientific short-id VLESS node" "code=$($t13sci.Code) out=$($t13sci.Output)"
    } else {
        Write-Skip "C13a: clash -t passes relay+entry+direct nodes"
        Write-Skip "C13e: clash -t passes quoted scientific short-id VLESS node"
    }

    $directOnlyYaml = @"
proxies:
  - name: Solo-Node
    type: socks5
    server: 203.0.113.20
    port: 1080
    udp: true
"@
    $asm13b = Invoke-Assemble7 $baseDefault $directOnlyYaml
    Assert-True (-not $asm13b.Contains("- name: Chain-Relay")) "C13b: no Chain-Relay when relay OFF"
    if ($hasClash) {
        $t13b = Run-ClashTest2 "case_13b.yaml" $asm13b
        Assert-True ($t13b.Code -eq 0) "C13b: clash -t passes direct-only node" "code=$($t13b.Code) out=$($t13b.Output)"
    } else { Write-Skip "C13b: clash -t passes direct-only node" }

    $all11Yaml = Invoke-SerializeNodes $pRes.Entries
    $asm13c = Invoke-Assemble7 $baseDefault $all11Yaml
    if ($hasClash) {
        $t13c = Run-ClashTest2 "case_13c.yaml" $asm13c
        Assert-True ($t13c.Code -eq 0) "C13c: clash -t passes all 11 parsed protocols" "code=$($t13c.Code) out=$($t13c.Output)"
    } else { Write-Skip "C13c: clash -t passes all 11 parsed protocols" }

    $twoSubBase = $baseDefault
    $relayRegions = @("HK", "JP", "SG", "US", "TW", "KR", "Others")
    foreach ($rg in $relayRegions) {
        $twoSubBase = $twoSubBase -replace "(?m)^(  - name: (?:Main|Back)-$rg\r?\n)    hidden: true\r?\n", '$1'
    }
    $asm13d = Invoke-Assemble7 $twoSubBase $relayNodesYaml
    $crMatch = [regex]::Match($asm13d, '(?s)- name: Chain-Relay.*?(?=\r?\n  - name: )')
    $allIncluded = $crMatch.Success
    $orderOk = $crMatch.Success
    $extraExcluded = $crMatch.Success
    $prevPos = -1
    foreach ($rg in $relayRegions) {
        $mName = "Main-$rg"
        $bName = "Back-$rg"
        $eName = "Extra-$rg"
        if (-not $crMatch.Value.Contains($mName) -or -not $crMatch.Value.Contains($bName)) { $allIncluded = $false }
        if ($crMatch.Value.Contains($eName)) { $extraExcluded = $false }
        $pM = $crMatch.Value.IndexOf("- $mName")
        $pB = $crMatch.Value.IndexOf("- $bName")
        if ($pM -le $prevPos -or $pB -le $pM) { $orderOk = $false }
        $prevPos = $pB
    }
    Assert-True ($allIncluded -and $orderOk -and $extraExcluded) "C13d: 2-sub Chain-Relay includes all 7 regions Main/Back in order and excludes Extra" "inc=$allIncluded ord=$orderOk noExtra=$extraExcluded"
    if ($hasClash) {
        $t13d = Run-ClashTest2 "case_13d.yaml" $asm13d
        Assert-True ($t13d.Code -eq 0) "C13d: clash -t passes 2-sub Chain-Relay" "code=$($t13d.Code) out=$($t13d.Output)"
    } else { Write-Skip "C13d: clash -t passes 2-sub Chain-Relay" }

    $entryType = $asm.GetType("dekisugiwin.Core.CustomNodeEntry", $true)
    $listType = [System.Collections.Generic.List`1].MakeGenericType($entryType)
    $combinedList = [Activator]::CreateInstance($listType)
    foreach ($lst in @($pFenced.Entries, $pDrag.Entries, $pTypeFirst.Entries, $pFlow.Entries)) {
        foreach ($ent in $lst) { $combinedList.Add($ent) }
    }
    $combinedYaml = Invoke-SerializeNodes $combinedList
    $asm13f = Invoke-Assemble7 $baseDefault $combinedYaml
    if ($hasClash) {
        $t13f = Run-ClashTest2 "case_13f.yaml" $asm13f
        Assert-True ($t13f.Code -eq 0) "C13f: clash -t passes fenced/drag-aligned/alias-normalized YAML nodes" "code=$($t13f.Code) out=$($t13f.Output)"
    } else { Write-Skip "C13f: clash -t passes fenced/drag-aligned/alias-normalized YAML nodes" }
} finally {
    if (Test-Path -LiteralPath $tempDir2) {
        Remove-Item -Path $tempDir2 -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Case 14: Security & robustness hardening unit tests (C14a/b/c)
$updSvc = $asm.GetType("dekisugiwin.Core.UpdateService", $true)
$verifySha = $updSvc.GetMethod("VerifyFileSha256")
$shaTestFile = [string](Join-Path ([System.IO.Path]::GetTempPath()) ("dekisugi_sha_" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".bin"))
try {
    [System.IO.File]::WriteAllText($shaTestFile, "dekisugiwin-sha-test", (New-Object System.Text.UTF8Encoding($false)))
    $realSha = [string]((Get-FileHash $shaTestFile -Algorithm SHA256).Hash)
    $rEmpty = [bool]($verifySha.Invoke($null, @([string]$shaTestFile, "")))
    $rSpace = [bool]($verifySha.Invoke($null, @([string]$shaTestFile, "   ")))
    $rBadHex = [bool]($verifySha.Invoke($null, @([string]$shaTestFile, "zzzz")))
    $rWrong = [bool]($verifySha.Invoke($null, @([string]$shaTestFile, ("0" * 64))))
    $rMatch = [bool]($verifySha.Invoke($null, @([string]$shaTestFile, [string]$realSha.ToLowerInvariant())))
    Assert-True (-not $rEmpty -and -not $rSpace -and -not $rBadHex -and -not $rWrong -and $rMatch) "C14a: VerifyFileSha256 is fail-closed and accepts matching 64-hex hash"
} finally {
    if (Test-Path -LiteralPath $shaTestFile) { Remove-Item -LiteralPath $shaTestFile -Force -ErrorAction SilentlyContinue }
}

$isLocalProxy = $cle.GetMethod("IsLocalOrInvalidProxyServer")
$loc1 = [bool]($isLocalProxy.Invoke($null, @("127.0.0.1:7890")))
$loc2 = [bool]($isLocalProxy.Invoke($null, @("localhost:7890")))
$loc3 = [bool]($isLocalProxy.Invoke($null, @("[::1]:7890")))
$loc4 = [bool]($isLocalProxy.Invoke($null, @("0.0.0.0:7890")))
$loc5 = [bool]($isLocalProxy.Invoke($null, @("http=127.0.0.1:7890;https=127.0.0.1:7890")))
$ext1 = [bool]($isLocalProxy.Invoke($null, @("10.0.0.5:8080")))
$ext2 = [bool]($isLocalProxy.Invoke($null, @("proxy.corp.local:8080")))
$ext3 = [bool]($isLocalProxy.Invoke($null, @("http=10.1.2.3:8080;https=10.1.2.3:8080")))
Assert-True ($loc1 -and $loc2 -and $loc3 -and $loc4 -and $loc5 -and -not $ext1 -and -not $ext2 -and -not $ext3) "C14b: IsLocalOrInvalidProxyServer distinguishes 127.0.0.1/localhost/[::1]/0.0.0.0 from external enterprise proxies"

$apiHelper = $asm.GetType("dekisugiwin.Core.CoreApiHelper", $true)
$parseMode = $apiHelper.GetMethod("ParseModeFromConfigsJson")
$m1 = [string]($parseMode.Invoke($null, @('{"port":7890,"mode":"rule"}')))
$m2 = [string]($parseMode.Invoke($null, @('{"port": 7890, "mode": "global"}')))
Assert-True ($m1 -eq "rule" -and $m2 -eq "global") "C14c: ParseModeFromConfigsJson handles compact and spaced JSON" "m1=$m1 m2=$m2"

# Case 15: YAML edge-syntax regression tests (quoted colon/hash/escape, block scalar, alias merge)
$edgeHosts = @"
hosts:
  "edge.local": "192.0.2.10" # trailing comment after quoted value
  "esc.local": 'foo:bar#baz'
"@
$edgeDns = @"
dns:
  enable: true
  enhanced-mode: fake-ip
  listen: 0.0.0.0:1053
  fake-ip-filter:
    - "+.edge:test.local" # keep colon
    - 'a#b.local'
  nameserver:
    - "https://223.5.5.5/dns-query#🌐 Direct"
"@
$asmEdge1 = Invoke-Assemble $baseDefault "" $edgeDns "" $edgeHosts ""
Assert-True ($asmEdge1.Contains('"esc.local": ''foo:bar#baz''') -and $asmEdge1.Contains('"+.edge:test.local"') -and $asmEdge1.Contains('''a#b.local''')) "C15a: quoted colon, hash, and trailing comments preserved verbatim"
Assert-True ($asmEdge1.Contains('"edge.local": "192.0.2.10"') -and $asmEdge1.Contains('https://223.5.5.5/dns-query#🌐 Direct')) "C15a: quoted IP and DNS fragment URL preserved"

$blockScalarBase = @"
mixed-port: 7890
x-note: &BaseNote |
  line1: keep
  line2 # not a comment
x-folded: >
  hello
  world
p_tmpl: &p_base
  type: direct
  udp: true
proxies:
  - name: BaseDirect
    <<: *p_base
proxy-groups:
  - name: Main Proxy
    type: select
    proxies:
      - BaseDirect
rules:
  - MATCH,Main Proxy
"@
$asmEdge2 = Invoke-Assemble $blockScalarBase "mixed-port: 7895`n" $edgeDns "sniffer:`n  enable: false`n" $edgeHosts "+rules:`n  - `"DOMAIN,pre.local,BaseDirect`"`n"
$edge2Ok = ($asmEdge2.Contains("x-note: &BaseNote |") -and
            $asmEdge2.Contains("  line2 # not a comment") -and
            $asmEdge2.Contains("x-folded: >") -and
            $asmEdge2.Contains("&p_base") -and
            $asmEdge2.Contains("<<: *p_base"))
Assert-True $edge2Ok "C15b: block scalars (| and >) and YAML anchors preserved intact"

if ($hasClash) {
    $tempDir3 = Join-Path ([System.IO.Path]::GetTempPath()) ("dekisugi_edge_test_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
    New-Item -ItemType Directory -Force -Path $tempDir3 | Out-Null
    try {
        $edgePath = Join-Path $tempDir3 "edge_alias.yaml"
        $edgeAliasClean = $blockScalarBase.Replace("x-note: &BaseNote |", "x-note: |").Replace("x-folded: >", "x-folded: >")
        $edgeAliasMerged = Invoke-Assemble $edgeAliasClean "mixed-port: 7895`n" @"
dns:
  enable: true
  enhanced-mode: fake-ip
  nameserver:
    - 223.5.5.5
"@ "sniffer:`n  enable: false`n" @"
hosts:
  "edge.local": "192.0.2.10"
"@ "+rules:`n  - `"DOMAIN,pre.local,BaseDirect`"`n"
        [System.IO.File]::WriteAllText($edgePath, $edgeAliasMerged, (New-Object System.Text.UTF8Encoding($false)))
        $psi3 = New-Object System.Diagnostics.ProcessStartInfo
        $psi3.FileName = $ClashPath
        $psi3.Arguments = "-d `"$tempDir3`" -f `"$edgePath`" -t"
        $psi3.UseShellExecute = $false
        $psi3.CreateNoWindow = $true
        $psi3.RedirectStandardOutput = $true
        $psi3.RedirectStandardError = $true
        $p3 = [System.Diagnostics.Process]::Start($psi3)
        $out3 = $p3.StandardOutput.ReadToEnd()
        $err3 = $p3.StandardError.ReadToEnd()
        $p3.WaitForExit(15000) | Out-Null
        Assert-True ($p3.ExitCode -eq 0) "C15c: clash -t validates alias (<<: *p_base) + block scalars + all 5 overrides" "code=$($p3.ExitCode) out=$out3 err=$err3"
    } finally {
        if (Test-Path -LiteralPath $tempDir3) { Remove-Item -LiteralPath $tempDir3 -Recurse -Force -ErrorAction SilentlyContinue }
    }
} else {
    Write-Skip "C15c: clash -t validates alias (<<: *p_base) + block scalars + all 5 overrides"
}

Write-Host ""
Write-Host "Overrides & Nodes Summary: Passed=$script:passed Failed=$script:failed Skipped=$script:skipped" -ForegroundColor $(if ($script:failed -eq 0) { "Green" } else { "Red" })
if ($script:failed -ne 0) { exit 1 }
exit 0
