using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Xml;
using System.Diagnostics;
using Microsoft.Win32;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Collections.Generic;
using dekisugiwin.Common;
using dekisugiwin.UI.Controls;

// Modular config overrides, runtime YAML assembly, port/secret parsing, and multi-subscription management.
namespace dekisugiwin.Core
{
    public static partial class CoreLifecycleEngine
    {
    public static string GetActiveBaseConfigPath() {
        return string.Equals(GetRunMode(), "native", StringComparison.OrdinalIgnoreCase)
            ? NativeConfigPath
            : ConfigPath;
    }

    private static bool IsNativeConfigPath(string path) {
        return !string.IsNullOrEmpty(path)
            && string.Equals(path, NativeConfigPath, StringComparison.OrdinalIgnoreCase);
    }

    public static string GetOverridePartPath(string partName) {
        return Path.Combine(OverridesDir, (partName ?? "").Trim().ToLowerInvariant() + ".yaml");
    }

    public static void EnsureLegacyOverrideMigrated() {
        try {
            if (!File.Exists(LegacyOverridePath)) return;
        } catch {
            return;
        }

        lock (_legacyMigrateLock) {
            try {
                if (!File.Exists(LegacyOverridePath)) return;

                string legacyRaw = YamlMergeEngine.StripBom(File.ReadAllText(LegacyOverridePath, Encoding.UTF8));
                if (!YamlMergeEngine.HasEffectiveOverrideContent(legacyRaw)) {
                    try { File.Delete(LegacyOverridePath); } catch {}
                    return;
                }

                string baseRaw = "";
                if (File.Exists(ConfigPath)) {
                    baseRaw = File.ReadAllText(ConfigPath, Encoding.UTF8);
                } else if (File.Exists(NativeConfigPath)) {
                    baseRaw = File.ReadAllText(NativeConfigPath, Encoding.UTF8);
                }

                string portsYaml;
                string dnsYaml;
                string snifferYaml;
                string hostsYaml;
                string rulesYaml;
                YamlMergeEngine.SplitLegacyOverrideToParts(
                    legacyRaw,
                    baseRaw,
                    out portsYaml,
                    out dnsYaml,
                    out snifferYaml,
                    out hostsYaml,
                    out rulesYaml);

                string[] names = new string[] { "ports", "dns", "sniffer", "hosts", "rules" };
                string[] contents = new string[] { portsYaml, dnsYaml, snifferYaml, hostsYaml, rulesYaml };
                bool wrotePorts = false;

                for (int i = 0; i < names.Length; i++) {
                    string partName = names[i];
                    string partContent = contents[i];
                    if (!YamlMergeEngine.HasEffectiveOverrideContent(partContent)) continue;

                    string dest = GetOverridePartPath(partName);
                    if (File.Exists(dest)) continue;

                    string nl = YamlMergeEngine.DetectLineEnding(partContent);
                    WriteTextAtomicUtf8NoBom(dest, partContent.TrimEnd('\r', '\n') + nl);
                    if (string.Equals(partName, "ports", StringComparison.Ordinal)) {
                        wrotePorts = true;
                    }
                }

                if (wrotePorts) {
                    InvalidateSecretCache();
                }

                try { File.Delete(LegacyOverridePath); } catch {}
            } catch (Exception ex) {
                AppLogger.Error("EnsureLegacyOverrideMigrated", ex);
                try {
                    string backupPath = LegacyOverridePath + ".legacy_error";
                    File.Copy(LegacyOverridePath, backupPath, true);
                    File.Delete(LegacyOverridePath);
                } catch {}
            }
        }
    }

    public static string ReadOverridePartText(string partName) {
        try {
            EnsureLegacyOverrideMigrated();
            string p = GetOverridePartPath(partName);
            if (File.Exists(p)) {
                return YamlMergeEngine.StripBom(File.ReadAllText(p, Encoding.UTF8));
            }
        } catch {}
        return "";
    }

    public static bool HasOverridePart(string partName) {
        return YamlMergeEngine.HasEffectiveOverrideContent(ReadOverridePartText(partName));
    }

    private static readonly string[] BlockOverrideParts = new string[] { "dns", "sniffer", "hosts", "rules" };

    private static bool IsBlockOverridePart(string partName) {
        string norm = (partName ?? "").Trim().ToLowerInvariant();
        return norm == "dns" || norm == "sniffer" || norm == "hosts" || norm == "rules";
    }

    public static HashSet<string> ParseDisabledOverridesCsv(string csv) {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(csv)) return result;
        string[] tokens = csv.Split(new char[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++) {
            string t = tokens[i].Trim().ToLowerInvariant();
            if (IsBlockOverridePart(t)) {
                result.Add(t);
            }
        }
        return result;
    }

    public static string FormatDisabledOverridesCsv(IEnumerable<string> disabledParts) {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (disabledParts != null) {
            foreach (string p in disabledParts) {
                string norm = (p ?? "").Trim().ToLowerInvariant();
                if (IsBlockOverridePart(norm)) set.Add(norm);
            }
        }
        var ordered = new List<string>();
        for (int i = 0; i < BlockOverrideParts.Length; i++) {
            if (set.Contains(BlockOverrideParts[i])) {
                ordered.Add(BlockOverrideParts[i]);
            }
        }
        return string.Join(",", ordered.ToArray());
    }

    private static HashSet<string> GetDisabledOverrideParts() {
        lock (SettingsXmlLock) {
            try {
                if (File.Exists(SettingsPath)) {
                    var doc = CreateSafeXmlDocument();
                    doc.Load(SettingsPath);
                    var node = (doc.DocumentElement != null) ? doc.DocumentElement.SelectSingleNode("DisabledOverrides") : null;
                    if (node != null && !string.IsNullOrEmpty(node.InnerText)) {
                        return ParseDisabledOverridesCsv(node.InnerText);
                    }
                }
            } catch {}
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveDisabledOverrideParts(HashSet<string> disabledSet) {
        lock (SettingsXmlLock) {
            try {
                EnsureSettingsXml();
                var doc = CreateSafeXmlDocument();
                doc.Load(SettingsPath);
                var root = doc.DocumentElement;
                if (root != null) {
                    var node = root.SelectSingleNode("DisabledOverrides");
                    if (node == null) {
                        node = doc.CreateElement("DisabledOverrides");
                        root.AppendChild(node);
                    }
                    node.InnerText = FormatDisabledOverridesCsv(disabledSet);
                    doc.Save(SettingsPath);
                }
            } catch (Exception ex) {
                AppLogger.Error("SaveDisabledOverrideParts", ex);
            }
        }
    }

    public static bool IsOverridePartDisabled(string partName) {
        string norm = (partName ?? "").Trim().ToLowerInvariant();
        if (!IsBlockOverridePart(norm)) return false;
        return GetDisabledOverrideParts().Contains(norm);
    }

    public static bool IsOverridePartEnabled(string partName) {
        string norm = (partName ?? "").Trim().ToLowerInvariant();
        if (!IsBlockOverridePart(norm)) return HasOverridePart(norm);
        return HasOverridePart(norm) && !IsOverridePartDisabled(norm);
    }

    public static string ReadActiveOverridePartText(string partName) {
        return IsOverridePartEnabled(partName) ? ReadOverridePartText(partName) : "";
    }

    public static bool HasAnyBlockOverrides() {
        return IsOverridePartEnabled("dns")
            || IsOverridePartEnabled("sniffer")
            || IsOverridePartEnabled("hosts")
            || IsOverridePartEnabled("rules");
    }

    public static void GetCustomNodesSummary(out int totalCount, out int relayCount) {
        totalCount = 0;
        relayCount = 0;
        try {
            string nodesYaml = ReadOverridePartText("nodes");
            List<CustomNodeEntry> list = CustomNodeParser.ParseNodesYamlFile(nodesYaml);
            for (int i = 0; i < list.Count; i++) {
                if (!list[i].Enabled) continue;
                totalCount++;
                if (list[i].UseChainRelay) relayCount++;
            }
        } catch {}
    }

    public static bool HasActiveOverrides() {
        try {
            bool isNative = string.Equals(GetRunMode(), "native", StringComparison.OrdinalIgnoreCase);
            return isNative
                ? HasOverridePart("ports")
                : (HasOverridePart("ports") || HasAnyBlockOverrides() || HasOverridePart("nodes"));
        } catch {
            return false;
        }
    }

    public static string GetEffectiveReadableConfigPath() {
        try {
            if (HasActiveOverrides() && File.Exists(RuntimeConfigPath)) {
                return RuntimeConfigPath;
            }
        } catch {}
        return GetActiveBaseConfigPath();
    }

    public static void InvalidateSecretCache() {
        lock (_secretCacheLock) {
            _cachedSecretPath = "";
            _cachedSecretTicks = -1;
            _cachedSecretLength = -1;
            _cachedSecretValue = "";
        }
    }

    public static int ExtractTopLevelIntScalar(string rawYaml, string keyName) {
        string rawVal;
        if (TryGetTopLevelScalarRawValue(rawYaml, keyName, out rawVal)) {
            string parsed = ParseYamlScalar(rawVal);
            int val;
            if (int.TryParse(parsed, out val)) return val;
        }
        return -1;
    }

    private static void WriteTextAtomicUtf8NoBom(string targetPath, string content) {
        string dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) {
            Directory.CreateDirectory(dir);
        }
        string tmpPath = targetPath + ".tmp";
        File.WriteAllText(tmpPath, content ?? "", new UTF8Encoding(false));
        if (File.Exists(targetPath)) {
            try {
                File.Replace(tmpPath, targetPath, null);
                return;
            } catch {
                File.Copy(tmpPath, targetPath, true);
                try { File.Delete(tmpPath); } catch {}
                return;
            }
        }
        File.Move(tmpPath, targetPath);
    }

    private static bool BuildRuntimeFromParts(
        string baseCfgPath,
        string portsYaml,
        string dnsYaml,
        string snifferYaml,
        string hostsYaml,
        string rulesYaml,
        string nodesYaml,
        out string mergedYaml,
        out string error,
        out bool hasEffectiveForBase)
    {
        mergedYaml = "";
        error = "";
        hasEffectiveForBase = false;
        try {
            if (string.IsNullOrEmpty(baseCfgPath) || !File.Exists(baseCfgPath)) {
                error = "未找到基础配置文件：\nBase configuration file not found:\n" + (baseCfgPath ?? "");
                return false;
            }
            string baseRaw = File.ReadAllText(baseCfgPath, Encoding.UTF8);
            bool isNative = IsNativeConfigPath(baseCfgPath);
            string effDns = isNative ? "" : dnsYaml;
            string effSniffer = isNative ? "" : snifferYaml;
            string effHosts = isNative ? "" : hostsYaml;
            string effRules = isNative ? "" : rulesYaml;
            string effNodes = isNative ? "" : nodesYaml;

            hasEffectiveForBase = YamlMergeEngine.HasEffectiveOverrideContent(portsYaml)
                || YamlMergeEngine.HasEffectiveOverrideContent(effDns)
                || YamlMergeEngine.HasEffectiveOverrideContent(effSniffer)
                || YamlMergeEngine.HasEffectiveOverrideContent(effHosts)
                || YamlMergeEngine.HasEffectiveOverrideContent(effRules)
                || YamlMergeEngine.HasEffectiveOverrideContent(effNodes);

            if (!hasEffectiveForBase) {
                mergedYaml = YamlMergeEngine.StripBom(baseRaw);
                return true;
            }

            mergedYaml = YamlMergeEngine.AssembleRuntimeYaml(baseRaw, portsYaml, effDns, effSniffer, effHosts, effRules, effNodes);
            return true;
        } catch (YamlParseException yex) {
            error = "覆写配置语法错误：\nOverride YAML syntax error:\n" + yex.Message;
            return false;
        } catch (Exception ex) {
            error = "组装 runtime.yaml 失败：\nFailed to assemble runtime.yaml:\n" + ex.Message;
            return false;
        }
    }

    public static bool EnsureRuntimeConfigForBase(string baseCfgPath, out string effectivePath, out string error) {
        effectivePath = baseCfgPath;
        error = "";
        try {
            string portsYaml = ReadOverridePartText("ports");
            string dnsYaml = ReadActiveOverridePartText("dns");
            string snifferYaml = ReadActiveOverridePartText("sniffer");
            string hostsYaml = ReadActiveOverridePartText("hosts");
            string rulesYaml = ReadActiveOverridePartText("rules");
            string nodesYaml = ReadOverridePartText("nodes");

            string mergedYaml;
            bool hasEff;
            if (!BuildRuntimeFromParts(baseCfgPath, portsYaml, dnsYaml, snifferYaml, hostsYaml, rulesYaml, nodesYaml, out mergedYaml, out error, out hasEff)) {
                return false;
            }
            if (!hasEff) return true;

            WriteTextAtomicUtf8NoBom(RuntimeConfigPath, mergedYaml);
            effectivePath = RuntimeConfigPath;
            return true;
        } catch (Exception ex) {
            error = "生成 runtime.yaml 失败：\nFailed to write runtime.yaml:\n" + ex.Message;
            AppLogger.Error("EnsureRuntimeConfigForBase", ex);
            return false;
        }
    }

    private static bool PersistPartAndApply(
        string[] partNamesToUpdate,
        string[] newContents,
        out string errorSummary,
        out bool restartedCore)
    {
        errorSummary = "";
        restartedCore = false;
        string stagingPath = Path.Combine(ConfigDir, ".runtime.staging.tmp");
        try {
            string portsYaml = ReadOverridePartText("ports");
            string dnsYaml = ReadActiveOverridePartText("dns");
            string snifferYaml = ReadActiveOverridePartText("sniffer");
            string hostsYaml = ReadActiveOverridePartText("hosts");
            string rulesYaml = ReadActiveOverridePartText("rules");
            string nodesYaml = ReadOverridePartText("nodes");

            for (int i = 0; i < partNamesToUpdate.Length; i++) {
                string part = (partNamesToUpdate[i] ?? "").Trim().ToLowerInvariant();
                string val = YamlMergeEngine.StripBom(newContents[i] ?? "");
                YamlMergeEngine.ValidateOverridePart(part, val);
                if (part == "ports") portsYaml = val;
                else if (part == "dns") dnsYaml = val;
                else if (part == "sniffer") snifferYaml = val;
                else if (part == "hosts") hostsYaml = val;
                else if (part == "rules") rulesYaml = val;
                else if (part == "nodes") nodesYaml = val;
            }

            string basePath = GetActiveBaseConfigPath();
            if (!File.Exists(basePath) && string.Equals(basePath, NativeConfigPath, StringComparison.OrdinalIgnoreCase) && File.Exists(ConfigPath)) {
                basePath = ConfigPath;
            }

            string oldEffPath = GetEffectiveReadableConfigPath();
            string oldEffRaw = File.Exists(oldEffPath) ? File.ReadAllText(oldEffPath, Encoding.UTF8) : "";
            string oldCtrl = ExtractExternalControllerFromYaml(oldEffRaw);
            if (string.IsNullOrEmpty(oldCtrl)) oldCtrl = "127.0.0.1:9090";
            string oldSecret = ExtractSecretFromYaml(oldEffRaw);
            int oldMixed = ExtractTopLevelIntScalar(oldEffRaw, "mixed-port");
            if (oldMixed <= 0) oldMixed = ExtractTopLevelIntScalar(oldEffRaw, "port");
            if (oldMixed <= 0) oldMixed = 7890;

            string newEffRaw = "";
            string mergedYaml = "";
            bool hasEffectiveForActive = false;
            if (File.Exists(basePath)) {
                if (!BuildRuntimeFromParts(basePath, portsYaml, dnsYaml, snifferYaml, hostsYaml, rulesYaml, nodesYaml, out mergedYaml, out errorSummary, out hasEffectiveForActive)) {
                    return false;
                }
                if (hasEffectiveForActive) {
                    WriteTextAtomicUtf8NoBom(stagingPath, mergedYaml);
                    string testErr;
                    if (!TestYamlConfigWithCore(stagingPath, out testErr)) {
                        errorSummary = "内核校验未通过，未保存修改：\nCore validation failed (changes not saved):\n\n" + testErr;
                        return false;
                    }
                    newEffRaw = mergedYaml;
                } else {
                    newEffRaw = File.ReadAllText(basePath, Encoding.UTF8);
                }
            }

            string newCtrl = string.IsNullOrEmpty(newEffRaw) ? oldCtrl : ExtractExternalControllerFromYaml(newEffRaw);
            if (string.IsNullOrEmpty(newCtrl)) newCtrl = "127.0.0.1:9090";
            string newSecret = string.IsNullOrEmpty(newEffRaw) ? oldSecret : ExtractSecretFromYaml(newEffRaw);
            int newMixed = string.IsNullOrEmpty(newEffRaw) ? oldMixed : ExtractTopLevelIntScalar(newEffRaw, "mixed-port");
            if (newMixed <= 0 && !string.IsNullOrEmpty(newEffRaw)) newMixed = ExtractTopLevelIntScalar(newEffRaw, "port");
            if (newMixed <= 0) newMixed = 7890;

            bool isRunning = IsCoreRunning();
            bool controllerChanged = !string.Equals(oldCtrl.Trim(), newCtrl.Trim(), StringComparison.OrdinalIgnoreCase);
            bool secretChanged = !string.Equals(oldSecret, newSecret, StringComparison.Ordinal);
            bool mixedPortChanged = (oldMixed != newMixed);
            bool needsRestart = isRunning && (controllerChanged || secretChanged);

            if (needsRestart) {
                StopCoreProcess(true);
                Thread.Sleep(150);
            }

            for (int i = 0; i < partNamesToUpdate.Length; i++) {
                string part = (partNamesToUpdate[i] ?? "").Trim().ToLowerInvariant();
                string val = YamlMergeEngine.StripBom(newContents[i] ?? "");
                string targetPath = GetOverridePartPath(part);
                if (YamlMergeEngine.HasEffectiveOverrideContent(val)) {
                    WriteTextAtomicUtf8NoBom(targetPath, val.TrimEnd('\r', '\n') + YamlMergeEngine.DetectLineEnding(val));
                } else {
                    try { if (File.Exists(targetPath)) File.Delete(targetPath); } catch {}
                }
            }

            // Saving or clearing a block automatically clears its disabled flag.
            HashSet<string> disabledSet = GetDisabledOverrideParts();
            bool disabledChanged = false;
            for (int i = 0; i < partNamesToUpdate.Length; i++) {
                string part = (partNamesToUpdate[i] ?? "").Trim().ToLowerInvariant();
                if (IsBlockOverridePart(part) && disabledSet.Remove(part)) {
                    disabledChanged = true;
                }
            }
            if (disabledChanged) {
                SaveDisabledOverrideParts(disabledSet);
            }

            if (hasEffectiveForActive && File.Exists(stagingPath)) {
                WriteTextAtomicUtf8NoBom(RuntimeConfigPath, mergedYaml);
            } else {
                try { if (File.Exists(RuntimeConfigPath)) File.Delete(RuntimeConfigPath); } catch {}
            }

            InvalidateSecretCache();

            if (needsRestart) {
                restartedCore = true;
                string startErr;
                if (!StartCoreProcess(out startErr)) {
                    errorSummary = "配置已保存，但重启核心失败：\nOverride saved, but restarting core failed:\n\n" + startErr;
                    return false;
                }
                return true;
            }

            if (isRunning && File.Exists(basePath)) {
                string reloadTarget = hasEffectiveForActive && File.Exists(RuntimeConfigPath) ? RuntimeConfigPath : basePath;
                string reloadErr;
                if (!ReloadCoreConfig(reloadTarget, out reloadErr, true)) {
                    if (!string.IsNullOrEmpty(reloadErr) &&
                        (reloadErr.IndexOf("401", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         reloadErr.IndexOf("unauthorized", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        StopCoreProcess(true);
                        Thread.Sleep(150);
                        restartedCore = true;
                        string startErr;
                        if (!StartCoreProcess(out startErr)) {
                            errorSummary = "配置已保存，但重启核心失败：\nOverride saved, but restarting core failed:\n\n" + startErr;
                            return false;
                        }
                        return true;
                    }
                    errorSummary = "配置已保存，但热重载失败：\nOverride saved, but hot reload failed:\n\n" + reloadErr;
                    return false;
                }
                if (mixedPortChanged && !GetRealTunStatus()) {
                    SetSystemProxy(true);
                }
            }
            return true;
        } catch (YamlParseException yex) {
            errorSummary = "覆写配置语法错误：\nOverride YAML syntax error:\n" + yex.Message;
            return false;
        } catch (Exception ex) {
            AppLogger.Error("PersistPartAndApply", ex);
            errorSummary = ex.Message;
            return false;
        } finally {
            try { if (File.Exists(stagingPath)) File.Delete(stagingPath); } catch {}
        }
    }

    public static bool ApplyOverridePartAndReload(string partName, string newPartContent, out string errorSummary, out bool restartedCore) {
        return PersistPartAndApply(new string[] { partName }, new string[] { newPartContent ?? "" }, out errorSummary, out restartedCore);
    }

    public static bool SetOverridePartEnabledAndReload(string partName, bool enabled, out string errorSummary, out bool restartedCore) {
        errorSummary = "";
        restartedCore = false;
        string part = (partName ?? "").Trim().ToLowerInvariant();
        if (!IsBlockOverridePart(part)) {
            errorSummary = "仅支持切换 DNS / Sniffer / Hosts / Rules 块开关。\nOnly block override sections can be toggled.";
            return false;
        }
        if (enabled && !HasOverridePart(part)) {
            errorSummary = "该配置块尚未保存自定义内容。\nNo saved override found for this section.";
            return false;
        }

        string stagingPath = Path.Combine(ConfigDir, ".runtime.staging.tmp");
        try {
            string portsYaml = ReadOverridePartText("ports");
            string dnsYaml = (part == "dns") ? (enabled ? ReadOverridePartText("dns") : "") : ReadActiveOverridePartText("dns");
            string snifferYaml = (part == "sniffer") ? (enabled ? ReadOverridePartText("sniffer") : "") : ReadActiveOverridePartText("sniffer");
            string hostsYaml = (part == "hosts") ? (enabled ? ReadOverridePartText("hosts") : "") : ReadActiveOverridePartText("hosts");
            string rulesYaml = (part == "rules") ? (enabled ? ReadOverridePartText("rules") : "") : ReadActiveOverridePartText("rules");
            string nodesYaml = ReadOverridePartText("nodes");

            string basePath = GetActiveBaseConfigPath();
            if (!File.Exists(basePath) && string.Equals(basePath, NativeConfigPath, StringComparison.OrdinalIgnoreCase) && File.Exists(ConfigPath)) {
                basePath = ConfigPath;
            }

            string oldEffPath = GetEffectiveReadableConfigPath();
            string oldEffRaw = File.Exists(oldEffPath) ? File.ReadAllText(oldEffPath, Encoding.UTF8) : "";
            string oldCtrl = ExtractExternalControllerFromYaml(oldEffRaw);
            if (string.IsNullOrEmpty(oldCtrl)) oldCtrl = "127.0.0.1:9090";
            string oldSecret = ExtractSecretFromYaml(oldEffRaw);
            int oldMixed = ExtractTopLevelIntScalar(oldEffRaw, "mixed-port");
            if (oldMixed <= 0) oldMixed = ExtractTopLevelIntScalar(oldEffRaw, "port");
            if (oldMixed <= 0) oldMixed = 7890;

            string newEffRaw = "";
            string mergedYaml = "";
            bool hasEffectiveForActive = false;
            if (File.Exists(basePath)) {
                if (!BuildRuntimeFromParts(basePath, portsYaml, dnsYaml, snifferYaml, hostsYaml, rulesYaml, nodesYaml, out mergedYaml, out errorSummary, out hasEffectiveForActive)) {
                    return false;
                }
                if (hasEffectiveForActive) {
                    WriteTextAtomicUtf8NoBom(stagingPath, mergedYaml);
                    string testErr;
                    if (!TestYamlConfigWithCore(stagingPath, out testErr)) {
                        errorSummary = "内核校验未通过，未切换开关：\nCore validation failed (toggle not changed):\n\n" + testErr;
                        return false;
                    }
                    newEffRaw = mergedYaml;
                } else {
                    newEffRaw = File.ReadAllText(basePath, Encoding.UTF8);
                }
            }

            string newCtrl = string.IsNullOrEmpty(newEffRaw) ? oldCtrl : ExtractExternalControllerFromYaml(newEffRaw);
            if (string.IsNullOrEmpty(newCtrl)) newCtrl = "127.0.0.1:9090";
            string newSecret = string.IsNullOrEmpty(newEffRaw) ? oldSecret : ExtractSecretFromYaml(newEffRaw);
            int newMixed = string.IsNullOrEmpty(newEffRaw) ? oldMixed : ExtractTopLevelIntScalar(newEffRaw, "mixed-port");
            if (newMixed <= 0 && !string.IsNullOrEmpty(newEffRaw)) newMixed = ExtractTopLevelIntScalar(newEffRaw, "port");
            if (newMixed <= 0) newMixed = 7890;

            bool isRunning = IsCoreRunning();
            bool controllerChanged = !string.Equals(oldCtrl.Trim(), newCtrl.Trim(), StringComparison.OrdinalIgnoreCase);
            bool secretChanged = !string.Equals(oldSecret, newSecret, StringComparison.Ordinal);
            bool mixedPortChanged = (oldMixed != newMixed);
            bool needsRestart = isRunning && (controllerChanged || secretChanged);

            if (needsRestart) {
                StopCoreProcess(true);
                Thread.Sleep(150);
            }

            HashSet<string> disabledSet = GetDisabledOverrideParts();
            if (enabled) disabledSet.Remove(part);
            else disabledSet.Add(part);
            SaveDisabledOverrideParts(disabledSet);

            if (hasEffectiveForActive && File.Exists(stagingPath)) {
                WriteTextAtomicUtf8NoBom(RuntimeConfigPath, mergedYaml);
            } else {
                try { if (File.Exists(RuntimeConfigPath)) File.Delete(RuntimeConfigPath); } catch {}
            }

            InvalidateSecretCache();

            if (needsRestart) {
                restartedCore = true;
                string startErr;
                if (!StartCoreProcess(out startErr)) {
                    errorSummary = "开关状态已更新，但重启核心失败：\nToggle updated, but restarting core failed:\n\n" + startErr;
                    return false;
                }
                return true;
            }

            if (isRunning && File.Exists(basePath)) {
                string reloadTarget = hasEffectiveForActive && File.Exists(RuntimeConfigPath) ? RuntimeConfigPath : basePath;
                string reloadErr;
                if (!ReloadCoreConfig(reloadTarget, out reloadErr, true)) {
                    if (!string.IsNullOrEmpty(reloadErr) &&
                        (reloadErr.IndexOf("401", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         reloadErr.IndexOf("unauthorized", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        StopCoreProcess(true);
                        Thread.Sleep(150);
                        restartedCore = true;
                        string startErr;
                        if (!StartCoreProcess(out startErr)) {
                            errorSummary = "开关状态已更新，但重启核心失败：\nToggle updated, but restarting core failed:\n\n" + startErr;
                            return false;
                        }
                        return true;
                    }
                    errorSummary = "开关状态已更新，但热重载失败：\nToggle updated, but hot reload failed:\n\n" + reloadErr;
                    return false;
                }
                if (mixedPortChanged && !GetRealTunStatus()) {
                    SetSystemProxy(true);
                }
            }
            return true;
        } catch (Exception ex) {
            AppLogger.Error("SetOverridePartEnabledAndReload", ex);
            errorSummary = ex.Message;
            return false;
        } finally {
            try { if (File.Exists(stagingPath)) File.Delete(stagingPath); } catch {}
        }
    }

    public static bool ResetBlockOverridesAndReload(out string errorSummary, out bool restartedCore) {
        return PersistPartAndApply(
            new string[] { "dns", "sniffer", "hosts", "rules" },
            new string[] { "", "", "", "" },
            out errorSummary,
            out restartedCore);
    }

    public static int GetConfiguredProxyPort() {
        try {
            string activeCfg = GetEffectiveReadableConfigPath();
            if (File.Exists(activeCfg)) {
                string raw = File.ReadAllText(activeCfg, Encoding.UTF8);
                int mixed = ExtractTopLevelIntScalar(raw, "mixed-port");
                if (mixed > 0) return mixed;
                int plain = ExtractTopLevelIntScalar(raw, "port");
                if (plain > 0) return plain;
            }
        } catch {}
        return 7890;
    }

    private static readonly object _secretCacheLock = new object();
    private static string _cachedSecretPath = "";
    private static long _cachedSecretTicks = -1;
    private static long _cachedSecretLength = -1;
    private static string _cachedSecretValue = "";

    private static bool TryGetTopLevelScalarRawValue(string rawYaml, string keyName, out string rawValue) {
        rawValue = "";
        if (string.IsNullOrEmpty(rawYaml) || string.IsNullOrEmpty(keyName)) return false;
        string[] lines = rawYaml.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++) {
            string line = lines[i];
            if (i == 0 && line.Length > 0 && line[0] == '\uFEFF') {
                line = line.Substring(1);
            }
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line[0] == ' ' || line[0] == '\t' || line[0] == '#' || line[0] == '-') continue;
            int colonIdx = line.IndexOf(':');
            if (colonIdx <= 0) continue;
            string k = line.Substring(0, colonIdx).Trim();
            if (!string.Equals(k, keyName, StringComparison.OrdinalIgnoreCase)) continue;
            if (colonIdx + 1 < line.Length && line[colonIdx + 1] != ' ' && line[colonIdx + 1] != '\t' && line[colonIdx + 1] != '#') {
                continue;
            }
            rawValue = (colonIdx + 1 < line.Length) ? line.Substring(colonIdx + 1).Trim() : "";
            return true;
        }
        return false;
    }

    private static string StripInlineYamlComment(string s) {
        if (string.IsNullOrEmpty(s)) return "";
        if (s[0] == '#') return "";
        for (int i = 1; i < s.Length; i++) {
            if (s[i] == '#' && (s[i - 1] == ' ' || s[i - 1] == '\t')) {
                return s.Substring(0, i).TrimEnd();
            }
        }
        return s.Trim();
    }

    private static string ParseYamlScalar(string rawValue) {
        if (string.IsNullOrEmpty(rawValue)) return "";
        string s = rawValue.Trim();
        if (s.Length == 0 || s[0] == '#') return "";
        if (s[0] == '"') {
            var sb = new StringBuilder();
            bool closed = false;
            for (int i = 1; i < s.Length; i++) {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length) {
                    char next = s[i + 1];
                    if (next == 'n') sb.Append('\n');
                    else if (next == 'r') sb.Append('\r');
                    else if (next == 't') sb.Append('\t');
                    else sb.Append(next);
                    i++;
                } else if (c == '"') {
                    closed = true;
                    break;
                } else {
                    sb.Append(c);
                }
            }
            return closed ? sb.ToString() : StripInlineYamlComment(s.Substring(1));
        }
        if (s[0] == '\'') {
            var sb = new StringBuilder();
            bool closed = false;
            for (int i = 1; i < s.Length; i++) {
                char c = s[i];
                if (c == '\'' && i + 1 < s.Length && s[i + 1] == '\'') {
                    sb.Append('\'');
                    i++;
                } else if (c == '\'') {
                    closed = true;
                    break;
                } else {
                    sb.Append(c);
                }
            }
            return closed ? sb.ToString() : StripInlineYamlComment(s.Substring(1));
        }
        return StripInlineYamlComment(s);
    }

    private static string FormatYamlDoubleQuoted(string val) {
        string escaped = (val ?? "")
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n")
            .Replace("\t", "\\t");
        return "\"" + escaped + "\"";
    }

    private static string UpdateYamlTopLevelScalar(string yamlContent, string keyName, string formattedValue) {
        if (yamlContent == null) yamlContent = "";
        string nl = yamlContent.Contains("\r\n") ? "\r\n" : "\n";
        string pattern = "(?m)^" + Regex.Escape(keyName) + @"[ \t]*:[^\r\n]*";
        string newLine = keyName + ": " + formattedValue;
        if (Regex.IsMatch(yamlContent, pattern)) {
            return new Regex(pattern).Replace(yamlContent, newLine.Replace("$", "$$"), 1);
        }
        string clean = yamlContent.TrimStart('\r', '\n');
        return newLine + nl + clean;
    }

    public static string ExtractSecretFromYaml(string raw) {
        string rawVal;
        if (TryGetTopLevelScalarRawValue(raw, "secret", out rawVal)) {
            return ParseYamlScalar(rawVal);
        }
        return "";
    }

    public static string UpdateYamlSecret(string yamlContent, string secret) {
        return UpdateYamlTopLevelScalar(yamlContent, "secret", FormatYamlDoubleQuoted(secret));
    }

    public static string ExtractExternalControllerFromYaml(string raw) {
        string rawVal;
        if (TryGetTopLevelScalarRawValue(raw, "external-controller", out rawVal)) {
            return ParseYamlScalar(rawVal);
        }
        return "";
    }

    public static string UpdateYamlExternalController(string yamlContent, string controller) {
        string trimmed = (controller ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed)) return yamlContent;
        bool safeUnquoted = Regex.IsMatch(trimmed, @"^[A-Za-z0-9._-]+:\d+$");
        string formatted = safeUnquoted ? trimmed : FormatYamlDoubleQuoted(trimmed);
        return UpdateYamlTopLevelScalar(yamlContent, "external-controller", formatted);
    }

    public static string GetConfiguredSecret() {
        try {
            string activeCfg = GetEffectiveReadableConfigPath();
            if (!File.Exists(activeCfg)) {
                lock (_secretCacheLock) {
                    _cachedSecretPath = "";
                    _cachedSecretTicks = -1;
                    _cachedSecretLength = -1;
                    _cachedSecretValue = "";
                }
                return "";
            }
            var fi = new FileInfo(activeCfg);
            long ticks = fi.LastWriteTimeUtc.Ticks;
            long len = fi.Length;
            lock (_secretCacheLock) {
                if (string.Equals(_cachedSecretPath, activeCfg, StringComparison.OrdinalIgnoreCase)
                    && _cachedSecretTicks == ticks
                    && _cachedSecretLength == len)
                {
                    return _cachedSecretValue;
                }
            }
            string raw = File.ReadAllText(activeCfg, Encoding.UTF8);
            string parsed = ExtractSecretFromYaml(raw);
            lock (_secretCacheLock) {
                _cachedSecretPath = activeCfg;
                _cachedSecretTicks = ticks;
                _cachedSecretLength = len;
                _cachedSecretValue = parsed;
            }
            return parsed;
        } catch {}
        return "";
    }

    public static int GetConfiguredControllerPort() {
        try {
            string activeCfg = GetEffectiveReadableConfigPath();
            if (File.Exists(activeCfg)) {
                string raw = File.ReadAllText(activeCfg, Encoding.UTF8);
                string val = ExtractExternalControllerFromYaml(raw);
                if (!string.IsNullOrEmpty(val)) {
                    Match pm = Regex.Match(val, @"(\d+)$");
                    if (pm.Success) {
                        int p;
                        if (int.TryParse(pm.Groups[1].Value, out p)) return p;
                    }
                }
            }
        } catch {}
        return 9090;
    }

    public static string GetActiveWebUiUrl() {
        int port = GetConfiguredControllerPort();
        string secret = GetConfiguredSecret();
        if (string.IsNullOrEmpty(secret)) {
            return "http://127.0.0.1:" + port + "/ui";
        }
        return "http://127.0.0.1:" + port + "/ui/#/setup?http=true&hostname=127.0.0.1&port=" + port + "&secret=" + Uri.EscapeDataString(secret);
    }

    public static string GetProviderUrl(string content, string providerName) {
        if (string.IsNullOrEmpty(content) || string.IsNullOrEmpty(providerName)) return "";
        string[] lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        int blockIndent = -1;
        string headerPrefix = providerName + ":";

        for (int i = 0; i < lines.Length; i++) {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
            string trimStart = line.TrimStart(' ', '\t');
            if (trimStart.StartsWith("#")) continue;
            int indent = line.Length - trimStart.Length;

            if (blockIndent < 0) {
                if (trimStart.StartsWith(headerPrefix, StringComparison.Ordinal)) {
                    string rest = trimStart.Substring(headerPrefix.Length).Trim();
                    if (string.IsNullOrEmpty(rest) || rest.StartsWith("#")) {
                        blockIndent = indent;
                    }
                }
            } else {
                if (indent <= blockIndent) break;
                if (Regex.IsMatch(trimStart, @"^url\s*:")) {
                    int colon = trimStart.IndexOf(':');
                    string val = trimStart.Substring(colon + 1).Trim();
                    if (string.IsNullOrEmpty(val) || val.StartsWith("#")) return "";
                    if (val.StartsWith("\"")) {
                        Match q = Regex.Match(val, @"^""([^""]*)""");
                        return q.Success ? q.Groups[1].Value.Trim() : val.Trim('"').Trim();
                    }
                    if (val.StartsWith("'")) {
                        Match q = Regex.Match(val, @"^'([^']*)'");
                        return q.Success ? q.Groups[1].Value.Trim() : val.Trim('\'').Trim();
                    }
                    Match c = Regex.Match(val, @"\s+#");
                    if (c.Success) val = val.Substring(0, c.Index).Trim();
                    return val;
                }
            }
        }
        return "";
    }

    /// <summary>
    /// Extracts the three subscription URLs (1.Main, 2.Back, 3.Extra) from config.yaml content.
    /// </summary>
    public static string[] ExtractSubscriptionUrls(string configContent) {
        return new string[] {
            GetProviderUrl(configContent, "1.Main") ?? "",
            GetProviderUrl(configContent, "2.Back") ?? "",
            GetProviderUrl(configContent, "3.Extra") ?? ""
        };
    }

    public static string SetProviderUrl(string content, string providerName, string newUrl) {
        if (string.IsNullOrEmpty(content) || string.IsNullOrEmpty(providerName)) return content;
        string esc = Regex.Escape(providerName);
        string providerPattern = @"(?m)^([ \t]*)" + esc + @":[^\r\n]*(?:\r?\n\1[ \t]+[^\r\n]*)*";
        return Regex.Replace(content, providerPattern, delegate(Match match) {
            string block = match.Value;
            string urlLinePattern = @"(?m)^([ \t]+url:\s*)(?:""[^""\r\n]*""|'[^'\r\n]*'|[^ \t\r\n#]+)?(.*)$";
            if (Regex.IsMatch(block, urlLinePattern)) {
                return Regex.Replace(block, urlLinePattern, delegate(Match m) {
                    string prefix = m.Groups[1].Value;
                    if (!Regex.IsMatch(prefix, @"\s$")) prefix += " ";
                    string suffix = m.Groups[2].Value;
                    if (!string.IsNullOrEmpty(suffix) && !suffix.StartsWith(" ")) suffix = " " + suffix;
                    return prefix + "\"" + newUrl + "\"" + suffix;
                });
            } else {
                string indent = "    ";
                Match indM = Regex.Match(block, @"(?m)\r?\n([ \t]+)\S");
                if (indM.Success) indent = indM.Groups[1].Value;
                return block + "\r\n" + indent + "url: \"" + newUrl + "\"";
            }
        });
    }

    public static string SetProviderAdditionalPrefix(string content, string providerName, string newPrefix) {
        if (string.IsNullOrEmpty(content) || string.IsNullOrEmpty(providerName)) return content;
        string nl = content.Contains("\r\n") ? "\r\n" : "\n";
        string esc = Regex.Escape(providerName);
        string escapedPrefix = (newPrefix ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        string providerPattern = @"(?m)^([ \t]*)" + esc + @":[^\r\n]*(?:\r?\n\1[ \t]+[^\r\n]*)*";
        return Regex.Replace(content, providerPattern, delegate(Match match) {
            string block = match.Value;
            string prefixLinePattern = @"(?m)^([ \t]+additional-prefix:[ \t]*)(?:""[^""\r\n]*""|'[^'\r\n]*'|[^ \t\r\n#]+)?([^\r\n]*)(?=\r?$)";
            if (Regex.IsMatch(block, prefixLinePattern)) {
                return Regex.Replace(block, prefixLinePattern, delegate(Match m) {
                    string keyPart = m.Groups[1].Value;
                    if (!keyPart.EndsWith(" ") && !keyPart.EndsWith("\t")) keyPart += " ";
                    string suffix = m.Groups[2].Value;
                    if (!string.IsNullOrEmpty(suffix) && !suffix.StartsWith(" ") && !suffix.StartsWith("\t")) suffix = " " + suffix;
                    return keyPart + "\"" + escapedPrefix + "\"" + suffix;
                });
            }
            if (string.IsNullOrEmpty(escapedPrefix)) {
                return block;
            }
            string overrideLinePattern = @"(?m)^([ \t]+)override:[ \t]*([^\r\n]*)(?=\r?$)";
            Match ovMatch = Regex.Match(block, overrideLinePattern);
            if (ovMatch.Success) {
                string ovRest = ovMatch.Groups[2].Value.Trim();
                if (string.IsNullOrEmpty(ovRest) || ovRest.StartsWith("#")) {
                    string ovIndent = ovMatch.Groups[1].Value;
                    return new Regex(overrideLinePattern).Replace(block, ovMatch.Value + nl + ovIndent + "  additional-prefix: \"" + escapedPrefix + "\"", 1);
                }
            }
            string indent = "    ";
            Match indM = Regex.Match(block, @"(?m)\r?\n([ \t]+)\S");
            if (indM.Success) indent = indM.Groups[1].Value;
            return block + nl + indent + "override:" + nl + indent + "  additional-prefix: \"" + escapedPrefix + "\"";
        });
    }

    public static string SetSubscriptionSlotState(string content, string providerName, string prefix, string url) {
        string cleanUrl = (url ?? "").Trim();
        return SetSubscriptionSlotState(content, providerName, prefix, cleanUrl, !string.IsNullOrEmpty(cleanUrl));
    }

    public static string SetSubscriptionSlotState(string content, string providerName, string prefix, string url, bool showGroupLabels) {
        string cleanUrl = (url ?? "").Trim();
        content = SetProviderUrl(content, providerName, cleanUrl);
        string nl = content.Contains("\r\n") ? "\r\n" : "\n";
        string pEsc = Regex.Escape(providerName);
        string prefEsc = Regex.Escape(prefix);

        // Provider entry visibility depends on whether this slot has a URL.
        if (string.IsNullOrEmpty(cleanUrl)) {
            content = Regex.Replace(content, @"(?m)(^[ \t]*" + pEsc + @":[ \t]*\r?\n)(?!^[ \t]*hidden: true)", "${1}    hidden: true" + nl);
        } else {
            content = Regex.Replace(content, @"(?m)(^[ \t]*" + pEsc + @":[ \t]*\r?\n)^[ \t]*hidden: true\r?\n", "${1}");
        }

        // Per-provider region groups and Main Proxy references are only shown when showGroupLabels is true.
        if (!showGroupLabels) {
            content = Regex.Replace(content, @"(?m)(^[ \t]*- name: " + prefEsc + @".*?\r?\n)(?!^[ \t]*hidden: true)", "${1}    hidden: true" + nl);
            content = Regex.Replace(content, @"(?m)(^[ \t]*)(?:# *)?- (" + prefEsc + @"[^\r\n]*(?:\r?\n|$))", "${1}# - ${2}");
        } else {
            content = Regex.Replace(content, @"(?m)(^[ \t]*- name: " + prefEsc + @".*?\r?\n)^[ \t]*hidden: true\r?\n", "${1}");
            content = Regex.Replace(content, @"(?m)(^[ \t]*)# *- (" + prefEsc + @"[^\r\n]*(?:\r?\n|$))", "${1}- ${2}");
        }
        return content;
    }

    /// <summary>
    /// Applies all three enhanced-mode subscription slots together.
    /// Per-provider groups (Main-/Back-/Extra-) and node prefixes (Main:/Back:/Extra:)
    /// stay hidden when only 0 or 1 subscription is configured, and are shown when 2 or 3 are configured.
    /// </summary>
    public static string ApplySubscriptionSlotsState(string content, string url1, string url2, string url3) {
        string u1 = (url1 ?? "").Trim();
        string u2 = (url2 ?? "").Trim();
        string u3 = (url3 ?? "").Trim();
        int activeCount = (string.IsNullOrEmpty(u1) ? 0 : 1)
                        + (string.IsNullOrEmpty(u2) ? 0 : 1)
                        + (string.IsNullOrEmpty(u3) ? 0 : 1);
        bool showMultiSubLabels = (activeCount >= 2);

        content = SetSubscriptionSlotState(content, "1.Main", "Main-", u1, showMultiSubLabels && !string.IsNullOrEmpty(u1));
        content = SetSubscriptionSlotState(content, "2.Back", "Back-", u2, showMultiSubLabels && !string.IsNullOrEmpty(u2));
        content = SetSubscriptionSlotState(content, "3.Extra", "Extra-", u3, showMultiSubLabels && !string.IsNullOrEmpty(u3));

        content = SetProviderAdditionalPrefix(content, "1.Main", showMultiSubLabels ? "Main: " : "");
        content = SetProviderAdditionalPrefix(content, "2.Back", showMultiSubLabels ? "Back: " : "");
        content = SetProviderAdditionalPrefix(content, "3.Extra", showMultiSubLabels ? "Extra: " : "");
        return content;
    }

    public static bool SaveSubscriptionConfig(string url1, string url2, string url3, out bool needsReload) {
        needsReload = false;
        try {
            if (!File.Exists(ConfigPath)) return false;
            string content = File.ReadAllText(ConfigPath, Encoding.UTF8);
            content = ApplySubscriptionSlotsState(content, url1, url2, url3);
            File.WriteAllText(ConfigPath, content, new UTF8Encoding(false));

            if (IsCoreRunning() && GetRunMode() != "native") {
                string err;
                ReloadCoreConfig(ConfigPath, out err);
                needsReload = true;
            }
            return true;
        } catch (Exception ex) {
            AppLogger.Error("SaveSubscriptionConfig", ex);
            return false;
        }
    }
    }
}
