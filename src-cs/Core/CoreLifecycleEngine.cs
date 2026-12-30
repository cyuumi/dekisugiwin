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

// Core base paths, settings.xml persistence, CPU/GOAMD64 compatibility probes, and native YAML sanitization.
namespace dekisugiwin.Core
{
    public class CoreCompatibilityResult
    {
        public bool IsCompatible { get; set; }
        public string CoreGoAmd64 { get; set; }
        public string ReasonCode { get; set; }
        public string DetailMessage { get; set; }
    }

    public static partial class CoreLifecycleEngine
    {
    private static string _baseDir = null;
    public static string BaseDir {
        get {
            if (_baseDir == null) {
                try {
                    string exe = ExePath;
                    if (!string.IsNullOrEmpty(exe) && !exe.ToLower().EndsWith("powershell.exe")) {
                        _baseDir = Path.GetDirectoryName(exe).TrimEnd('\\');
                    } else {
                        _baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                    }
                } catch {
                    _baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                }
            }
            return _baseDir;
        }
    }

    public static string ExePath {
        get {
            try {
                string p = Application.ExecutablePath;
                if (!string.IsNullOrEmpty(p) && File.Exists(p) && !p.ToLower().EndsWith("powershell.exe")) {
                    return p;
                }
                using (var cur = Process.GetCurrentProcess()) {
                    string mod = cur.MainModule.FileName;
                    if (!string.IsNullOrEmpty(mod) && File.Exists(mod) && !mod.ToLower().EndsWith("powershell.exe")) {
                        return mod;
                    }
                }
            } catch {}
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dekisugiwin.exe");
        }
    }

    public static string ConfigDir { get { return Path.Combine(BaseDir, "config"); } }
    public static string SettingsPath { get { return Path.Combine(ConfigDir, "settings.xml"); } }
    public static string ConfigPath { get { return Path.Combine(ConfigDir, "config.yaml"); } }
    public static string NativeConfigPath { get { return Path.Combine(ConfigDir, "original.yaml"); } }
    public static string OverridesDir { get { return Path.Combine(ConfigDir, "overrides"); } }
    public static string RuntimeConfigPath { get { return Path.Combine(ConfigDir, "runtime.yaml"); } }
    public static string LegacyOverridePath { get { return Path.Combine(ConfigDir, "override.yaml"); } }
    private static readonly object _legacyMigrateLock = new object();
    internal static readonly object SettingsXmlLock = new object();
    public static string ClashPath { get { return Path.Combine(BaseDir, "bin", "clash-amd64.exe"); } }
    public static string LogDir { get { return Path.Combine(ConfigDir, "log"); } }

    public static bool StartMinimizedFlag = false;

    public static string EnsureSettingsXml() {
        lock (SettingsXmlLock) {
            try {
                string sp = SettingsPath;
                if (!File.Exists(sp)) {
                    string dir = Path.GetDirectoryName(sp);
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    string initXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><dekisugiconfig><RunMode>custom</RunMode><AutoStart>false</AutoStart><UwpExempt>false</UwpExempt></dekisugiconfig>";
                    File.WriteAllText(sp, initXml, Encoding.UTF8);
                }
                return sp;
            } catch {
                return SettingsPath;
            }
        }
    }

    public static string GetRunMode() {
        lock (SettingsXmlLock) {
            try {
                EnsureSettingsXml();
                if (File.Exists(SettingsPath)) {
                    var doc = CreateSafeXmlDocument();
                    doc.Load(SettingsPath);
                    var node = (doc.DocumentElement != null) ? doc.DocumentElement.SelectSingleNode("RunMode") : null;
                    if (node != null && !string.IsNullOrEmpty(node.InnerText)) {
                        string m = node.InnerText.Trim().ToLowerInvariant();
                        return (m == "native") ? "native" : "custom";
                    }
                }
            } catch {}
            return "custom";
        }
    }

    public static void SetRunMode(string mode) {
        lock (SettingsXmlLock) {
            try {
                EnsureSettingsXml();
                string val = (mode != null && mode.Trim().ToLowerInvariant() == "native") ? "native" : "custom";
                var doc = CreateSafeXmlDocument();
                doc.Load(SettingsPath);
                var root = doc.DocumentElement;
                if (root != null) {
                    var node = root.SelectSingleNode("RunMode");
                    if (node == null) {
                        node = doc.CreateElement("RunMode");
                        root.AppendChild(node);
                    }
                    node.InnerText = val;
                    doc.Save(SettingsPath);
                }
            } catch (Exception ex) {
                AppLogger.Error("SetRunMode", ex);
            }
        }
    }

    public static string GetNativeUrl() {
        lock (SettingsXmlLock) {
            try {
                EnsureSettingsXml();
                if (File.Exists(SettingsPath)) {
                    var doc = CreateSafeXmlDocument();
                    doc.Load(SettingsPath);
                    var node = (doc.DocumentElement != null) ? doc.DocumentElement.SelectSingleNode("NativeUrl") : null;
                    if (node != null) return node.InnerText.Trim();
                }
            } catch {}
            return "";
        }
    }

    public static void SetNativeUrl(string url) {
        lock (SettingsXmlLock) {
            try {
                EnsureSettingsXml();
                var doc = CreateSafeXmlDocument();
                doc.Load(SettingsPath);
                var root = doc.DocumentElement;
                if (root != null) {
                    var node = root.SelectSingleNode("NativeUrl");
                    if (node == null) {
                        node = doc.CreateElement("NativeUrl");
                        root.AppendChild(node);
                    }
                    node.InnerText = (url != null) ? url.Trim() : "";
                    doc.Save(SettingsPath);
                }
            } catch {}
        }
    }

    public static string ExtractCoreErrorMessage(string rawOutput) {
        if (string.IsNullOrWhiteSpace(rawOutput)) return "";
        string[] lines = rawOutput.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        var errLines = new List<string>();
        for (int i = 0; i < lines.Length; i++) {
            string l = lines[i].Trim();
            if (l.IndexOf("level=error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("level=fatal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("test failed", StringComparison.OrdinalIgnoreCase) >= 0) {
                Match mMsg = Regex.Match(l, @"msg=""((?:\\.|[^""])*)""");
                if (mMsg.Success) {
                    errLines.Add(mMsg.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\"));
                } else {
                    errLines.Add(l);
                }
            }
        }
        if (errLines.Count > 0) return string.Join("\r\n", errLines.ToArray());
        int take = Math.Min(lines.Length, 4);
        var tail = new List<string>();
        for (int i = lines.Length - take; i < lines.Length; i++) tail.Add(lines[i].Trim());
        return string.Join("\r\n", tail.ToArray());
    }

    public static string FormatHttpError(Exception ex) {
        if (ex == null) return "";
        var wex = ex as WebException;
        if (wex != null) {
            var hresp = wex.Response as HttpWebResponse;
            if (hresp != null) {
                int code = (int)hresp.StatusCode;
                return string.Format("HTTP {0} ({1}) — {2}", code, hresp.StatusCode, wex.Message);
            }
            return string.Format("[{0}] {1}", wex.Status, wex.Message);
        }
        return ex.Message;
    }

    private static readonly object _coreCompatLock = new object();
    private static string _cachedCoreCompatPath = "";
    private static long _cachedCoreCompatTicks = -1;
    private static long _cachedCoreCompatLen = -1;
    private static CoreCompatibilityResult _cachedCoreCompatResult = null;

    public static bool IsCpuMicroarchErrorText(string text) {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return text.IndexOf("microarchitecture support", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("only be run on amd64 processors with v", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("requires avx2", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("illegal instruction", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool RequiresElevatedGoAmd64(string coreGoAmd64) {
        if (string.IsNullOrWhiteSpace(coreGoAmd64)) return false;
        return Regex.IsMatch(coreGoAmd64.Trim(), @"^v([2-9]|[1-9]\d+)$", RegexOptions.IgnoreCase);
    }

    private static string ExtractMicroarchErrorDetail(string probeOutput) {
        if (string.IsNullOrWhiteSpace(probeOutput)) return "";
        string[] lines = probeOutput.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++) {
            string line = lines[i].Trim();
            if (IsCpuMicroarchErrorText(line)) return line;
        }
        return lines.Length > 0 ? lines[0].Trim() : probeOutput.Trim();
    }

    public static CoreCompatibilityResult EvaluateCoreCompatibility(
        string coreGoAmd64,
        bool? win10HasAvx2,
        bool probeRan,
        int probeExitCode,
        string probeOutput)
    {
        string arch = string.IsNullOrWhiteSpace(coreGoAmd64) ? "" : coreGoAmd64.Trim();

        if (!RequiresElevatedGoAmd64(arch)) {
            return new CoreCompatibilityResult {
                IsCompatible = true,
                CoreGoAmd64 = arch,
                ReasonCode = "compat_core",
                DetailMessage = ""
            };
        }

        if (probeRan && probeExitCode == 0) {
            return new CoreCompatibilityResult {
                IsCompatible = true,
                CoreGoAmd64 = arch,
                ReasonCode = "ok",
                DetailMessage = ""
            };
        }

        if (probeRan && probeExitCode == unchecked((int)0xC000001D)) {
            return new CoreCompatibilityResult {
                IsCompatible = false,
                CoreGoAmd64 = arch,
                ReasonCode = "illegal_instruction",
                DetailMessage = "ExitCode=0xC000001D (STATUS_ILLEGAL_INSTRUCTION)"
            };
        }

        if (probeRan && probeExitCode != 0 && IsCpuMicroarchErrorText(probeOutput)) {
            return new CoreCompatibilityResult {
                IsCompatible = false,
                CoreGoAmd64 = arch,
                ReasonCode = "unsupported_cpu_probe",
                DetailMessage = ExtractMicroarchErrorDetail(probeOutput)
            };
        }

        if (win10HasAvx2 == false &&
            (string.Equals(arch, "v3", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(arch, "v4", StringComparison.OrdinalIgnoreCase))) {
            return new CoreCompatibilityResult {
                IsCompatible = false,
                CoreGoAmd64 = arch,
                ReasonCode = "no_avx2_win10",
                DetailMessage = "Windows 10+ IsProcessorFeaturePresent(PF_AVX2_INSTRUCTIONS_AVAILABLE) returned false."
            };
        }

        return new CoreCompatibilityResult {
            IsCompatible = true,
            CoreGoAmd64 = arch,
            ReasonCode = "probe_inconclusive",
            DetailMessage = probeOutput ?? ""
        };
    }

    private static bool RunSilentCoreProbe(
        string exePath,
        string arguments,
        int timeoutMs,
        out int exitCode,
        out string output)
    {
        exitCode = 0;
        output = "";
        try {
            var psi = new ProcessStartInfo();
            psi.FileName = exePath;
            psi.Arguments = arguments ?? "";
            string dir = Path.GetDirectoryName(exePath);
            psi.WorkingDirectory = !string.IsNullOrEmpty(dir) ? dir : BaseDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            var sb = new StringBuilder();
            using (var outDone = new ManualResetEventSlim(false))
            using (var errDone = new ManualResetEventSlim(false))
            using (var p = Process.Start(psi)) {
                if (p == null) return false;
                p.OutputDataReceived += (s, e) => {
                    if (e.Data == null) {
                        try { outDone.Set(); } catch {}
                    } else {
                        lock (sb) { sb.AppendLine(e.Data); }
                    }
                };
                p.ErrorDataReceived += (s, e) => {
                    if (e.Data == null) {
                        try { errDone.Set(); } catch {}
                    } else {
                        lock (sb) { sb.AppendLine(e.Data); }
                    }
                };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                if (!p.WaitForExit(timeoutMs)) {
                    try { p.Kill(); } catch {}
                    lock (sb) { output = sb.ToString().Trim(); }
                    return false;
                }
                outDone.Wait(500);
                errDone.Wait(500);
                exitCode = p.ExitCode;
                lock (sb) { output = sb.ToString().Trim(); }
                return true;
            }
        } catch (Exception ex) {
            output = ex.Message ?? "";
            return false;
        }
    }

    public static CoreCompatibilityResult EvaluateCoreArchMismatch(string peMachine, bool isHostArm64) {
        if (string.Equals(peMachine, "arm64", StringComparison.OrdinalIgnoreCase)) {
            if (isHostArm64) {
                return new CoreCompatibilityResult {
                    IsCompatible = true,
                    CoreGoAmd64 = "arm64",
                    ReasonCode = "arm64_native",
                    DetailMessage = ""
                };
            }
            return new CoreCompatibilityResult {
                IsCompatible = false,
                CoreGoAmd64 = "arm64",
                ReasonCode = "arm64_on_x64",
                DetailMessage = "ARM64 core binary cannot execute on x64 host."
            };
        }
        return null;
    }

    public static CoreCompatibilityResult CheckCoreCpuCompatibilityForPath(string exePath) {
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) {
            return new CoreCompatibilityResult {
                IsCompatible = true,
                CoreGoAmd64 = "",
                ReasonCode = "core_missing",
                DetailMessage = ""
            };
        }

        string peMachine = "";
        try {
            peMachine = Win32.DetectPeMachine(exePath) ?? "";
        } catch {}
        CoreCompatibilityResult archRes = EvaluateCoreArchMismatch(peMachine, Win32.IsHostArm64());
        if (archRes != null) {
            return archRes;
        }

        string coreArch = "";
        try {
            coreArch = Win32.DetectCoreGoAmd64(exePath) ?? "";
        } catch {}

        if (!RequiresElevatedGoAmd64(coreArch)) {
            return EvaluateCoreCompatibility(coreArch, null, false, 0, "");
        }

        bool? win10HasAvx2 = null;
        try {
            if (Environment.OSVersion.Version.Major >= 10) {
                win10HasAvx2 = Win32.HasAvx2();
            }
        } catch {}

        int probeExitCode;
        string probeOutput;
        bool probeRan = RunSilentCoreProbe(exePath, "-v", 2500, out probeExitCode, out probeOutput);
        return EvaluateCoreCompatibility(coreArch, win10HasAvx2, probeRan, probeExitCode, probeOutput);
    }

    public static CoreCompatibilityResult CheckCoreCpuCompatibility(bool forceRefresh = false) {
        lock (_coreCompatLock) {
            string path = ClashPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) {
                _cachedCoreCompatPath = "";
                _cachedCoreCompatTicks = -1;
                _cachedCoreCompatLen = -1;
                _cachedCoreCompatResult = new CoreCompatibilityResult {
                    IsCompatible = true,
                    CoreGoAmd64 = "",
                    ReasonCode = "core_missing",
                    DetailMessage = ""
                };
                return _cachedCoreCompatResult;
            }

            long ticks = -1;
            long len = -1;
            try {
                var fi = new FileInfo(path);
                ticks = fi.LastWriteTimeUtc.Ticks;
                len = fi.Length;
            } catch {}

            if (!forceRefresh &&
                _cachedCoreCompatResult != null &&
                string.Equals(_cachedCoreCompatPath, path, StringComparison.OrdinalIgnoreCase) &&
                _cachedCoreCompatTicks == ticks &&
                _cachedCoreCompatLen == len)
            {
                return _cachedCoreCompatResult;
            }

            CoreCompatibilityResult res = CheckCoreCpuCompatibilityForPath(path);
            _cachedCoreCompatPath = path;
            _cachedCoreCompatTicks = ticks;
            _cachedCoreCompatLen = len;
            _cachedCoreCompatResult = res;
            return res;
        }
    }

    public static bool IsCoreCpuIncompatible() {
        return !CheckCoreCpuCompatibility(false).IsCompatible;
    }

    private static string ResolveCompatArchLabel(CoreCompatibilityResult compat) {
        return (compat != null && !string.IsNullOrWhiteSpace(compat.CoreGoAmd64))
            ? compat.CoreGoAmd64.Trim()
            : "v3";
    }

    public static string BuildCoreIncompatibleMessage(CoreCompatibilityResult compat, bool isHostArm64, bool isDialog) {
        string nl = isDialog ? "\n" : "\r\n";
        string reason = (compat != null && compat.ReasonCode != null) ? compat.ReasonCode.Trim() : "";
        if (string.Equals(reason, "arm64_on_x64", StringComparison.OrdinalIgnoreCase)) {
            if (isDialog) {
                return "当前目录内置的是 ARM64 版代理核心，无法在 x64 电脑上运行。\n\n" +
                       "请改用 x64 安装包：\n" +
                       "标准版 dekisugiwin-*.zip（支持 AVX2）或兼容版 dekisugiwin-*-compatible.zip（无 AVX2）\n\n" +
                       "是否立即在浏览器中打开发布页下载对应版本？\n\n" +
                       "The bundled core is built for ARM64 and cannot run on an x64 PC.\n" +
                       "Please download dekisugiwin-*.zip (AVX2) or dekisugiwin-*-compatible.zip (non-AVX2).\n" +
                       "Open the Releases download page now?";
            }
            return "当前目录内置的是 ARM64 版代理核心，无法在 x64 电脑上运行。" + nl +
                   "请前往发布页下载 x64 安装包：dekisugiwin-*.zip 或 dekisugiwin-*-compatible.zip。" + nl + nl +
                   "The bundled core is built for ARM64 and cannot run on an x64 PC." + nl +
                   "Please download dekisugiwin-*.zip or dekisugiwin-*-compatible.zip from GitHub Releases.";
        }
        if (isHostArm64) {
            if (isDialog) {
                return "当前 Windows ARM64 设备无法运行 x64 AVX2 版代理核心。\n\n" +
                       "请改用「ARM64 原生版」安装包：\n" +
                       "dekisugiwin-*_arm64.zip（内置原生 GOARCH=arm64 内核）\n\n" +
                       "是否立即在浏览器中打开发布页下载 ARM64 版？\n\n" +
                       "This Windows ARM64 device cannot run the x64 AVX2 core.\n" +
                       "Please download the native ARM64 build (dekisugiwin-*_arm64.zip).\n" +
                       "Open the Releases download page now?";
            }
            return "当前 Windows ARM64 设备无法运行 x64 AVX2 版代理核心。" + nl +
                   "请前往发布页下载原生 ARM64 安装包：dekisugiwin-*_arm64.zip（内置 GOARCH=arm64 内核）。" + nl + nl +
                   "This Windows ARM64 device cannot run the x64 AVX2 core." + nl +
                   "Please download the native ARM64 build (dekisugiwin-*_arm64.zip) from GitHub Releases.";
        }

        string arch = ResolveCompatArchLabel(compat);
        if (isDialog) {
            return "当前电脑 CPU 不支持标准版内核所需的指令集（GOAMD64=" + arch + " / AVX2），代理核心无法运行。\n\n" +
                   "请改用「兼容版」安装包：\n" +
                   "dekisugiwin-*-compatible.zip（内置 GOAMD64=v1 无 AVX2 内核）\n\n" +
                   "是否立即在浏览器中打开发布页下载兼容版？\n\n" +
                   "Your CPU does not support the instruction set required by the Standard core (GOAMD64=" + arch + " / AVX2), so the proxy core cannot run.\n" +
                   "Please download the Compatible build (dekisugiwin-*-compatible.zip, GOAMD64=v1).\n" +
                   "Open the Releases download page now?";
        }
        return "当前电脑 CPU 不支持标准版内核所需的指令集（GOAMD64=" + arch + " / AVX2），代理核心无法运行。" + nl +
               "请前往发布页下载兼容版安装包：dekisugiwin-*-compatible.zip（内置 GOAMD64=v1 无 AVX2 内核）。" + nl + nl +
               "Your CPU does not support the instruction set required by the Standard core (GOAMD64=" + arch + " / AVX2)." + nl +
               "Please download the Compatible build (dekisugiwin-*-compatible.zip, GOAMD64=v1) from GitHub Releases.";
    }

    public static string BuildCoreIncompatibleDialogMessage(CoreCompatibilityResult compat) {
        return BuildCoreIncompatibleMessage(compat, Win32.IsHostArm64(), true);
    }

    public static string BuildCoreIncompatibleErrorMessage(CoreCompatibilityResult compat) {
        return BuildCoreIncompatibleMessage(compat, Win32.IsHostArm64(), false);
    }

    public static bool TestYamlConfigWithCore(string yamlFilePath, out string errorSummary, int timeoutMs = 12000) {
        errorSummary = "";
        try {
            if (string.IsNullOrEmpty(yamlFilePath) || !File.Exists(yamlFilePath)) {
                errorSummary = "配置文件不存在。\nConfiguration file not found.";
                return false;
            }
            var fi = new FileInfo(yamlFilePath);
            if (fi.Length < 20) {
                errorSummary = "配置文件内容过短（不足 20 字节）。\nConfiguration file is too short (< 20 bytes).";
                return false;
            }
            if (!File.Exists(ClashPath)) {
                errorSummary = "未找到 clash-amd64.exe，无法执行配置校验（可能被安全软件误报隔离，请检查隔离区并恢复信任）。\nclash-amd64.exe not found (check antivirus quarantine).";
                return false;
            }
            CoreCompatibilityResult compat = CheckCoreCpuCompatibility(false);
            if (!compat.IsCompatible) {
                errorSummary = BuildCoreIncompatibleErrorMessage(compat);
                AppLogger.Error("TestYamlConfigWithCore.CpuCompat", "Reason=" + compat.ReasonCode + " Arch=" + compat.CoreGoAmd64 + " Detail=" + compat.DetailMessage);
                return false;
            }

            var psi = new ProcessStartInfo();
            psi.FileName = ClashPath;
            psi.Arguments = "-d \"" + ConfigDir + "\" -f \"" + yamlFilePath + "\" -t";
            psi.WorkingDirectory = BaseDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            var sb = new StringBuilder();
            using (var outDone = new ManualResetEventSlim(false))
            using (var errDone = new ManualResetEventSlim(false))
            using (var p = Process.Start(psi)) {
                if (p == null) {
                    errorSummary = "无法启动 clash-amd64.exe 执行配置校验。\nFailed to launch clash-amd64.exe for validation.";
                    return false;
                }
                p.OutputDataReceived += (s, e) => {
                    if (e.Data == null) {
                        try { outDone.Set(); } catch {}
                    } else {
                        lock (sb) { sb.AppendLine(e.Data); }
                    }
                };
                p.ErrorDataReceived += (s, e) => {
                    if (e.Data == null) {
                        try { errDone.Set(); } catch {}
                    } else {
                        lock (sb) { sb.AppendLine(e.Data); }
                    }
                };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                if (!p.WaitForExit(timeoutMs)) {
                    try { p.Kill(); } catch {}
                    errorSummary = "clash-amd64 -t 校验超时。\nclash-amd64 -t validation timed out.";
                    return false;
                }
                outDone.Wait(500);
                errDone.Wait(500);
                if (p.ExitCode == 0) return true;

                string combined;
                lock (sb) { combined = sb.ToString().Trim(); }
                if (p.ExitCode == unchecked((int)0xC000001D) || IsCpuMicroarchErrorText(combined)) {
                    CoreCompatibilityResult refreshed = CheckCoreCpuCompatibility(true);
                    if (refreshed.IsCompatible) {
                        refreshed = CacheIncompatibleFallbackResult(
                            (p.ExitCode == unchecked((int)0xC000001D)) ? "illegal_instruction" : "unsupported_cpu_probe",
                            string.IsNullOrEmpty(combined) ? ("ExitCode=0x" + p.ExitCode.ToString("X8")) : combined);
                    }
                    errorSummary = BuildCoreIncompatibleErrorMessage(refreshed);
                    return false;
                }
                errorSummary = ExtractCoreErrorMessage(combined);
                if (string.IsNullOrEmpty(errorSummary)) {
                    errorSummary = "clash-amd64 -t 校验失败（退出码 " + p.ExitCode + "）。\nclash-amd64 -t validation failed (exit code " + p.ExitCode + ").";
                }
                return false;
            }
        } catch (Exception ex) {
            AppLogger.Error("TestYamlConfigWithCore", ex);
            errorSummary = ex.Message;
            return false;
        }
    }

    private static CoreCompatibilityResult CacheIncompatibleFallbackResult(string reasonCode, string detail) {
        lock (_coreCompatLock) {
            try {
                if (File.Exists(ClashPath)) {
                    var fi = new FileInfo(ClashPath);
                    _cachedCoreCompatPath = ClashPath;
                    _cachedCoreCompatTicks = fi.LastWriteTimeUtc.Ticks;
                    _cachedCoreCompatLen = fi.Length;
                }
            } catch {}
            _cachedCoreCompatResult = new CoreCompatibilityResult {
                IsCompatible = false,
                CoreGoAmd64 = Win32.DetectCoreGoAmd64(ClashPath) ?? "",
                ReasonCode = reasonCode,
                DetailMessage = detail ?? ""
            };
            return _cachedCoreCompatResult;
        }
    }

    public static bool ValidateNativeClashYaml(string rawContent, out string errorReason) {
        errorReason = "";
        if (string.IsNullOrWhiteSpace(rawContent)) {
            errorReason = "配置内容为空，无法作为原生 Clash 配置使用。\nConfiguration content is empty.";
            return false;
        }
        string trimmed = rawContent.TrimStart('\uFEFF').Trim();
        if (trimmed.Length < 20) {
            errorReason = "下载内容过短（不足 20 字节），不是有效的 Clash 配置文件。\nDownloaded content is too short (< 20 bytes) to be a valid Clash YAML.";
            return false;
        }
        if (Regex.IsMatch(trimmed, @"(?is)^\s*(?:<!doctype|<html\b|<head\b|<title\b|<script\b)|<html[\s>]")) {
            errorReason = "订阅链接返回了网页拦截或错误页 (HTML)，请检查链接有效性或网络环境。\nThe subscription URL returned an HTML page instead of a Clash YAML config.";
            return false;
        }
        if (Regex.IsMatch(trimmed, @"(?im)^\s*(?:vmess|vless|ss|ssr|trojan|hy2|hysteria2|tuic)://")) {
            errorReason = "该链接返回的是明文节点列表而非完整 Clash YAML，原生模式仅支持 Clash YAML 配置文件。\nPlain node links are not supported; Original Mode requires a full Clash YAML config.";
            return false;
        }
        bool hasCoreSections = Regex.IsMatch(trimmed, @"(?m)^(?:proxies|proxy-providers|proxy-groups)[ \t]*:(?:[ \t#]|$|\r)");
        if (!hasCoreSections) {
            string compact = Regex.Replace(trimmed, @"\s+", "");
            if (compact.Length >= 16 && Regex.IsMatch(compact, @"^[A-Za-z0-9+/=_-]+$")) {
                errorReason = "该链接返回的是通用 Base64 节点订阅而非 Clash YAML 配置！请使用 Clash 转换参数或使用增强模式。\nBase64 subscription detected; Original Mode requires a full Clash YAML config.";
                return false;
            }
            errorReason = "下载内容缺少有效的 proxies / proxy-providers / proxy-groups 段，不是有效的 Clash YAML 配置。\nMissing valid proxies, proxy-providers, or proxy-groups sections.";
            return false;
        }
        return true;
    }

    public static string SanitizeNativeClashYaml(string rawContent) {
        if (string.IsNullOrEmpty(rawContent)) return "";
        var conflictKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "external-controller", "external-ui", "external-ui-url", "secret",
            "mixed-port", "port", "socks-port", "redir-port", "tproxy-port",
            "allow-lan", "tun"
        };
        string clean = rawContent.TrimStart('\uFEFF');
        string[] lines = clean.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        var kept = new List<string>(lines.Length);
        bool skippingBlock = false;

        for (int i = 0; i < lines.Length; i++) {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) {
                if (!skippingBlock) kept.Add("");
                continue;
            }
            string trimStart = line.TrimStart(' ', '\t');
            int indent = line.Length - trimStart.Length;
            bool isComment = trimStart.StartsWith("#");

            if (indent == 0 && !isComment && !trimStart.StartsWith("-")) {
                int colonIdx = trimStart.IndexOf(':');
                if (colonIdx > 0) {
                    string key = trimStart.Substring(0, colonIdx).Trim();
                    if (conflictKeys.Contains(key)) {
                        skippingBlock = true;
                        continue;
                    }
                }
                skippingBlock = false;
                kept.Add(line);
            } else {
                if (!skippingBlock) {
                    kept.Add(line);
                }
            }
        }
        return string.Join("\r\n", kept.ToArray()).Trim();
    }

    public static string GetOriginalUiBlock() {
        lock (SettingsXmlLock) {
            try {
                EnsureSettingsXml();
                if (File.Exists(SettingsPath)) {
                    var doc = CreateSafeXmlDocument();
                    doc.Load(SettingsPath);
                    var node = (doc.DocumentElement != null) ? doc.DocumentElement.SelectSingleNode("OriginalUi") : null;
                    if (node != null && !string.IsNullOrEmpty(node.InnerText)) {
                        return node.InnerText.Trim();
                    }
                }
            } catch {}
            return "mixed-port: 7890\r\nredir-port: 7891\r\ntproxy-port: 1536\r\nexternal-controller: 127.0.0.1:9090\r\nexternal-ui-url: \"https://github.com/Zephyruso/zashboard/releases/latest/download/dist.zip\"\r\nexternal-ui: \"./Web/Zash/\"\r\nsecret: \"\"\r\nallow-lan: true";
        }
    }

    public static XmlDocument CreateSafeXmlDocument() {
        var doc = new XmlDocument();
        doc.XmlResolver = null;
        return doc;
    }

    public static string ResolveSystemExePath(string relativeSystemPath) {
        try {
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (!string.IsNullOrEmpty(sys)) {
                string full = Path.Combine(sys, relativeSystemPath);
                if (File.Exists(full)) return full;
            }
        } catch {}
        return relativeSystemPath;
    }
    }
}
