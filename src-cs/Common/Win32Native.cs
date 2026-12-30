using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.IO;
using System.Net;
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
using dekisugiwin.Core;

namespace dekisugiwin.Common
{
// Native Win32 P/Invoke, DWM styling, DPI font utilities, taskbar tracking, logging, and animations.
public static class UwpDwmHelper { [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize); [DllImport("user32.dll", EntryPoint = "SendMessage", CharSet = CharSet.Auto)] public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam); public const int WM_SETICON = 0x0080; public static void SetTheme(IntPtr hWnd, int bgBgr, int textBgr, int borderBgr) { if (hWnd == IntPtr.Zero) return; try { int c = 35; DwmSetWindowAttribute(hWnd, c, ref bgBgr, sizeof(int)); if (textBgr != -1) { int t = 36; DwmSetWindowAttribute(hWnd, t, ref textBgr, sizeof(int)); } if (borderBgr != -1) { int b = 34; DwmSetWindowAttribute(hWnd, b, ref borderBgr, sizeof(int)); } } catch {} } public static void SetIcon(IntPtr hWnd, IntPtr hIcon) { if (hWnd == IntPtr.Zero || hIcon == IntPtr.Zero) return; try { SendMessage(hWnd, WM_SETICON, (IntPtr)0, hIcon); SendMessage(hWnd, WM_SETICON, (IntPtr)1, hIcon); } catch {} } }
public class BlockFilter : IMessageFilter {
        public static readonly BlockFilter Instance = new BlockFilter();
        public bool Block = false;
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct MSG {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int pt_x;
            public int pt_y;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
        public static void PurgeMouse(IntPtr hWnd) {
            try {
                MSG msg;
                while (PeekMessage(out msg, hWnd, 0x0200, 0x020E, 1)) {}
            } catch {}
        }
        public bool PreFilterMessage(ref Message m) {
            if (!Block) return false;
            try {
                Form active = Form.ActiveForm;
                if (active != null && active.Modal) return false;
                Control target = Control.FromChildHandle(m.HWnd);
                if (target != null) {
                    Form parentForm = target.FindForm();
                    if (parentForm != null && parentForm.Modal) return false;
                }
            } catch {}
            if (m.Msg >= 0x0100 && m.Msg <= 0x0109) return true; // Keyboard
            if (m.Msg >= 0x0200 && m.Msg <= 0x020E) return true; // Mouse
            return false;
        }
    }
public class WinInetHelper {
        [DllImport("wininet.dll", SetLastError = true)]
        public static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
        public const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
        public const int INTERNET_OPTION_REFRESH = 37;
        public static void Refresh() {
            try {
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
            } catch {}
        }
    }

public static class Win32 {
    public static volatile bool CachedClashRunning = false;
    public static long CachedClashTicks = 0;
    public static void PrewarmCoreStatusAsync() {
        System.Threading.ThreadPool.QueueUserWorkItem(_ => {
            try {
                var procs = System.Diagnostics.Process.GetProcessesByName("clash-amd64");
                bool run = (procs != null && procs.Length > 0);
                if (procs != null) { foreach (var p in procs) { try { p.Dispose(); } catch {} } }
                CachedClashRunning = run;
                CachedClashTicks = DateTime.UtcNow.Ticks;
            } catch {}
        });
    }
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, [MarshalAs(UnmanagedType.LPWStr)] string lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessage", CharSet = CharSet.Auto)]
    public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
    public const int WM_SETREDRAW = 0x000B;
    public static void SuspendDrawing(IntPtr hWnd) {
        try { SendMessage(hWnd, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero); } catch {}
    }
    public static void ResumeDrawing(IntPtr hWnd) {
        try { SendMessage(hWnd, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero); } catch {}
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr ProcessId);
    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]
    public static extern bool BringWindowToTop(IntPtr hWnd);
    public static void SafeClearControls(System.Windows.Forms.Control container) {
        if (container == null) return;
        while (container.Controls.Count > 0) {
            System.Windows.Forms.Control c = container.Controls[0];
            container.Controls.RemoveAt(0);
            try { c.Dispose(); } catch {}
        }
    }
    public static void ForceForegroundWindow(IntPtr hWnd) {
        if (hWnd == IntPtr.Zero) return;
        ShowWindow(hWnd, 9);
        if (SetForegroundWindow(hWnd)) return;
        uint curThread = GetCurrentThreadId();
        uint fgThread = 0;
        bool attached = false;
        try {
            IntPtr fgWnd = GetForegroundWindow();
            fgThread = GetWindowThreadProcessId(fgWnd, IntPtr.Zero);
            if (fgThread != 0 && fgThread != curThread) {
                attached = AttachThreadInput(curThread, fgThread, true);
            }
            SetWindowPos(hWnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040);
            SetWindowPos(hWnd, new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040);
            BringWindowToTop(hWnd);
            ShowWindow(hWnd, 9);
            SetForegroundWindow(hWnd);
        } catch {
            ShowWindow(hWnd, 9);
            SetForegroundWindow(hWnd);
        } finally {
            if (attached) {
                try { AttachThreadInput(curThread, fgThread, false); } catch {}
            }
        }
    }
    public const int EM_SETCUEBANNER = 0x1501;
    [DllImport("psapi.dll")]
    public static extern int EmptyWorkingSet(IntPtr hwProc);
    public static void TrimMemory() {
        try {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, true);
            GC.WaitForPendingFinalizers();
            using (var cur = System.Diagnostics.Process.GetCurrentProcess()) {
                EmptyWorkingSet(cur.Handle);
            }
        } catch {}
    }
    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    public const int DWMWA_BORDER_COLOR = 34;
    public const int DWMWA_CAPTION_COLOR = 35;
    public const int DWMWA_TEXT_COLOR = 36;
    public static void SetTitleBarColor(IntPtr hWnd, int bgBgr, int textBgr, int borderBgr) {
        if (hWnd == IntPtr.Zero) return;
        try {
            DwmSetWindowAttribute(hWnd, DWMWA_CAPTION_COLOR, ref bgBgr, sizeof(int));
            if (textBgr != -1) DwmSetWindowAttribute(hWnd, DWMWA_TEXT_COLOR, ref textBgr, sizeof(int));
            if (borderBgr != -1) DwmSetWindowAttribute(hWnd, DWMWA_BORDER_COLOR, ref borderBgr, sizeof(int));
        } catch {}
    }
    [DllImport("shell32.dll", SetLastError = true)]
    public static extern void SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string AppID);
    public const int WM_GETICON = 0x007F;
    public const int WM_SETICON = 0x0080;
    public const int ICON_SMALL = 0;
    public const int ICON_BIG = 1;
    public const int ICON_SMALL2 = 2;
    public const int GCLP_HICON = -14;
    public const int GCLP_HICONSM = -34;
    [DllImport("user32.dll", EntryPoint = "SetClassLong")]
    private static extern uint SetClassLong32(IntPtr hWnd, int nIndex, uint dwNewLong);
    [DllImport("user32.dll", EntryPoint = "SetClassLongPtr")]
    private static extern IntPtr SetClassLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll", EntryPoint = "GetClassLong")]
    private static extern uint GetClassLong32(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtr")]
    private static extern IntPtr GetClassLongPtr64(IntPtr hWnd, int nIndex);
    public static IntPtr SetClassIconSlot(IntPtr hWnd, int nIndex, IntPtr hIcon) {
        if (hWnd == IntPtr.Zero || hIcon == IntPtr.Zero) return IntPtr.Zero;
        try {
            if (IntPtr.Size == 8) return SetClassLongPtr64(hWnd, nIndex, hIcon);
            return new IntPtr(unchecked((int)SetClassLong32(hWnd, nIndex, unchecked((uint)hIcon.ToInt32()))));
        } catch { return IntPtr.Zero; }
    }
    public static IntPtr GetClassIconSlot(IntPtr hWnd, int nIndex) {
        if (hWnd == IntPtr.Zero) return IntPtr.Zero;
        try {
            if (IntPtr.Size == 8) return GetClassLongPtr64(hWnd, nIndex);
            return new IntPtr(unchecked((int)GetClassLong32(hWnd, nIndex)));
        } catch { return IntPtr.Zero; }
    }
    public static void SetClassIcon(IntPtr hWnd, IntPtr hSmallIcon, IntPtr hBigIcon) {
        if (hWnd == IntPtr.Zero) return;
        if (hSmallIcon != IntPtr.Zero) SetClassIconSlot(hWnd, GCLP_HICONSM, hSmallIcon);
        if (hBigIcon != IntPtr.Zero) SetClassIconSlot(hWnd, GCLP_HICON, hBigIcon);
    }
    public static void SetWindowIcon(IntPtr hWnd, IntPtr hSmallIcon, IntPtr hBigIcon) {
        if (hWnd == IntPtr.Zero) return;
        try {
            if (hSmallIcon != IntPtr.Zero) SendMessage(hWnd, WM_SETICON, (IntPtr)ICON_SMALL, hSmallIcon);
            if (hBigIcon != IntPtr.Zero) SendMessage(hWnd, WM_SETICON, (IntPtr)ICON_BIG, hBigIcon);
            SetClassIcon(hWnd, hSmallIcon, hBigIcon);
        } catch {}
    }
    public static void SetWindowIcon(IntPtr hWnd, IntPtr hIcon) {
        if (hWnd == IntPtr.Zero || hIcon == IntPtr.Zero) return;
        SetWindowIcon(hWnd, hIcon, hIcon);
    }
    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    public static extern int DnsFlushResolverCache();
    public static void FlushDns() {
        try { DnsFlushResolverCache(); } catch {}
    }
    [DllImport("kernel32.dll")]
    public static extern bool IsProcessorFeaturePresent(int ProcessorFeature);
    public static bool HasAvx2() {
        try { return IsProcessorFeaturePresent(40); } catch { return true; }
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWow64Process2(IntPtr hProcess, out ushort pProcessMachine, out ushort pNativeMachine);
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_INFO {
        public ushort wProcessorArchitecture;
        public ushort wReserved;
        public uint dwPageSize;
        public IntPtr lpMinimumApplicationAddress;
        public IntPtr lpMaximumApplicationAddress;
        public IntPtr dwActiveProcessorMask;
        public uint dwNumberOfProcessors;
        public uint dwProcessorType;
        public uint dwAllocationGranularity;
        public ushort wProcessorLevel;
        public ushort wProcessorRevision;
    }
    [DllImport("kernel32.dll")]
    private static extern void GetNativeSystemInfo(out SYSTEM_INFO lpSystemInfo);
    private static int _cachedIsHostArm64 = -1;
    public static bool IsHostArm64() {
        int cached = Thread.VolatileRead(ref _cachedIsHostArm64);
        if (cached >= 0) return cached == 1;
        bool isArm64 = false;
        bool resolved = false;
        try {
            ushort procMachine;
            ushort nativeMachine;
            if (IsWow64Process2(GetCurrentProcess(), out procMachine, out nativeMachine)) {
                isArm64 = (nativeMachine == 0xAA64);
                resolved = true;
            }
        } catch {}
        if (!resolved) {
            try {
                SYSTEM_INFO si;
                GetNativeSystemInfo(out si);
                isArm64 = (si.wProcessorArchitecture == 12);
                resolved = true;
            } catch {}
        }
        if (!resolved) {
            try {
                string wow = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? "";
                string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
                isArm64 = string.Equals(wow.Trim(), "ARM64", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(arch.Trim(), "ARM64", StringComparison.OrdinalIgnoreCase);
            } catch {
                isArm64 = false;
            }
        }
        Thread.VolatileWrite(ref _cachedIsHostArm64, isArm64 ? 1 : 0);
        return isArm64;
    }
    public static string DetectPeMachine(string exePath) {
        if (string.IsNullOrEmpty(exePath) || !System.IO.File.Exists(exePath)) return "";
        try {
            using (var fs = new System.IO.FileStream(exePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite)) {
                if (fs.Length < 0x40) return "";
                byte[] dos = new byte[0x40];
                if (fs.Read(dos, 0, dos.Length) < 0x40) return "";
                if (dos[0] != 0x4D || dos[1] != 0x5A) return "";
                int peOffset = BitConverter.ToInt32(dos, 0x3C);
                if (peOffset < 0 || (long)peOffset + 6L > fs.Length) return "";
                fs.Seek(peOffset, System.IO.SeekOrigin.Begin);
                byte[] peHdr = new byte[6];
                if (fs.Read(peHdr, 0, peHdr.Length) < 6) return "";
                if (peHdr[0] != 0x50 || peHdr[1] != 0x45 || peHdr[2] != 0x00 || peHdr[3] != 0x00) return "";
                ushort machine = BitConverter.ToUInt16(peHdr, 4);
                if (machine == 0x8664) return "amd64";
                if (machine == 0xAA64) return "arm64";
                if (machine == 0x014C) return "x86";
                return "";
            }
        } catch {
            return "";
        }
    }
    private static bool MatchAsciiAt(byte[] buf, int pos, int total, byte[] needle) {
        if (pos + needle.Length > total) return false;
        for (int j = 0; j < needle.Length; j++) {
            if (buf[pos + j] != needle[j]) return false;
        }
        return true;
    }
    public static string DetectCoreGoAmd64(string exePath) {
        if (string.IsNullOrEmpty(exePath) || !System.IO.File.Exists(exePath)) return "";
        try {
            byte[] nGoAmd64 = System.Text.Encoding.ASCII.GetBytes("GOAMD64=");
            byte[] nGoArch = System.Text.Encoding.ASCII.GetBytes("GOARCH=amd64");
            const int bufSize = 1048576;
            const int overlap = 48;
            byte[] buf = new byte[bufSize + overlap];
            int carry = 0;
            bool sawAmd64 = false;
            using (var fs = new System.IO.FileStream(exePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite)) {
                while (true) {
                    int read = 0;
                    while (read < bufSize) {
                        int r = fs.Read(buf, carry + read, bufSize - read);
                        if (r <= 0) break;
                        read += r;
                    }
                    if (read <= 0 && carry == 0) break;
                    int total = carry + read;
                    bool isEof = (read < bufSize);
                    int scanLimit = isEof ? (total - 8) : (total - overlap);
                    for (int i = 0; i <= scanLimit; i++) {
                        if (buf[i] != (byte)'G') continue;
                        if (MatchAsciiAt(buf, i, total, nGoAmd64)) {
                            int k = i + nGoAmd64.Length;
                            var sb = new System.Text.StringBuilder();
                            while (k < total && sb.Length < 16) {
                                byte c = buf[k++];
                                if (c >= 0x21 && c <= 0x7E) sb.Append((char)c);
                                else break;
                            }
                            if (sb.Length > 0) return sb.ToString();
                        } else if (!sawAmd64 && MatchAsciiAt(buf, i, total, nGoArch)) {
                            sawAmd64 = true;
                        }
                    }
                    if (isEof) break;
                    Array.Copy(buf, total - overlap, buf, 0, overlap);
                    carry = overlap;
                }
            }
            return sawAmd64 ? "v1" : "";
        } catch {
            return "";
        }
    }
    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);
    public static string GetDisplaySignature() {
        try {
            return string.Concat(
                GetSystemMetrics(80), ",",
                GetSystemMetrics(0),  ",",
                GetSystemMetrics(1),  ",",
                GetSystemMetrics(78), ",",
                GetSystemMetrics(79), ",",
                GetSystemMetrics(49)
            );
        } catch {
            return "";
        }
    }
}
public static class DpiFont {
    public static float Scale { get { return 1f; } }
    private static readonly object _fontLock = new object();
    private static HashSet<string> _installedFamilies;
    private static HashSet<string> GetInstalledFamilies() {
        if (_installedFamilies == null) {
            lock (_fontLock) {
                if (_installedFamilies == null) {
                    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try {
                        using (var ifc = new System.Drawing.Text.InstalledFontCollection()) {
                            foreach (FontFamily ff in ifc.Families) {
                                if (!string.IsNullOrEmpty(ff.Name)) set.Add(ff.Name);
                            }
                        }
                    } catch {}
                    _installedFamilies = set;
                }
            }
        }
        return _installedFamilies;
    }
    public static bool HasFontFamily(string family) {
        if (string.IsNullOrEmpty(family)) return false;
        var set = GetInstalledFamilies();
        return set.Count == 0 || set.Contains(family);
    }
    public static string ResolveFamily(string family) {
        if (string.IsNullOrEmpty(family)) return "Microsoft Sans Serif";
        var set = GetInstalledFamilies();
        if (set.Count == 0 || set.Contains(family)) return family;
        if (string.Equals(family, "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase)) {
            if (set.Contains("Microsoft YaHei")) return "Microsoft YaHei";
            if (set.Contains("\u5fae\u8f6f\u96c5\u9ed1")) return "\u5fae\u8f6f\u96c5\u9ed1";
            if (set.Contains("Segoe UI")) return "Segoe UI";
            return "Tahoma";
        }
        if (string.Equals(family, "Segoe UI Emoji", StringComparison.OrdinalIgnoreCase)) {
            if (set.Contains("Segoe UI Symbol")) return "Segoe UI Symbol";
            if (set.Contains("Segoe UI")) return "Segoe UI";
            return "Tahoma";
        }
        if (string.Equals(family, "Segoe UI Symbol", StringComparison.OrdinalIgnoreCase)) {
            if (set.Contains("Segoe UI")) return "Segoe UI";
            return "Tahoma";
        }
        return family;
    }
    public static Font Get(string family, float ptSize) {
        return new Font(ResolveFamily(family), ptSize, FontStyle.Regular, GraphicsUnit.Point);
    }
    public static Font Get(string family, float ptSize, FontStyle style) {
        return new Font(ResolveFamily(family), ptSize, style, GraphicsUnit.Point);
    }
    public static Font Get(FontFamily family, float ptSize, FontStyle style) {
        return new Font(family, ptSize, style, GraphicsUnit.Point);
    }
}
public class TaskbarTracker : NativeWindow {
    private static int s_uMsg = 0;
    private static bool s_eventsHooked = false;
    public static volatile bool TaskbarCreatedSignal = false;
    public static long LastEventUtcTicks = 0;
    public static event EventHandler RefreshRequested;
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern int RegisterWindowMessage(string lpString);
    public static void SignalRefresh() {
        System.Threading.Interlocked.Exchange(ref LastEventUtcTicks, DateTime.UtcNow.Ticks);
        TaskbarCreatedSignal = true;
        EventHandler handler = RefreshRequested;
        if (handler != null) {
            try { handler(null, EventArgs.Empty); } catch {}
        }
    }
    private static void OnSystemDisplayChanged(object sender, EventArgs e) {
        SignalRefresh();
    }
    public void Init() {
        s_uMsg = RegisterWindowMessage("TaskbarCreated");
        CreateParams cp = new CreateParams();
        cp.Caption = "dekisugiwinTaskbarListener";
        CreateHandle(cp);
        if (!s_eventsHooked) {
            try {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnSystemDisplayChanged;
                s_eventsHooked = true;
            } catch {}
        }
    }
    public void Cleanup() {
        if (s_eventsHooked) {
            try {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnSystemDisplayChanged;
            } catch {}
            s_eventsHooked = false;
        }
        try { this.DestroyHandle(); } catch {}
    }
    protected override void WndProc(ref Message m) {
        if ((s_uMsg != 0 && m.Msg == s_uMsg) ||
            m.Msg == 0x007E ||
            m.Msg == 0x02E0 ||
            m.Msg == 0x001A) {
            SignalRefresh();
        }
        base.WndProc(ref m);
    }
}

public class WinAnimation {
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_FRAMECHANGED = 0x0020;
    public const int WM_SETREDRAW    = 0x000B;
    public const uint RDW_INVALIDATE  = 0x0001;
    public const uint RDW_ALLCHILDREN = 0x0080;
    public const uint RDW_UPDATENOW   = 0x0100;
    public static void ShowWithScaleAnimation(IntPtr hWnd, int durationMs) {
        if (hWnd != IntPtr.Zero) {
            ShowWindow(hWnd, 9);
            SetForegroundWindow(hWnd);
        }
    }
    public static void ShowWithScaleAnimation(IntPtr hWnd, int targetW, int targetH, int durationMs) {
        if (hWnd != IntPtr.Zero) {
            ShowWindow(hWnd, 9);
            SetForegroundWindow(hWnd);
        }
    }
    public static void SuspendRedraw(IntPtr hWnd) {
        if (hWnd != IntPtr.Zero) {
            try { SendMessage(hWnd, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero); } catch {}
        }
    }
    public static void ResumeRedraw(IntPtr hWnd) {
        if (hWnd != IntPtr.Zero) {
            try {
                SendMessage(hWnd, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                RedrawWindow(hWnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
            } catch {}
        }
    }
}

public static class AppLogger {
    private static readonly object _logLock = new object();
    private const long MaxLogBytes = 256 * 1024;

    public static void Error(string context, Exception ex) {
        if (ex == null) return;
        Error(context, ex.GetType().Name + ": " + ex.Message);
    }

    public static void Error(string context, string message) {
        try {
            string logDir = CoreLifecycleEngine.LogDir;
            if (string.IsNullOrEmpty(logDir)) return;
            if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
            string logPath = Path.Combine(logDir, "app_error.log");
            lock (_logLock) {
                try {
                    if (File.Exists(logPath) && new FileInfo(logPath).Length > MaxLogBytes) {
                        string oldPath = logPath + ".old";
                        if (File.Exists(oldPath)) File.Delete(oldPath);
                        File.Move(logPath, oldPath);
                    }
                } catch {}
                string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}{3}",
                    DateTime.Now, context ?? "App", message ?? "", Environment.NewLine);
                File.AppendAllText(logPath, line, new UTF8Encoding(false));
            }
        } catch {}
    }
}

public static class DialogOwnerHelper {
    private static WeakReference _mainFormRef = null;

    public static void RegisterMainOwner(Form mainForm) {
        _mainFormRef = mainForm != null ? new WeakReference(mainForm) : null;
    }

    public static Form ResolveOwnerForm(IWin32Window owner) {
        Form f = owner as Form;
        if (f == null && owner != null) {
            try {
                Control c = Control.FromHandle(owner.Handle);
                if (c != null) f = c.FindForm();
            } catch {}
        }
        if (f == null || f.IsDisposed) {
            try {
                Form registered = (_mainFormRef != null && _mainFormRef.IsAlive) ? (_mainFormRef.Target as Form) : null;
                if (registered != null && !registered.IsDisposed && registered.Visible) {
                    return registered;
                }
                foreach (Form openForm in Application.OpenForms) {
                    if (openForm != null && !openForm.IsDisposed && openForm.Visible &&
                        (object.ReferenceEquals(openForm, registered) ||
                         string.Equals(openForm.Name, "dekisugiwinMainForm", StringComparison.Ordinal) ||
                         string.Equals(openForm.GetType().Name, "FormMain", StringComparison.Ordinal))) {
                        f = openForm;
                        break;
                    }
                }
            } catch {}
        }
        return f;
    }

    public static bool AttachToOwner(Form dlg, IWin32Window owner, out Form resolvedOwner) {
        resolvedOwner = ResolveOwnerForm(owner);
        bool hasVisibleOwner = (resolvedOwner != null && !resolvedOwner.IsDisposed && resolvedOwner.Visible && resolvedOwner.WindowState != FormWindowState.Minimized);
        dlg.ShowInTaskbar = false;
        dlg.TopMost = false;

        if (hasVisibleOwner) {
            Form host = resolvedOwner;
            if (dlg.Icon == null && host.Icon != null) {
                dlg.Icon = host.Icon;
            }
            dlg.StartPosition = FormStartPosition.Manual;
            CenterOnOwner(dlg, host);

            EventHandler syncPos = (s, e) => {
                try {
                    if (dlg.IsDisposed || host.IsDisposed) return;
                    if (!host.Visible || host.WindowState == FormWindowState.Minimized) {
                        if (dlg.Visible) dlg.Opacity = 0;
                    } else {
                        if (dlg.Opacity < 1.0) dlg.Opacity = 1.0;
                        CenterOnOwner(dlg, host);
                    }
                } catch {}
            };

            dlg.Load += (s, e) => {
                try {
                    dlg.Owner = host;
                    CenterOnOwner(dlg, host);
                } catch {}
            };
            host.LocationChanged += syncPos;
            host.SizeChanged += syncPos;
            host.VisibleChanged += syncPos;
            dlg.FormClosed += (s, e) => {
                try {
                    host.LocationChanged -= syncPos;
                    host.SizeChanged -= syncPos;
                    host.VisibleChanged -= syncPos;
                } catch {}
            };
            return true;
        } else {
            dlg.StartPosition = FormStartPosition.CenterScreen;
            return false;
        }
    }

    public static void CenterOnOwner(Form dlg, Form host) {
        if (dlg == null || host == null || host.WindowState == FormWindowState.Minimized) return;
        int calcX = host.Location.X + (host.Width - dlg.Width) / 2;
        int calcY = host.Location.Y + (host.Height - dlg.Height) / 2;
        try {
            Rectangle workArea = Screen.FromControl(host).WorkingArea;
            if (calcX < workArea.Left) calcX = workArea.Left;
            if (calcY < workArea.Top) calcY = workArea.Top;
            if (calcX + dlg.Width > workArea.Right) calcX = workArea.Right - dlg.Width;
            if (calcY + dlg.Height > workArea.Bottom) calcY = workArea.Bottom - dlg.Height;
        } catch {}
        dlg.Location = new Point(calcX, calcY);
    }
}
}
