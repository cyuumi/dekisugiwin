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

// Core process lifecycle, system proxy/WinInet, TUN/Wintun management, and DNS helpers.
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
    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern int DnsFlushResolverCache();

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO {
        public int cb;
        public string lpReserved;
        public string lpDesktop;
        public string lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        ref SECURITY_ATTRIBUTES lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    private const uint STILL_ACTIVE = 259;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private static int _lastLaunchedCorePid = 0;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    // Launches the target binary directly without wrapping in cmd.exe /c and gives it an inheritable
    // append log handle so the core survives even if the user later exits the UI while keeping core alive.
    private static bool StartHiddenProcessWithLog(
        string exePath,
        string args,
        string workingDir,
        string logFilePath,
        out IntPtr hProcess,
        out int pid,
        out int win32Error)
    {
        hProcess = IntPtr.Zero;
        pid = 0;
        win32Error = 0;
        IntPtr invalidHandle = new IntPtr(-1);
        IntPtr hLog = invalidHandle;

        try {
            var sa = new SECURITY_ATTRIBUTES {
                nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)),
                lpSecurityDescriptor = IntPtr.Zero,
                bInheritHandle = 1
            };
            // FILE_APPEND_DATA | SYNCHRONIZE (0x00100004), SHARE_READ|WRITE|DELETE (7), OPEN_ALWAYS (4)
            hLog = CreateFileW(logFilePath, 0x00100004u, 7u, ref sa, 4u, 0x80u, IntPtr.Zero);

            var si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            si.dwFlags = 0x00000001; // STARTF_USESHOWWINDOW
            si.wShowWindow = 0;      // SW_HIDE

            bool inheritHandles = false;
            if (hLog != invalidHandle && hLog != IntPtr.Zero) {
                si.dwFlags |= 0x00000100; // STARTF_USESTDHANDLES
                si.hStdInput = invalidHandle;
                si.hStdOutput = hLog;
                si.hStdError = hLog;
                inheritHandles = true;
            }

            var cmdLine = new StringBuilder("\"" + exePath + "\"" + (string.IsNullOrEmpty(args) ? "" : " " + args));
            PROCESS_INFORMATION pi;
            const uint flags = 0x08000000u | 0x00000400u; // CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT
            bool ok = CreateProcessW(
                exePath,
                cmdLine,
                IntPtr.Zero,
                IntPtr.Zero,
                inheritHandles,
                flags,
                IntPtr.Zero,
                workingDir,
                ref si,
                out pi);

            if (!ok) {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            hProcess = pi.hProcess;
            pid = pi.dwProcessId;
            return true;
        } finally {
            if (hLog != invalidHandle && hLog != IntPtr.Zero) {
                CloseHandle(hLog);
            }
        }
    }

    private static string ReadLogTail(string logFile, int maxLines = 5) {
        try {
            if (!File.Exists(logFile)) return "";
            var lines = new List<string>();
            using (var fs = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8)) {
                string line;
                while ((line = sr.ReadLine()) != null) {
                    lines.Add(line);
                }
            }
            if (lines.Count == 0) return "";
            int take = Math.Min(lines.Count, maxLines);
            var sb = new StringBuilder();
            for (int j = lines.Count - take; j < lines.Count; j++) {
                sb.AppendLine(lines[j]);
            }
            return sb.ToString().Trim();
        } catch (Exception ex) {
            AppLogger.Error("ReadLogTail", ex);
            return "";
        }
    }

    public static void FlushDns() {
        try { DnsFlushResolverCache(); } catch {}
    }

    public static void RefreshWinInet() {
        WinInetHelper.Refresh();
    }

    public static readonly string ProxyBypassList = "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*;*.local;*.lan;*.msftconnecttest.com;*.msftncsi.com;captive.apple.com;connectivitycheck.gstatic.com;detectportal.firefox.com;nmcheck.gnome.org;*.neverssl.com;neverssl.com;<local>";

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

    public static CoreCompatibilityResult CheckCoreCpuCompatibilityForPath(string exePath) {
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) {
            return new CoreCompatibilityResult {
                IsCompatible = true,
                CoreGoAmd64 = "",
                ReasonCode = "core_missing",
                DetailMessage = ""
            };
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

    public static string BuildCoreIncompatibleDialogMessage(CoreCompatibilityResult compat) {
        string arch = ResolveCompatArchLabel(compat);
        return "当前电脑 CPU 不支持标准版内核所需的指令集（GOAMD64=" + arch + " / AVX2），代理核心无法运行。\n\n" +
               "请改用「兼容版」安装包：\n" +
               "dekisugiwin-*-compatible.zip（内置 GOAMD64=v1 无 AVX2 内核）\n\n" +
               "是否立即在浏览器中打开发布页下载兼容版？\n\n" +
               "Your CPU does not support the instruction set required by the Standard core (GOAMD64=" + arch + " / AVX2), so the proxy core cannot run.\n" +
               "Please download the Compatible build (dekisugiwin-*-compatible.zip, GOAMD64=v1).\n" +
               "Open the Releases download page now?";
    }

    public static string BuildCoreIncompatibleErrorMessage(CoreCompatibilityResult compat) {
        string arch = ResolveCompatArchLabel(compat);
        return "当前电脑 CPU 不支持标准版内核所需的指令集（GOAMD64=" + arch + " / AVX2），代理核心无法运行。\r\n" +
               "请前往发布页下载兼容版安装包：dekisugiwin-*-compatible.zip（内置 GOAMD64=v1 无 AVX2 内核）。\r\n\r\n" +
               "Your CPU does not support the instruction set required by the Standard core (GOAMD64=" + arch + " / AVX2).\r\n" +
               "Please download the Compatible build (dekisugiwin-*-compatible.zip, GOAMD64=v1) from GitHub Releases.";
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
                errorSummary = "未找到 clash-amd64.exe，无法执行配置校验。\nclash-amd64.exe not found.";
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

    private static DateTime _lastCheckTime = DateTime.MinValue;
    private static bool _lastCheckResult = false;
    private static readonly object _checkLock = new object();

    private static string TryGetProcessImagePath(Process p) {
        if (p == null) return "";
        IntPtr hProc = IntPtr.Zero;
        try {
            hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
            if (hProc != IntPtr.Zero) {
                var sb = new StringBuilder(512);
                uint cap = (uint)sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref cap) && cap > 0) {
                    return sb.ToString();
                }
            }
        } catch {
        } finally {
            if (hProc != IntPtr.Zero) {
                try { CloseHandle(hProc); } catch {}
            }
        }
        try {
            return (p.MainModule != null) ? (p.MainModule.FileName ?? "") : "";
        } catch {
            return "";
        }
    }

    private static List<Process> FindOwnCoreProcesses() {
        var matched = new List<Process>();
        string expectedFull = "";
        try { expectedFull = Path.GetFullPath(ClashPath); } catch { expectedFull = ClashPath ?? ""; }

        Process[] all = null;
        try {
            all = Process.GetProcessesByName("clash-amd64");
            if (all == null) return matched;
            for (int i = 0; i < all.Length; i++) {
                Process p = all[i];
                if (p == null) continue;
                bool keep = false;
                try {
                    string img = TryGetProcessImagePath(p);
                    if (!string.IsNullOrEmpty(img) && !string.IsNullOrEmpty(expectedFull)) {
                        string imgFull = img;
                        try { imgFull = Path.GetFullPath(img); } catch {}
                        keep = string.Equals(imgFull, expectedFull, StringComparison.OrdinalIgnoreCase);
                    } else if (_lastLaunchedCorePid > 0 && p.Id == _lastLaunchedCorePid) {
                        keep = true;
                    }
                } catch {}
                if (keep) {
                    matched.Add(p);
                } else {
                    try { p.Dispose(); } catch {}
                }
            }
        } catch {
            if (all != null) {
                for (int i = 0; i < all.Length; i++) {
                    if (all[i] != null && !matched.Contains(all[i])) {
                        try { all[i].Dispose(); } catch {}
                    }
                }
            }
        }
        return matched;
    }

    public static bool IsCoreRunning() {
        lock (_checkLock) {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastCheckTime).TotalMilliseconds < 150) {
                return _lastCheckResult;
            }
            List<Process> procs = null;
            try {
                procs = FindOwnCoreProcesses();
                bool running = (procs != null && procs.Count > 0);
                _lastCheckTime = now;
                _lastCheckResult = running;
                return running;
            } catch {
                return false;
            } finally {
                if (procs != null) {
                    for (int i = 0; i < procs.Count; i++) {
                        try { procs[i].Dispose(); } catch {}
                    }
                }
            }
        }
    }

    public static bool IsLocalOrInvalidProxyServer(string proxyServer) {
        if (string.IsNullOrWhiteSpace(proxyServer)) return true;
        string[] parts = proxyServer.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++) {
            string seg = parts[i].Trim();
            if (string.IsNullOrEmpty(seg)) continue;
            int eqIdx = seg.IndexOf('=');
            if (eqIdx > 0) {
                seg = seg.Substring(eqIdx + 1).Trim();
            }
            string lower = seg.ToLowerInvariant();
            bool isLocal =
                lower == "127.0.0.1" || lower.StartsWith("127.0.0.1:", StringComparison.Ordinal) ||
                lower == "localhost" || lower.StartsWith("localhost:", StringComparison.Ordinal) ||
                lower == "[::1]" || lower.StartsWith("[::1]:", StringComparison.Ordinal) ||
                lower == "0.0.0.0" || lower.StartsWith("0.0.0.0:", StringComparison.Ordinal);
            if (!isLocal) return false;
        }
        return true;
    }

    private static void TrySaveOriginalSystemProxyToSettings(int enable, string server, string ovr) {
        lock (SettingsXmlLock) {
            try {
                EnsureSettingsXml();
                var doc = CreateSafeXmlDocument();
                doc.Load(SettingsPath);
                var root = doc.DocumentElement;
                if (root == null) return;
                if (root.SelectSingleNode("SavedSystemProxy") != null) return;
                var el = doc.CreateElement("SavedSystemProxy");
                el.SetAttribute("Enable", enable == 1 ? "1" : "0");
                el.SetAttribute("Server", server ?? "");
                el.SetAttribute("Override", ovr ?? "");
                root.AppendChild(el);
                doc.Save(SettingsPath);
            } catch {}
        }
    }

    private static bool TryPopSavedSystemProxyFromSettings(out int enable, out string server, out string ovr) {
        enable = 0;
        server = "";
        ovr = "";
        lock (SettingsXmlLock) {
            try {
                if (!File.Exists(SettingsPath)) return false;
                var doc = CreateSafeXmlDocument();
                doc.Load(SettingsPath);
                var root = doc.DocumentElement;
                if (root == null) return false;
                var el = root.SelectSingleNode("SavedSystemProxy") as XmlElement;
                if (el == null) return false;
                enable = (el.GetAttribute("Enable") == "1") ? 1 : 0;
                server = el.GetAttribute("Server") ?? "";
                ovr = el.GetAttribute("Override") ?? "";
                root.RemoveChild(el);
                doc.Save(SettingsPath);
                return true;
            } catch {
                return false;
            }
        }
    }

    public static void SetSystemProxy(bool enable) {
        try {
            bool restoredExternalProxy = false;
            int restoredEnableBit = 0;
            using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true)) {
                if (rk != null) {
                    if (enable) {
                        object oEn = rk.GetValue("ProxyEnable");
                        int curEn = (oEn is int) ? (int)oEn : 0;
                        string curSrv = rk.GetValue("ProxyServer") as string ?? "";
                        string curOvr = rk.GetValue("ProxyOverride") as string ?? "";
                        if (!IsLocalOrInvalidProxyServer(curSrv) ||
                            (!string.IsNullOrEmpty(curOvr) && !string.Equals(curOvr, ProxyBypassList, StringComparison.Ordinal))) {
                            TrySaveOriginalSystemProxyToSettings(curEn, curSrv, curOvr);
                        }
                        int port = GetConfiguredProxyPort();
                        rk.SetValue("ProxyServer", "127.0.0.1:" + port, RegistryValueKind.String);
                        rk.SetValue("ProxyOverride", ProxyBypassList, RegistryValueKind.String);
                        rk.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
                    } else {
                        int bakEn;
                        string bakSrv;
                        string bakOvr;
                        if (TryPopSavedSystemProxyFromSettings(out bakEn, out bakSrv, out bakOvr) &&
                            (string.IsNullOrEmpty(bakSrv) || !IsLocalOrInvalidProxyServer(bakSrv))) {
                            restoredExternalProxy = true;
                            restoredEnableBit = bakEn;
                            rk.SetValue("ProxyEnable", bakEn, RegistryValueKind.DWord);
                            if (string.IsNullOrEmpty(bakSrv)) {
                                try { rk.DeleteValue("ProxyServer", false); } catch {}
                            } else {
                                rk.SetValue("ProxyServer", bakSrv, RegistryValueKind.String);
                            }
                            if (string.IsNullOrEmpty(bakOvr)) {
                                try { rk.DeleteValue("ProxyOverride", false); } catch {}
                            } else {
                                rk.SetValue("ProxyOverride", bakOvr, RegistryValueKind.String);
                            }
                        } else {
                            rk.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                            try { rk.DeleteValue("ProxyOverride", false); } catch {}
                            try { rk.DeleteValue("ProxyServer", false); } catch {}
                        }
                    }
                }
            }
            try {
                using (RegistryKey ck = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings\Connections", true)) {
                    if (ck != null) {
                        bool setProxyBit = enable || (restoredExternalProxy && restoredEnableBit == 1);
                        string[] connNames = new string[] { "DefaultConnectionSettings", "SavedLegacySettings" };
                        for (int i = 0; i < connNames.Length; i++) {
                            byte[] val = ck.GetValue(connNames[i]) as byte[];
                            if (val != null && val.Length >= 9) {
                                if (setProxyBit) {
                                    val[8] = (byte)(val[8] | 2);
                                } else {
                                    val[8] = (byte)(val[8] & ~2);
                                }
                                ck.SetValue(connNames[i], val, RegistryValueKind.Binary);
                            }
                        }
                    }
                }
            } catch {}
            RefreshWinInet();
            FlushDns();
            if (!enable && IsCoreRunning()) {
                ThreadPool.QueueUserWorkItem(_ => {
                    try {
                        int cPort = GetConfiguredControllerPort();
                        CoreApiHelper.CloseAllConnections(cPort.ToString());
                    } catch {}
                });
            }
        } catch (Exception ex) {
            AppLogger.Error("SetSystemProxy(" + enable + ")", ex);
        }
    }

    public static void HealOrphanSystemProxy() {
        try {
            using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false)) {
                if (rk == null) return;
                object oEnable = rk.GetValue("ProxyEnable");
                int pEnable = (oEnable is int) ? (int)oEnable : 0;
                string pServer = rk.GetValue("ProxyServer") as string ?? "";
                string pOverride = rk.GetValue("ProxyOverride") as string ?? "";
                bool isLocal = !string.IsNullOrEmpty(pServer) && IsLocalOrInvalidProxyServer(pServer);
                bool hasBypass = (pOverride == ProxyBypassList);

                if (!IsCoreRunning()) {
                    if ((pEnable == 1 && isLocal) || (pEnable != 1 && (isLocal || hasBypass))) {
                        SetSystemProxy(false);
                    }
                } else {
                    if (pEnable == 1 && isLocal && !hasBypass) {
                        SetSystemProxy(true);
                    } else if (pEnable != 1 && (isLocal || hasBypass)) {
                        SetSystemProxy(false);
                    }
                }
            }
        } catch {}
    }

    public static bool StartCoreProcess(out string errorMessage) {
        errorMessage = "";
        try {
            if (!File.Exists(ClashPath)) {
                errorMessage = "未找到核心执行文件：\r\n" + ClashPath + "\r\n\r\nclash-amd64.exe not found!";
                return false;
            }
            CoreCompatibilityResult compat = CheckCoreCpuCompatibility(false);
            if (!compat.IsCompatible) {
                errorMessage = BuildCoreIncompatibleErrorMessage(compat);
                AppLogger.Error("StartCoreProcess.CpuCompat", "Reason=" + compat.ReasonCode + " Arch=" + compat.CoreGoAmd64 + " Detail=" + compat.DetailMessage);
                return false;
            }
            string geoip = Path.Combine(ConfigDir, "geoip.metadb");
            string geosite = Path.Combine(ConfigDir, "GeoSite.dat");
            if (!File.Exists(geoip) || !File.Exists(geosite)) {
                errorMessage = "缺少核心数据库文件 (geoip.metadb 或 GeoSite.dat)！\r\n请确认文件存在后再启动代理。\r\n\r\nRequired database files are missing!";
                return false;
            }

            bool isNative = (GetRunMode() == "native");
            if (isNative) {
                if (!File.Exists(NativeConfigPath) || new FileInfo(NativeConfigPath).Length < 20) {
                    isNative = false;
                    SetRunMode("custom");
                }
            }

            string baseCfgPath = isNative ? NativeConfigPath : ConfigPath;
            string effectiveCfgPath = baseCfgPath;
            bool hasOverride = HasActiveOverrides();
            if (hasOverride) {
                string mergeErr;
                if (!EnsureRuntimeConfigForBase(baseCfgPath, out effectiveCfgPath, out mergeErr)) {
                    errorMessage = mergeErr + "\r\n\r\n请前往左侧【高级 / Advanced】检查或重置覆写配置。";
                    AppLogger.Error("StartCoreProcess.OverrideMerge", errorMessage);
                    return false;
                }
            } else {
                try { if (File.Exists(RuntimeConfigPath)) File.Delete(RuntimeConfigPath); } catch {}
            }

            if (!Directory.Exists(LogDir)) Directory.CreateDirectory(LogDir);
            try {
                var dirInfo = new DirectoryInfo(LogDir);
                FileInfo[] files = dirInfo.GetFiles("clash_*.log");
                Array.Sort(files, delegate(FileInfo a, FileInfo b) {
                    return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                });
                for (int i = 10; i < files.Length; i++) {
                    try { files[i].Delete(); } catch {}
                }
            } catch {}

            string logFile = Path.Combine(LogDir, "clash_" + DateTime.Now.ToString("yyyyMMddHHmm") + ".log");

            bool started = false;
            IntPtr hProc = IntPtr.Zero;
            int launchedPid = 0;
            uint? exitedCode = null;
            try {
                if (!IsCoreRunning()) {
                    string args = (hasOverride || isNative)
                        ? ("-d \"" + ConfigDir + "\" -f \"" + effectiveCfgPath + "\"")
                        : ("-d \"" + ConfigDir + "\"");
                    int win32Err;
                    if (!StartHiddenProcessWithLog(ClashPath, args, BaseDir, logFile, out hProc, out launchedPid, out win32Err)) {
                        string winErrMsg = new System.ComponentModel.Win32Exception(win32Err).Message;
                        AppLogger.Error("StartCoreProcess", "CreateProcessW failed (" + win32Err + "): " + winErrMsg);
                        errorMessage = "启动核心进程失败 (Win32 " + win32Err + ")：\r\n" + winErrMsg;
                        return false;
                    }
                    _lastLaunchedCorePid = launchedPid;
                    lock (_checkLock) {
                        _lastCheckTime = DateTime.MinValue;
                    }
                }

                // Wait for core to stabilize; exit early if the launched process terminates
                for (int i = 0; i < 20; i++) {
                    if (hProc != IntPtr.Zero) {
                        uint exitCode;
                        if (GetExitCodeProcess(hProc, out exitCode) && exitCode != STILL_ACTIVE) {
                            exitedCode = exitCode;
                            started = false;
                            break;
                        }
                        if (IsCoreRunning()) {
                            Thread.Sleep(600);
                            if (GetExitCodeProcess(hProc, out exitCode) && exitCode == STILL_ACTIVE) {
                                started = true;
                            } else if (exitCode != STILL_ACTIVE) {
                                exitedCode = exitCode;
                            }
                            break;
                        }
                    } else if (IsCoreRunning()) {
                        Thread.Sleep(600);
                        if (IsCoreRunning()) {
                            started = true;
                            break;
                        }
                    }
                    Thread.Sleep(150);
                }
            } finally {
                if (hProc != IntPtr.Zero) {
                    CloseHandle(hProc);
                }
            }

            if (started) {
                bool tun = GetRealTunStatus();
                if (tun) {
                    SetSystemProxy(false);
                } else {
                    SetSystemProxy(true);
                }
                return true;
            } else {
                string errTail = ReadLogTail(logFile, 5);
                if ((exitedCode.HasValue && exitedCode.Value == 0xC000001Du) || IsCpuMicroarchErrorText(errTail)) {
                    CoreCompatibilityResult refreshed = CheckCoreCpuCompatibility(true);
                    if (refreshed.IsCompatible) {
                        refreshed = CacheIncompatibleFallbackResult(
                            (exitedCode.HasValue && exitedCode.Value == 0xC000001Du) ? "illegal_instruction" : "unsupported_cpu_probe",
                            string.IsNullOrEmpty(errTail) ? ("ExitCode=0x" + exitedCode.Value.ToString("X8")) : errTail);
                    }
                    errorMessage = BuildCoreIncompatibleErrorMessage(refreshed);
                } else if (string.IsNullOrEmpty(errTail)) {
                    errorMessage = "代理内核未能成功启动，可能是端口冲突或配置存在语法错误。\r\nCore failed to start (check port conflict or config syntax).";
                } else {
                    errorMessage = errTail;
                }
                AppLogger.Error("StartCoreProcess", errorMessage);
                return false;
            }
        } catch (Exception ex) {
            AppLogger.Error("StartCoreProcess", ex);
            errorMessage = ex.Message;
            return false;
        }
    }

    public static bool? ParseTunEnabledFromConfigsJson(string cfgJson) {
        if (string.IsNullOrEmpty(cfgJson)) return null;
        try {
            Match m = Regex.Match(cfgJson, @"(?i)""tun""\s*:\s*\{[^}]*?""enable""\s*:\s*(true|false)");
            if (m.Success) {
                return (m.Groups[1].Value.ToLowerInvariant() == "true");
            }
        } catch {}
        return null;
    }

    public static bool? QueryLiveTunState(int controllerPort, int timeoutMs = 300) {
        try {
            string cfgJson = CoreApiHelper.HttpGet("http://127.0.0.1:" + controllerPort + "/configs", timeoutMs);
            return ParseTunEnabledFromConfigsJson(cfgJson);
        } catch {}
        return null;
    }

    private static bool IsTunEnabledInConfigFile() {
        try {
            string active = GetEffectiveReadableConfigPath();
            if (File.Exists(active)) {
                string content = File.ReadAllText(active, Encoding.UTF8);
                Match m = Regex.Match(content, @"(?m)^tun:\s*\r?\n((?:[ \t]+.*\r?\n?)*)");
                if (m.Success) {
                    Match em = Regex.Match(m.Groups[1].Value, @"(?im)^[ \t]*enable:\s*(true|false)\b");
                    if (em.Success) {
                        return (em.Groups[1].Value.ToLowerInvariant() == "true");
                    }
                }
            }
        } catch {}
        return false;
    }

    public static void StopCoreProcess(bool skipDelayedDnsFlush = false) {
        List<Process> procs = null;
        try {
            procs = FindOwnCoreProcesses();
            bool hadCoreRunning = (procs != null && procs.Count > 0);
            bool wasTun = false;

            if (hadCoreRunning) {
                int cPort = GetConfiguredControllerPort();
                string cPortStr = cPort.ToString();
                bool? liveTun = QueryLiveTunState(cPort, 300);
                wasTun = liveTun.HasValue ? liveTun.Value : IsTunEnabledInConfigFile();

                if (liveTun == true) {
                    // Disable TUN via API before process termination so Wintun ("Meta") adapter,
                    // default routes, and virtual DNS release cleanly instead of racing OS NLA.
                    bool patched = CoreApiHelper.TryPatchTun(false, cPortStr, 700);
                    CoreApiHelper.CloseAllConnections(cPortStr, 400);
                    if (patched) {
                        for (int waitIdx = 0; waitIdx < 8; waitIdx++) {
                            if (QueryLiveTunState(cPort, 150) != true) break;
                            Thread.Sleep(50);
                        }
                        // Allow brief OS settle window for Wintun adapter & route table removal.
                        Thread.Sleep(200);
                    }
                } else if (liveTun == false) {
                    CoreApiHelper.CloseAllConnections(cPortStr, 350);
                }
            }

            if (procs != null) {
                for (int i = 0; i < procs.Count; i++) {
                    try {
                        if (!procs[i].HasExited) {
                            procs[i].Kill();
                        }
                        procs[i].WaitForExit(800);
                    } catch {}
                    try { procs[i].Dispose(); } catch {}
                }
                procs = null;
            }

            lock (_checkLock) {
                _lastCheckTime = DateTime.MinValue;
                _lastCheckResult = false;
            }

            SetSystemProxy(false);

            if (hadCoreRunning && !skipDelayedDnsFlush) {
                if (wasTun) {
                    // Synchronous follow-up flush protects CLI -stop / app exit before process termination.
                    Thread.Sleep(250);
                    FlushDns();
                } else {
                    // Immediate synchronous flush for non-TUN stop / exit paths (millisecond cost).
                    FlushDns();
                }
                bool capturedWasTun = wasTun;
                ThreadPool.QueueUserWorkItem(_ => {
                    try {
                        Thread.Sleep(capturedWasTun ? 800 : 400);
                        if (!IsCoreRunning()) {
                            FlushDns();
                        }
                    } catch {}
                });
            }
        } catch (Exception ex) {
            AppLogger.Error("StopCoreProcess", ex);
        } finally {
            if (procs != null) {
                for (int i = 0; i < procs.Count; i++) {
                    try { procs[i].Dispose(); } catch {}
                }
            }
        }
    }

    public static bool RestartCoreProcess(out string errorMessage) {
        StopCoreProcess(true);
        Thread.Sleep(150);
        return StartCoreProcess(out errorMessage);
    }

    public static bool IsTunConfiguredForNextStart() {
        return IsTunEnabledInConfigFile();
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

    private static string ResolveNetshPath() {
        return ResolveSystemExePath("netsh.exe");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_IPINTERFACE_ROW {
        public ushort Family;
        public ushort Pad1;
        public uint Pad2;
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public uint MaxReassemblySize;
        public ulong InterfaceIdentifier;
        public uint MinRouterAdvertisementInterval;
        public uint MaxRouterAdvertisementInterval;
        public byte AdvertisingEnabled;
        public byte ForwardingEnabled;
        public byte WeakHostSend;
        public byte WeakHostReceive;
        public byte UseAutomaticMetric;
        public byte UseNeighborUnreachabilityDetection;
        public byte ManagedAddressConfigurationSupported;
        public byte OtherStatefulConfigurationSupported;
        public byte AdvertiseDefaultRoute;
        public byte Pad3;
        public ushort Pad4;
        public uint RouterDiscoveryBehavior;
        public uint DadTransmits;
        public uint BaseReachableTime;
        public uint RetransmitTime;
        public uint PathMtuDiscoveryTimeout;
        public uint LinkLocalAddressBehavior;
        public uint LinkLocalAddressTimeout;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public uint[] ZoneIndices;
        public uint SitePrefixLength;
        public uint Metric;
        public uint NlMtu;
        public byte Connected;
        public byte SupportsWakeUpPatterns;
        public byte SupportsNeighborDiscovery;
        public byte SupportsRouterDiscovery;
        public uint ReachableTime;
        public byte TransmitOffload;
        public byte ReceiveOffload;
        public byte DisableDefaultRoutes;
        public byte Pad5;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint InitializeIpInterfaceEntry(ref MIB_IPINTERFACE_ROW row);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetIpInterfaceEntry(ref MIB_IPINTERFACE_ROW row);

    private static bool? QueryIpv4ForwardingNative(int ifIndex) {
        try {
            var row = new MIB_IPINTERFACE_ROW();
            row.ZoneIndices = new uint[16];
            InitializeIpInterfaceEntry(ref row);
            row.Family = 2; // AF_INET
            row.InterfaceIndex = (uint)ifIndex;
            if (GetIpInterfaceEntry(ref row) == 0) {
                return (row.ForwardingEnabled != 0);
            }
        } catch {}
        return null;
    }

    private static string DecodeProcessBytes(byte[] raw) {
        if (raw == null || raw.Length == 0) return "";
        try {
            return new UTF8Encoding(false, true).GetString(raw).Trim();
        } catch {
            try {
                return Encoding.Default.GetString(raw).Trim();
            } catch {
                return "";
            }
        }
    }

    private static byte[] DrainStream(Stream s) {
        if (s == null) return new byte[0];
        using (var ms = new MemoryStream()) {
            byte[] buf = new byte[4096];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0) {
                ms.Write(buf, 0, n);
            }
            return ms.ToArray();
        }
    }

    private static bool RunNetshHidden(string args, int timeoutMs, out int exitCode, out string output) {
        exitCode = -1;
        output = "";
        try {
            var psi = new ProcessStartInfo();
            psi.FileName = ResolveNetshPath();
            psi.Arguments = args;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;

            byte[] outBytes = null;
            byte[] errBytes = null;
            using (var outDone = new ManualResetEventSlim(false))
            using (var errDone = new ManualResetEventSlim(false))
            using (var p = Process.Start(psi)) {
                if (p == null) return false;
                Stream outStream = p.StandardOutput.BaseStream;
                Stream errStream = p.StandardError.BaseStream;
                ThreadPool.QueueUserWorkItem(_ => {
                    try { outBytes = DrainStream(outStream); }
                    catch {}
                    finally { try { outDone.Set(); } catch {} }
                });
                ThreadPool.QueueUserWorkItem(_ => {
                    try { errBytes = DrainStream(errStream); }
                    catch {}
                    finally { try { errDone.Set(); } catch {} }
                });
                if (!p.WaitForExit(timeoutMs)) {
                    try { p.Kill(); } catch {}
                    outDone.Wait(200);
                    errDone.Wait(200);
                    string pOut = DecodeProcessBytes(outBytes);
                    string pErr = DecodeProcessBytes(errBytes);
                    output = string.IsNullOrEmpty(pErr) ? pOut : (string.IsNullOrEmpty(pOut) ? pErr : (pOut + "\r\n" + pErr));
                    return false;
                }
                outDone.Wait(300);
                errDone.Wait(300);
                exitCode = p.ExitCode;
                string sOut = DecodeProcessBytes(outBytes);
                string sErr = DecodeProcessBytes(errBytes);
                output = string.IsNullOrEmpty(sErr) ? sOut : (string.IsNullOrEmpty(sOut) ? sErr : (sOut + "\r\n" + sErr));
                return true;
            }
        } catch (Exception ex) {
            output = ex.Message;
            return false;
        }
    }

    private static bool QueryInterfaceIpv4Forwarding(int ifIndex) {
        bool? nativeFwd = QueryIpv4ForwardingNative(ifIndex);
        if (nativeFwd.HasValue) return nativeFwd.Value;

        int code;
        string netshOut;
        if (RunNetshHidden("interface ipv4 show interface " + ifIndex, 2000, out code, out netshOut) && code == 0) {
            return Regex.IsMatch(netshOut ?? "", @"(?im)^\s*(?:Forwarding|转发|轉發)\s*:\s*(?:enabled|已启用|已啟用)\b");
        }
        return false;
    }

    /// <summary>
    /// Detects active gateway or loopback IPv4 interfaces with IPv4 forwarding enabled, which can cause Mihomo TUN loopback storms on Windows.
    /// </summary>
    public static List<KeyValuePair<int, string>> DetectConflictingIpv4ForwardingInterfaces() {
        var result = new List<KeyValuePair<int, string>>();
        var seenIdx = new HashSet<int>();
        try {
            NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
            for (int i = 0; i < nics.Length; i++) {
                NetworkInterface ni = nics[i];
                if (ni == null || ni.OperationalStatus != OperationalStatus.Up) continue;
                string name = (ni.Name ?? "").Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (name.Equals("Meta", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("vgate", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("utun", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                bool isLoopback = (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback);
                bool hasIpv4Gateway = false;
                int ifIndex = -1;
                try {
                    if (!ni.Supports(NetworkInterfaceComponent.IPv4)) continue;
                    IPInterfaceProperties ipProps = ni.GetIPProperties();
                    if (ipProps == null) continue;
                    IPv4InterfaceProperties v4Props = ipProps.GetIPv4Properties();
                    if (v4Props == null) continue;
                    ifIndex = v4Props.Index;
                    if (!isLoopback) {
                        GatewayIPAddressInformationCollection gws = ipProps.GatewayAddresses;
                        if (gws != null) {
                            for (int g = 0; g < gws.Count; g++) {
                                GatewayIPAddressInformation gw = gws[g];
                                if (gw != null && gw.Address != null &&
                                    gw.Address.AddressFamily == AddressFamily.InterNetwork &&
                                    !IPAddress.Any.Equals(gw.Address)) {
                                    hasIpv4Gateway = true;
                                    break;
                                }
                            }
                        }
                    }
                } catch {
                    continue;
                }
                if ((!isLoopback && !hasIpv4Gateway) || ifIndex < 0 || !seenIdx.Add(ifIndex)) continue;

                if (QueryInterfaceIpv4Forwarding(ifIndex)) {
                    result.Add(new KeyValuePair<int, string>(ifIndex, name));
                }
            }
        } catch (Exception ex) {
            AppLogger.Error("DetectConflictingIpv4ForwardingInterfaces", ex);
        }
        return result;
    }

    /// <summary>
    /// Detects all IPv4 interfaces (both Up and Down) with IPv4 forwarding enabled, excluding virtual tunnel adapters (Meta/vgate*/utun*).
    /// </summary>
    public static List<KeyValuePair<int, string>> DetectAllIpv4ForwardingInterfaces() {
        var result = new List<KeyValuePair<int, string>>();
        var seenIdx = new HashSet<int>();
        try {
            NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
            for (int i = 0; i < nics.Length; i++) {
                NetworkInterface ni = nics[i];
                if (ni == null) continue;
                string name = (ni.Name ?? "").Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (name.Equals("Meta", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("vgate", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("utun", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                int ifIndex = -1;
                try {
                    if (!ni.Supports(NetworkInterfaceComponent.IPv4)) continue;
                    IPInterfaceProperties ipProps = ni.GetIPProperties();
                    if (ipProps == null) continue;
                    IPv4InterfaceProperties v4Props = ipProps.GetIPv4Properties();
                    if (v4Props == null) continue;
                    ifIndex = v4Props.Index;
                } catch {
                    continue;
                }
                if (ifIndex < 0 || !seenIdx.Add(ifIndex)) continue;

                if (QueryInterfaceIpv4Forwarding(ifIndex)) {
                    result.Add(new KeyValuePair<int, string>(ifIndex, name));
                }
            }
        } catch (Exception ex) {
            AppLogger.Error("DetectAllIpv4ForwardingInterfaces", ex);
        }
        return result;
    }

    public static void RepairNetworkConflicts(bool disableForwarding, out string summary, out bool hadError) {
        hadError = false;
        var lines = new List<string>();
        try {
            if (disableForwarding) {
                List<KeyValuePair<int, string>> fwdIfs = DetectConflictingIpv4ForwardingInterfaces();
                if (fwdIfs.Count > 0) {
                    string errDetail;
                    if (DisableIpv4Forwarding(fwdIfs, out errDetail)) {
                        var names = new List<string>();
                        foreach (var item in fwdIfs) names.Add(item.Value + " (#" + item.Key + ")");
                        lines.Add("• 已关闭 IPv4 转发 / Disabled IPv4 forwarding: " + string.Join(", ", names.ToArray()));
                    } else {
                        hadError = true;
                        lines.Add("• 部分网卡关闭转发失败 / Failed on some adapters:\n" + errDetail);
                    }
                } else {
                    lines.Add("• 未发现开启 IPv4 转发的冲突网卡 / No forwarding-enabled adapters found");
                }
            }

            FlushDns();
            lines.Add("• 已刷新系统 DNS 缓存 / Flushed system DNS cache");

            if (IsCoreRunning()) {
                int cPort = GetConfiguredControllerPort();
                CoreApiHelper.CloseAllConnections(cPort.ToString(), 2000);
                lines.Add("• 已断开旧有活动连接 / Closed existing active connections");

                bool tun = GetRealTunStatus();
                SetSystemProxy(!tun);
                lines.Add(tun
                    ? "• 当前为 TUN 模式，已确保系统代理关闭 / TUN active, system proxy ensured off"
                    : "• 已重新校准系统代理与局域网绕过规则 / Recalibrated system proxy & bypass list");
            } else {
                HealOrphanSystemProxy();
                lines.Add("• 核心未运行，已检查并清理残留系统代理 / Core stopped, checked orphan system proxy");
            }
        } catch (Exception ex) {
            hadError = true;
            AppLogger.Error("RepairNetworkConflicts", ex);
            lines.Add("• 修复异常 / Error: " + ex.Message);
        }
        summary = string.Join("\n", lines.ToArray());
    }

    /// <summary>
    /// Disables IPv4 forwarding on the specified interfaces via netsh.
    /// </summary>
    public static bool DisableIpv4Forwarding(IEnumerable<KeyValuePair<int, string>> interfaces, out string errorDetail) {
        errorDetail = "";
        if (interfaces == null) return true;
        var errors = new List<string>();
        foreach (KeyValuePair<int, string> item in interfaces) {
            int code;
            string output;
            bool ran = RunNetshHidden("interface ipv4 set interface " + item.Key + " forwarding=disabled", 3000, out code, out output);
            if (!ran || code != 0) {
                string msg = string.IsNullOrEmpty(output) ? ("exit code " + code) : output;
                errors.Add(item.Value + " (#" + item.Key + "): " + msg);
            }
        }
        if (errors.Count > 0) {
            errorDetail = string.Join("\r\n", errors.ToArray());
            AppLogger.Error("DisableIpv4Forwarding", errorDetail);
            return false;
        }
        return true;
    }

    public static bool ReloadCoreConfig(string path, out string error) {
        return ReloadCoreConfig(path, out error, false);
    }

    public static bool ReloadCoreConfig(string path, out string error, bool force) {
        error = "";
        if (!IsCoreRunning()) {
            error = "Core process clash-amd64 is not running";
            return false;
        }
        string targetPath = path;
        bool isBaseTarget = string.IsNullOrEmpty(path)
            || string.Equals(path, ConfigPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, NativeConfigPath, StringComparison.OrdinalIgnoreCase);
        if (isBaseTarget && HasActiveOverrides()) {
            string baseCfg = string.IsNullOrEmpty(path) ? GetActiveBaseConfigPath() : path;
            string effPath;
            string mergeErr;
            if (!EnsureRuntimeConfigForBase(baseCfg, out effPath, out mergeErr)) {
                error = mergeErr;
                return false;
            }
            targetPath = effPath;
        }
        int cPort = GetConfiguredControllerPort();
        return CoreApiHelper.ReloadConfig(targetPath, out error, cPort.ToString(), force);
    }

    public static bool SetCoreTun(bool enable) {
        if (!IsCoreRunning()) return false;
        int cPort = GetConfiguredControllerPort();
        CoreApiHelper.PatchTun(enable, cPort.ToString());
        return true;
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

    public static bool GetRealTunStatus() {
        if (IsCoreRunning()) {
            bool? liveTun = QueryLiveTunState(GetConfiguredControllerPort(), 300);
            if (liveTun.HasValue) return liveTun.Value;
        }
        return IsTunEnabledInConfigFile();
    }

    public static string UpdateYamlTunEnable(string yamlContent, bool enable, string settingsPath) {
        string enableStr = enable.ToString().ToLowerInvariant();
        Match m = Regex.Match(yamlContent, @"(?m)^tun:\s*\r?\n((?:[ \t]+.*\r?\n?)*)");
        if (m.Success) {
            string tunBody = m.Groups[1].Value;
            if (Regex.IsMatch(tunBody, @"(?im)^([ \t]*enable:\s*)(true|false)\b")) {
                string newTunBody = Regex.Replace(tunBody, @"(?im)^([ \t]*enable:\s*)(true|false)\b", "${1}" + enableStr);
                string newTunFull = "tun:\r\n" + newTunBody;
                return new Regex(@"(?m)^tun:\s*\r?\n(?:[ \t]+.*\r?\n?)*").Replace(yamlContent, newTunFull, 1);
            } else {
                string newTunFull = "tun:\r\n  enable: " + enableStr + "\r\n" + tunBody;
                return new Regex(@"(?m)^tun:\s*\r?\n(?:[ \t]+.*\r?\n?)*").Replace(yamlContent, newTunFull, 1);
            }
        } else {
            string tunBlock = "";
            if (!string.IsNullOrEmpty(settingsPath)) {
                lock (SettingsXmlLock) {
                    if (File.Exists(settingsPath)) {
                        try {
                            var doc = CreateSafeXmlDocument();
                            doc.Load(settingsPath);
                            var node = (doc.DocumentElement != null) ? doc.DocumentElement.SelectSingleNode("TunConfig") : null;
                            if (node != null) tunBlock = node.InnerText;
                        } catch {}
                    }
                }
            }
            if (string.IsNullOrEmpty(tunBlock)) {
                tunBlock = "tun:\r\n  enable: false\r\n  device: Meta\r\n  stack: gvisor\r\n  dns-hijack:\r\n    - any:53\r\n    - tcp://any:53\r\n  udp-timeout: 300\r\n  auto-route: true\r\n  auto-redirect: false\r\n  auto-detect-interface: true\r\n  inet6-address:\r\n    - fdfe:dcba:9876::1/126\r\n  exclude-interface:\r\n    - vgate0\r\n    - tun0\r\n    - utun8\r\n  route-exclude-address:\r\n    - 172.30.0.0/15\r\n    - 192.168.137.0/24\r\n    - 169.254.0.0/16\r\n    - 224.0.0.0/4\r\n    - 255.255.255.255/32\r\n    - 2000::/3\r\n  exclude-package:\r\n    - com.heytap.accessory\r\n    - com.oplus.linker\r\n    - com.coloros.oshare\r\n    - com.oplus.pantanal.ums\r\n    - com.heytap.mydevices\r\n    - com.oplus.cast";
            }
            tunBlock = Regex.Replace(tunBlock, @"(?im)(^[ \t]*enable:\s*)(true|false)\b", "${1}" + enableStr);
            return yamlContent.TrimEnd() + "\r\n\r\n" + tunBlock + "\r\n";
        }
    }

    public static void HandleTunChange(bool enable) {
        var utf8NoBom = new UTF8Encoding(false);
        try {
            if (File.Exists(ConfigPath)) {
                string c = File.ReadAllText(ConfigPath, Encoding.UTF8);
                c = UpdateYamlTunEnable(c, enable, SettingsPath);
                File.WriteAllText(ConfigPath, c, utf8NoBom);
            }
        } catch {}
        try {
            if (File.Exists(NativeConfigPath)) {
                string c = File.ReadAllText(NativeConfigPath, Encoding.UTF8);
                c = UpdateYamlTunEnable(c, enable, SettingsPath);
                File.WriteAllText(NativeConfigPath, c, utf8NoBom);
            }
        } catch {}

        if (IsCoreRunning()) {
            SetSystemProxy(!enable);
            string activeCfg = (GetRunMode() == "native" && File.Exists(NativeConfigPath)) ? NativeConfigPath : ConfigPath;
            string reloadErr;
            if (!ReloadCoreConfig(activeCfg, out reloadErr, true)) {
                AppLogger.Error("HandleTunChange.ReloadCoreConfig", reloadErr);
                SetCoreTun(enable);
            }
        } else {
            SetSystemProxy(false);
        }
        FlushDns();
        try {
            CoreApiHelper.CloseAllConnections(GetConfiguredControllerPort().ToString());
        } catch {}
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
