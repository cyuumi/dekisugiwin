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

// Core process hosting (STARTUPINFOEX handle allowlist), lifecycle start/stop confirmation, and reload.
namespace dekisugiwin.Core
{
    public static partial class CoreLifecycleEngine
    {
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
    private struct STARTUPINFOEX {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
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

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWEx(
        string lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string lpCurrentDirectory,
        ref STARTUPINFOEX lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(
        IntPtr lpAttributeList,
        int dwAttributeCount,
        int dwFlags,
        ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(
        IntPtr lpAttributeList,
        uint dwFlags,
        IntPtr Attribute,
        IntPtr lpValue,
        IntPtr cbSize,
        IntPtr lpPreviousValue,
        IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000u;
    private static readonly IntPtr PROC_THREAD_ATTRIBUTE_HANDLE_LIST = new IntPtr(0x00020002);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    private const uint STILL_ACTIVE = 259;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private static int _lastLaunchedCorePid = 0;
    private static int _intentionalStopDepth = 0;
    private static long _lastIntentionalStopUtcTicks = 0;
    private static int _shutdownCleanupDone = 0;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    // Launches the target binary directly without wrapping in cmd.exe /c and restricts handle
    // inheritance strictly to the append log handle via PROC_THREAD_ATTRIBUTE_HANDLE_LIST.
    private static bool StartHiddenProcessWithLog(
        string exePath,
        string args,
        string workingDir,
        string logFilePath,
        out IntPtr hProcess,
        out int pid,
        out int win32Error)
    {
        bool unusedHandleList;
        return StartHiddenProcessWithLog(exePath, args, workingDir, logFilePath, out hProcess, out pid, out win32Error, out unusedHandleList);
    }

    internal static bool StartHiddenProcessWithLog(
        string exePath,
        string args,
        string workingDir,
        string logFilePath,
        out IntPtr hProcess,
        out int pid,
        out int win32Error,
        out bool usedHandleList)
    {
        hProcess = IntPtr.Zero;
        pid = 0;
        win32Error = 0;
        usedHandleList = false;
        IntPtr invalidHandle = new IntPtr(-1);
        IntPtr hLog = invalidHandle;
        IntPtr attrListPtr = IntPtr.Zero;
        IntPtr handleArrayPtr = IntPtr.Zero;
        bool attrListInitialized = false;

        try {
            var sa = new SECURITY_ATTRIBUTES {
                nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)),
                lpSecurityDescriptor = IntPtr.Zero,
                bInheritHandle = 1
            };
            // FILE_APPEND_DATA | SYNCHRONIZE (0x00100004), SHARE_READ|WRITE|DELETE (7), OPEN_ALWAYS (4)
            hLog = CreateFileW(logFilePath, 0x00100004u, 7u, ref sa, 4u, 0x80u, IntPtr.Zero);

            var cmdLine = new StringBuilder("\"" + exePath + "\"" + (string.IsNullOrEmpty(args) ? "" : " " + args));
            PROCESS_INFORMATION pi;
            const uint baseFlags = 0x08000000u | 0x00000400u; // CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT

            bool hasLogHandle = (hLog != invalidHandle && hLog != IntPtr.Zero);
            if (hasLogHandle) {
                try {
                    IntPtr attrListSize = IntPtr.Zero;
                    InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrListSize);
                    if (attrListSize.ToInt64() > 0) {
                        attrListPtr = Marshal.AllocHGlobal(attrListSize);
                        if (InitializeProcThreadAttributeList(attrListPtr, 1, 0, ref attrListSize)) {
                            attrListInitialized = true;
                            handleArrayPtr = Marshal.AllocHGlobal(IntPtr.Size);
                            Marshal.WriteIntPtr(handleArrayPtr, hLog);
                            if (UpdateProcThreadAttribute(
                                attrListPtr,
                                0,
                                PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                                handleArrayPtr,
                                new IntPtr(IntPtr.Size),
                                IntPtr.Zero,
                                IntPtr.Zero))
                            {
                                var siEx = new STARTUPINFOEX();
                                siEx.StartupInfo = new STARTUPINFO();
                                siEx.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                                siEx.StartupInfo.dwFlags = 0x00000001 | 0x00000100; // STARTF_USESHOWWINDOW | STARTF_USESTDHANDLES
                                siEx.StartupInfo.wShowWindow = 0; // SW_HIDE
                                siEx.StartupInfo.hStdInput = invalidHandle;
                                siEx.StartupInfo.hStdOutput = hLog;
                                siEx.StartupInfo.hStdError = hLog;
                                siEx.lpAttributeList = attrListPtr;

                                bool okEx = CreateProcessWEx(
                                    exePath,
                                    cmdLine,
                                    IntPtr.Zero,
                                    IntPtr.Zero,
                                    true,
                                    baseFlags | EXTENDED_STARTUPINFO_PRESENT,
                                    IntPtr.Zero,
                                    workingDir,
                                    ref siEx,
                                    out pi);
                                if (okEx) {
                                    usedHandleList = true;
                                    if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                                    hProcess = pi.hProcess;
                                    pid = pi.dwProcessId;
                                    return true;
                                }
                                win32Error = Marshal.GetLastWin32Error();
                                AppLogger.Error("StartHiddenProcessWithLog.Ex", "CreateProcessWEx failed (" + win32Error + "), falling back.");
                            } else {
                                AppLogger.Error("StartHiddenProcessWithLog.Ex", "UpdateProcThreadAttribute failed (" + Marshal.GetLastWin32Error() + "), falling back.");
                            }
                        } else {
                            AppLogger.Error("StartHiddenProcessWithLog.Ex", "InitializeProcThreadAttributeList failed (" + Marshal.GetLastWin32Error() + "), falling back.");
                        }
                    }
                } catch (Exception ex) {
                    AppLogger.Error("StartHiddenProcessWithLog.Ex", ex);
                }
            }

            var si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            si.dwFlags = 0x00000001; // STARTF_USESHOWWINDOW
            si.wShowWindow = 0;      // SW_HIDE

            bool inheritHandles = false;
            if (hasLogHandle) {
                si.dwFlags |= 0x00000100; // STARTF_USESTDHANDLES
                si.hStdInput = invalidHandle;
                si.hStdOutput = hLog;
                si.hStdError = hLog;
                inheritHandles = true;
            }

            bool ok = CreateProcessW(
                exePath,
                cmdLine,
                IntPtr.Zero,
                IntPtr.Zero,
                inheritHandles,
                baseFlags,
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
            if (attrListInitialized) {
                try { DeleteProcThreadAttributeList(attrListPtr); } catch {}
            }
            if (attrListPtr != IntPtr.Zero) {
                try { Marshal.FreeHGlobal(attrListPtr); } catch {}
            }
            if (handleArrayPtr != IntPtr.Zero) {
                try { Marshal.FreeHGlobal(handleArrayPtr); } catch {}
            }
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
                } catch (Exception ex) {
                    AppLogger.Error("FindOwnCoreProcesses.Inspect", ex);
                }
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

    public static bool StartCoreProcess(out string errorMessage) {
        errorMessage = "";
        try {
            if (!File.Exists(ClashPath)) {
                errorMessage = "未找到核心执行文件：\r\n" + ClashPath +
                "\r\n\r\n常见原因：可能被安全软件（如火绒 / Windows Defender）误报隔离或删除，请检查隔离区恢复并添加信任。" +
                "\r\n\r\nclash-amd64.exe not found! (Often quarantined by antivirus such as Huorong / Windows Defender; check quarantine and restore/trust.)";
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
        } catch (Exception ex) {
            AppLogger.Error("IsTunEnabledInConfigFile", ex);
        }
        return false;
    }

    internal static bool TerminateProcessWithConfirm(Process proc, int firstWaitMs, int retryWaitMs, out bool hadToRetry) {
        hadToRetry = false;
        if (proc == null) return true;
        try {
            if (proc.HasExited) return true;
        } catch {
            return true;
        }
        try { proc.Kill(); } catch {}
        bool exited = false;
        try {
            exited = proc.WaitForExit(firstWaitMs);
        } catch {
            try { return proc.HasExited; } catch { return true; }
        }
        if (exited) return true;
        try {
            if (proc.HasExited) return true;
        } catch {
            return true;
        }

        hadToRetry = true;
        try { proc.Kill(); } catch {}
        try {
            exited = proc.WaitForExit(retryWaitMs);
        } catch {
            try { return proc.HasExited; } catch { return true; }
        }
        if (exited) return true;
        try { return proc.HasExited; } catch { return false; }
    }

    public static void StopCoreProcess(bool skipDelayedDnsFlush = false) {
        string unusedDetail;
        TryStopCoreProcess(out unusedDetail, skipDelayedDnsFlush);
    }

    public static bool WasRecentIntentionalStop(int windowMs = 6000) {
        if (Thread.VolatileRead(ref _intentionalStopDepth) > 0) return true;
        long lastTicks = Interlocked.Read(ref _lastIntentionalStopUtcTicks);
        if (lastTicks <= 0) return false;
        double elapsedMs = (DateTime.UtcNow.Ticks - lastTicks) / 10000.0;
        return elapsedMs >= 0 && elapsedMs <= windowMs;
    }

    internal static bool IsCoreExitUnexpected(
        bool wasRunning,
        bool isNowRunning,
        bool isActionProcessing,
        bool isExitingApp,
        bool wasRecentIntentionalStop)
    {
        return wasRunning && !isNowRunning && !isActionProcessing && !isExitingApp && !wasRecentIntentionalStop;
    }

    public static bool TryGetOwnCoreMetrics(out int pid, out long workingSetBytes) {
        pid = 0;
        workingSetBytes = 0;
        List<Process> procs = null;
        try {
            procs = FindOwnCoreProcesses();
            bool running = (procs != null && procs.Count > 0);
            lock (_checkLock) {
                _lastCheckTime = DateTime.UtcNow;
                _lastCheckResult = running;
            }
            if (running) {
                Process first = procs[0];
                try { pid = first.Id; } catch {}
                try { workingSetBytes = first.WorkingSet64; } catch {}
            }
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

    internal static bool ExecuteShutdownCleanupOnce(
        ref int guardFlag,
        Action disableProxy,
        Func<bool> isCoreRunning,
        Action stopCoreFast)
    {
        if (Interlocked.Exchange(ref guardFlag, 1) != 0) return false;
        if (disableProxy != null) { try { disableProxy(); } catch (Exception ex) { AppLogger.Error("ShutdownCleanup.DisableProxyPre", ex); } }
        bool running = false;
        if (isCoreRunning != null) { try { running = isCoreRunning(); } catch (Exception ex) { AppLogger.Error("ShutdownCleanup.IsCoreRunning", ex); } }
        if (running && stopCoreFast != null) {
            try { stopCoreFast(); } catch (Exception ex) { AppLogger.Error("ShutdownCleanup.StopCoreFast", ex); }
            if (disableProxy != null) { try { disableProxy(); } catch (Exception ex) { AppLogger.Error("ShutdownCleanup.DisableProxyPost", ex); } }
        }
        return true;
    }

    public static void ShutdownCleanupFast(int maxWaitMs = 1500) {
        ExecuteShutdownCleanupOnce(
            ref _shutdownCleanupDone,
            () => SetSystemProxy(false),
            () => IsCoreRunning(),
            () => {
                Interlocked.Increment(ref _intentionalStopDepth);
                Interlocked.Exchange(ref _lastIntentionalStopUtcTicks, DateTime.UtcNow.Ticks);
                List<Process> procs = null;
                try {
                    Stopwatch sw = Stopwatch.StartNew();
                    procs = FindOwnCoreProcesses();
                    if (procs != null && procs.Count > 0 && sw.ElapsedMilliseconds < maxWaitMs) {
                        int cPort = GetConfiguredControllerPort();
                        string cPortStr = cPort.ToString();
                        bool? liveTun = QueryLiveTunState(cPort, 250);
                        if (liveTun == true && sw.ElapsedMilliseconds < maxWaitMs) {
                            CoreApiHelper.TryPatchTun(false, cPortStr, 400);
                            CoreApiHelper.CloseAllConnections(cPortStr, 200);
                            int rem = maxWaitMs - (int)sw.ElapsedMilliseconds;
                            if (rem > 0) Thread.Sleep(Math.Min(120, rem));
                        }
                        for (int i = 0; i < procs.Count; i++) {
                            int remaining = Math.Max(100, maxWaitMs - (int)sw.ElapsedMilliseconds);
                            int firstWait = Math.Min(400, remaining);
                            int retryWait = Math.Min(300, Math.Max(50, remaining - firstWait));
                            bool unusedRetried;
                            TerminateProcessWithConfirm(procs[i], firstWait, retryWait, out unusedRetried);
                            try { procs[i].Dispose(); } catch {}
                        }
                        procs = null;
                        lock (_checkLock) {
                            _lastCheckTime = DateTime.MinValue;
                            _lastCheckResult = false;
                        }
                    }
                } catch (Exception ex) {
                    AppLogger.Error("ShutdownCleanupFast", ex);
                } finally {
                    if (procs != null) {
                        for (int i = 0; i < procs.Count; i++) {
                            try { procs[i].Dispose(); } catch {}
                        }
                    }
                    Interlocked.Exchange(ref _lastIntentionalStopUtcTicks, DateTime.UtcNow.Ticks);
                    Interlocked.Decrement(ref _intentionalStopDepth);
                }
            });
    }

    public static bool TryStopCoreProcess(out string errorDetail, bool skipDelayedDnsFlush = false) {
        errorDetail = "";
        bool allExited = true;
        List<Process> procs = null;
        Interlocked.Increment(ref _intentionalStopDepth);
        Interlocked.Exchange(ref _lastIntentionalStopUtcTicks, DateTime.UtcNow.Ticks);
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

            var stuckPids = new List<int>();
            var retriedPids = new List<int>();
            if (procs != null) {
                for (int i = 0; i < procs.Count; i++) {
                    int procPid = 0;
                    try { procPid = procs[i].Id; } catch {}
                    bool retried;
                    bool exited = TerminateProcessWithConfirm(procs[i], 1500, 1000, out retried);
                    if (retried) retriedPids.Add(procPid);
                    if (!exited) {
                        allExited = false;
                        stuckPids.Add(procPid);
                    }
                    try { procs[i].Dispose(); } catch {}
                }
                procs = null;
            }

            if (retriedPids.Count > 0) {
                AppLogger.Error("StopCoreProcess", "Retried terminating core process(es): PID=" + string.Join(",", retriedPids.ConvertAll(x => x.ToString()).ToArray()));
            }
            if (!allExited) {
                errorDetail = "Core process(es) did not exit within timeout: PID=" + string.Join(",", stuckPids.ConvertAll(x => x.ToString()).ToArray());
                AppLogger.Error("StopCoreProcess", errorDetail);
            }

            lock (_checkLock) {
                _lastCheckTime = DateTime.MinValue;
                if (allExited) {
                    _lastCheckResult = false;
                }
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
                    } catch (Exception ex) {
                        AppLogger.Error("StopCoreProcess.DelayedFlushDns", ex);
                    }
                });
            }
            return allExited;
        } catch (Exception ex) {
            errorDetail = ex.Message ?? "";
            AppLogger.Error("StopCoreProcess", ex);
            return false;
        } finally {
            if (procs != null) {
                for (int i = 0; i < procs.Count; i++) {
                    try { procs[i].Dispose(); } catch {}
                }
            }
            Interlocked.Exchange(ref _lastIntentionalStopUtcTicks, DateTime.UtcNow.Ticks);
            Interlocked.Decrement(ref _intentionalStopDepth);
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
    }
}
