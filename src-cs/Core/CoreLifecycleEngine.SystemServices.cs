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
using dekisugiwin.Common;
using dekisugiwin.UI.Controls;

// Task Scheduler auto-start, UWP loopback exemption, CLI argument handler, and self-update cleanup.
namespace dekisugiwin.Core
{
    public static partial class CoreLifecycleEngine
    {
    private static DateTime _autoStartCacheTime = DateTime.MinValue;
    private static bool _autoStartCacheVal = false;
    private static readonly object _autoStartLock = new object();

    private static string ExtractCommandPathFromTaskXml(string xmlContent) {
        if (string.IsNullOrEmpty(xmlContent)) return null;
        try {
            var doc = CreateSafeXmlDocument();
            doc.LoadXml(xmlContent);
            var cmdNode = doc.SelectSingleNode("//*[local-name()='Command']");
            return cmdNode != null ? cmdNode.InnerText : null;
        } catch {
            return null;
        }
    }

    private static bool? CheckTaskXmlEnabled(string xmlContent) {
        if (string.IsNullOrEmpty(xmlContent)) return null;
        try {
            var doc = CreateSafeXmlDocument();
            doc.LoadXml(xmlContent);
            var enNode = doc.SelectSingleNode("//*[local-name()='Settings']/*[local-name()='Enabled']") ??
                         doc.SelectSingleNode("//*[local-name()='Enabled']");
            if (enNode != null && !string.IsNullOrWhiteSpace(enNode.InnerText)) {
                return !string.Equals(enNode.InnerText.Trim(), "false", StringComparison.OrdinalIgnoreCase);
            }
            return true;
        } catch {
            return null;
        }
    }

    public static bool GetAutoStartStatus(bool force) {
        lock (_autoStartLock) {
            DateTime now = DateTime.UtcNow;
            if (!force && (now - _autoStartCacheTime).TotalMilliseconds < 800) {
                return _autoStartCacheVal;
            }
            try {
                string currentExeNorm = Path.GetFullPath(ExePath).ToLowerInvariant();
                string taskExe = null;
                bool? taskEnabled = null;

                // 优先通过 Schedule.Service COM 实时读取计划任务的真实存在性与 Enabled 状态
                try {
                    Type t = Type.GetTypeFromProgID("Schedule.Service");
                    if (t != null) {
                        object svc = Activator.CreateInstance(t);
                        t.InvokeMember("Connect", System.Reflection.BindingFlags.InvokeMethod, null, svc, null);
                        object root = t.InvokeMember("GetFolder", System.Reflection.BindingFlags.InvokeMethod, null, svc, new object[] { "\\" });
                        object task = root.GetType().InvokeMember("GetTask", System.Reflection.BindingFlags.InvokeMethod, null, root, new object[] { "dekisugiAutoStart" });
                        if (task != null) {
                            taskEnabled = (bool)task.GetType().InvokeMember("Enabled", System.Reflection.BindingFlags.GetProperty, null, task, null);
                            if (taskEnabled == false) {
                                SetAutoStartSetting(false);
                                _autoStartCacheVal = false;
                                _autoStartCacheTime = now;
                                return false;
                            }
                            string xmlStr = (string)task.GetType().InvokeMember("Xml", System.Reflection.BindingFlags.GetProperty, null, task, null);
                            taskExe = ExtractCommandPathFromTaskXml(xmlStr);
                        }
                    }
                } catch (System.Reflection.TargetInvocationException tie) {
                    if (tie.InnerException is FileNotFoundException || tie.InnerException is DirectoryNotFoundException) {
                        SetAutoStartSetting(false);
                        _autoStartCacheVal = false;
                        _autoStartCacheTime = now;
                        return false;
                    }
                } catch (Exception ex) {
                    AppLogger.Error("GetAutoStartStatus.COM", ex);
                }

                // 若 COM 不可用则回退读取 System32\Tasks XML，并显式校验 <Enabled> 节点
                if (!taskEnabled.HasValue) {
                    string sysRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
                    string taskFile = Path.Combine(sysRoot, @"System32\Tasks\dekisugiAutoStart");
                    if (!File.Exists(taskFile)) {
                        SetAutoStartSetting(false);
                        _autoStartCacheVal = false;
                        _autoStartCacheTime = now;
                        return false;
                    }
                    try {
                        string fileXml = File.ReadAllText(taskFile, Encoding.UTF8);
                        bool? xmlEn = CheckTaskXmlEnabled(fileXml);
                        if (xmlEn == false) {
                            SetAutoStartSetting(false);
                            _autoStartCacheVal = false;
                            _autoStartCacheTime = now;
                            return false;
                        }
                        taskExe = ExtractCommandPathFromTaskXml(fileXml);
                    } catch (Exception ex) {
                        AppLogger.Error("GetAutoStartStatus.TaskXmlFallback", ex);
                    }
                }

                if (!string.IsNullOrEmpty(taskExe)) {
                    string clean = taskExe.Trim();
                    Match m = Regex.Match(clean, @"^""([^""]+)""");
                    if (m.Success) clean = m.Groups[1].Value;
                    else {
                        Match m2 = Regex.Match(clean, @"^(.+?\.exe)(?:\s+.*)?$");
                        if (m2.Success) clean = m2.Groups[1].Value;
                    }
                    clean = clean.Trim().Trim('"');
                    if (!string.IsNullOrEmpty(clean)) {
                        string taskNorm = Path.GetFullPath(clean).ToLowerInvariant();
                        if (taskNorm != currentExeNorm) {
                            SetAutoStart(true);
                        }
                        SetAutoStartSetting(true);
                        _autoStartCacheVal = true;
                        _autoStartCacheTime = now;
                        return true;
                    }
                }

                if (taskEnabled == true) {
                    SetAutoStartSetting(true);
                    _autoStartCacheVal = true;
                    _autoStartCacheTime = now;
                    return true;
                }

                SetAutoStartSetting(false);
                _autoStartCacheVal = false;
                _autoStartCacheTime = now;
                return false;
            } catch {
                SetAutoStartSetting(false);
                _autoStartCacheVal = false;
                _autoStartCacheTime = now;
                return false;
            }
        }
    }

    public static void SetAutoStartSetting(bool enable) {
        lock (SettingsXmlLock) {
            try {
                EnsureSettingsXml();
                var doc = CreateSafeXmlDocument();
                doc.Load(SettingsPath);
                var root = doc.DocumentElement;
                if (root != null) {
                    var node = root.SelectSingleNode("AutoStart");
                    if (node == null) {
                        node = doc.CreateElement("AutoStart");
                        root.AppendChild(node);
                    }
                    node.InnerText = enable.ToString().ToLowerInvariant();
                    doc.Save(SettingsPath);
                }
            } catch (Exception ex) {
                AppLogger.Error("SetAutoStartSetting", ex);
            }
        }
    }

    public static bool SetAutoStart(bool enable) {
        lock (_autoStartLock) {
            string sysRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            string taskPath = Path.Combine(sysRoot, @"System32\Tasks\dekisugiAutoStart");

            if (enable) {
                bool registered = false;
                try {
                    Type t = Type.GetTypeFromProgID("Schedule.Service");
                    if (t != null) {
                        object svc = Activator.CreateInstance(t);
                        t.InvokeMember("Connect", System.Reflection.BindingFlags.InvokeMethod, null, svc, null);
                        object root = t.InvokeMember("GetFolder", System.Reflection.BindingFlags.InvokeMethod, null, svc, new object[] { "\\" });
                        object td = t.InvokeMember("NewTask", System.Reflection.BindingFlags.InvokeMethod, null, svc, new object[] { 0 });
                        
                        object settings = td.GetType().InvokeMember("Settings", System.Reflection.BindingFlags.GetProperty, null, td, null);
                        settings.GetType().InvokeMember("Enabled", System.Reflection.BindingFlags.SetProperty, null, settings, new object[] { true });
                        settings.GetType().InvokeMember("AllowDemandStart", System.Reflection.BindingFlags.SetProperty, null, settings, new object[] { true });
                        settings.GetType().InvokeMember("DisallowStartIfOnBatteries", System.Reflection.BindingFlags.SetProperty, null, settings, new object[] { false });
                        settings.GetType().InvokeMember("StopIfGoingOnBatteries", System.Reflection.BindingFlags.SetProperty, null, settings, new object[] { false });
                        settings.GetType().InvokeMember("ExecutionTimeLimit", System.Reflection.BindingFlags.SetProperty, null, settings, new object[] { "PT0S" });

                        string currUser = WindowsIdentity.GetCurrent().Name;
                        object principal = td.GetType().InvokeMember("Principal", System.Reflection.BindingFlags.GetProperty, null, td, null);
                        principal.GetType().InvokeMember("UserId", System.Reflection.BindingFlags.SetProperty, null, principal, new object[] { currUser });
                        principal.GetType().InvokeMember("LogonType", System.Reflection.BindingFlags.SetProperty, null, principal, new object[] { 3 });
                        principal.GetType().InvokeMember("RunLevel", System.Reflection.BindingFlags.SetProperty, null, principal, new object[] { 1 });

                        object triggers = td.GetType().InvokeMember("Triggers", System.Reflection.BindingFlags.GetProperty, null, td, null);
                        object trig = triggers.GetType().InvokeMember("Create", System.Reflection.BindingFlags.InvokeMethod, null, triggers, new object[] { 9 });
                        trig.GetType().InvokeMember("Id", System.Reflection.BindingFlags.SetProperty, null, trig, new object[] { "LogonTriggerId" });
                        trig.GetType().InvokeMember("UserId", System.Reflection.BindingFlags.SetProperty, null, trig, new object[] { currUser });
                        trig.GetType().InvokeMember("Enabled", System.Reflection.BindingFlags.SetProperty, null, trig, new object[] { true });

                        object actions = td.GetType().InvokeMember("Actions", System.Reflection.BindingFlags.GetProperty, null, td, null);
                        object act = actions.GetType().InvokeMember("Create", System.Reflection.BindingFlags.InvokeMethod, null, actions, new object[] { 0 });
                        act.GetType().InvokeMember("Path", System.Reflection.BindingFlags.SetProperty, null, act, new object[] { ExePath });
                        act.GetType().InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, act, new object[] { "-Startup" });

                        root.GetType().InvokeMember("RegisterTaskDefinition", System.Reflection.BindingFlags.InvokeMethod, null, root, new object[] { "dekisugiAutoStart", td, 6, null, null, 3 });
                        registered = true;
                    }
                } catch (Exception ex) {
                    AppLogger.Error("SetAutoStart.COM", ex);
                }

                if (!registered) {
                    try {
                        string trArg = "\\\"" + ExePath + "\\\" -Startup";
                        var psi = new ProcessStartInfo(ResolveSystemExePath("schtasks.exe"), "/create /tn \"dekisugiAutoStart\" /tr \"" + trArg + "\" /sc onlogon /rl highest /f");
                        psi.WindowStyle = ProcessWindowStyle.Hidden;
                        psi.CreateNoWindow = true;
                        psi.UseShellExecute = false;
                        using (var p = Process.Start(psi)) {
                            p.WaitForExit(5000);
                        }
                    } catch (Exception ex) {
                        AppLogger.Error("SetAutoStart.Schtasks", ex);
                    }
                }

                if (File.Exists(taskPath)) {
                    try {
                        var fi = new FileInfo(taskPath);
                        FileSecurity fs = fi.GetAccessControl();
                        var sidUsers = new SecurityIdentifier("S-1-5-32-545");
                        var sidAuth = new SecurityIdentifier("S-1-5-11");
                        fs.AddAccessRule(new FileSystemAccessRule(sidUsers, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                        fs.AddAccessRule(new FileSystemAccessRule(sidAuth, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                        fi.SetAccessControl(fs);
                    } catch (Exception ex) {
                        AppLogger.Error("SetAutoStart.SetTaskAcl", ex);
                    }
                }

                SetAutoStartSetting(true);
                try {
                    using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)) {
                        if (rk != null) rk.DeleteValue("dekisugiwin", false);
                    }
                } catch (Exception ex) {
                    AppLogger.Error("SetAutoStart.CleanLegacyRunKey(on)", ex);
                }
                _autoStartCacheVal = true;
                _autoStartCacheTime = DateTime.UtcNow;
                return true;
            } else {
                try {
                    Type t = Type.GetTypeFromProgID("Schedule.Service");
                    if (t != null) {
                        object svc = Activator.CreateInstance(t);
                        t.InvokeMember("Connect", System.Reflection.BindingFlags.InvokeMethod, null, svc, null);
                        object root = t.InvokeMember("GetFolder", System.Reflection.BindingFlags.InvokeMethod, null, svc, new object[] { "\\" });
                        root.GetType().InvokeMember("DeleteTask", System.Reflection.BindingFlags.InvokeMethod, null, root, new object[] { "dekisugiAutoStart", 0 });
                    }
                } catch (Exception ex) {
                    AppLogger.Error("SetAutoStart.DeleteTaskCOM", ex);
                }

                try {
                    var psi = new ProcessStartInfo(ResolveSystemExePath("schtasks.exe"), "/delete /tn \"dekisugiAutoStart\" /f");
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                    psi.CreateNoWindow = true;
                    psi.UseShellExecute = false;
                    using (var p = Process.Start(psi)) {
                        p.WaitForExit(5000);
                    }
                } catch (Exception ex) {
                    AppLogger.Error("SetAutoStart.DeleteTaskSchtasks", ex);
                }

                try {
                    if (File.Exists(taskPath)) File.Delete(taskPath);
                } catch {}

                SetAutoStartSetting(false);
                try {
                    using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)) {
                        if (rk != null) rk.DeleteValue("dekisugiwin", false);
                    }
                } catch (Exception ex) {
                    AppLogger.Error("SetAutoStart.CleanLegacyRunKey(off)", ex);
                }
                _autoStartCacheVal = false;
                _autoStartCacheTime = DateTime.UtcNow;
                return true;
            }
        }
    }

    private const string UwpTrackedHeader = "# dekisugiwin-uwp-tracked";

    private static string UwpAddedFilePath {
        get { return Path.Combine(ConfigDir, "uwp_added.txt"); }
    }

    public static bool GetUwpExemptStatus() {
        try {
            EnsureSettingsXml();
            bool settingTrue = false;
            lock (SettingsXmlLock) {
                if (File.Exists(SettingsPath)) {
                    var doc = CreateSafeXmlDocument();
                    doc.Load(SettingsPath);
                    var node = (doc.DocumentElement != null) ? doc.DocumentElement.SelectSingleNode("UwpExempt") : null;
                    if (node != null) {
                        settingTrue = (node.InnerText.Trim().ToLowerInvariant() == "true");
                    }
                }
            }
            if (!settingTrue) return false;

            // 必须存在我方记录文件（uwp_added.txt）；无追踪记录时默认视为未开启（关闭）
            if (!File.Exists(UwpAddedFilePath)) {
                SetUwpExemptSetting(false);
                return false;
            }
            return true;
        } catch (Exception ex) {
            AppLogger.Error("GetUwpExemptStatus", ex);
        }
        return false;
    }

    public static void SetUwpExemptSetting(bool enable) {
        lock (SettingsXmlLock) {
            try {
                EnsureSettingsXml();
                var doc = CreateSafeXmlDocument();
                doc.Load(SettingsPath);
                var root = doc.DocumentElement;
                if (root != null) {
                    var node = root.SelectSingleNode("UwpExempt");
                    if (node == null) {
                        node = doc.CreateElement("UwpExempt");
                        root.AppendChild(node);
                    }
                    node.InnerText = enable.ToString().ToLowerInvariant();
                    doc.Save(SettingsPath);
                }
            } catch (Exception ex) {
                AppLogger.Error("SetUwpExemptSetting", ex);
            }
        }
    }

    internal static bool RunSystemCommandCapture(
        string exePath,
        string arguments,
        int timeoutMs,
        out string stdout,
        out string stderr,
        out int exitCode)
    {
        stdout = "";
        stderr = "";
        exitCode = -1;
        try {
            var psi = new ProcessStartInfo(exePath, arguments ?? "");
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;

            var outSb = new StringBuilder();
            var errSb = new StringBuilder();
            using (var outDone = new ManualResetEventSlim(false))
            using (var errDone = new ManualResetEventSlim(false))
            using (var p = Process.Start(psi)) {
                if (p == null) return false;
                p.OutputDataReceived += (s, e) => {
                    if (e.Data == null) {
                        try { outDone.Set(); } catch {}
                    } else {
                        lock (outSb) { outSb.AppendLine(e.Data); }
                    }
                };
                p.ErrorDataReceived += (s, e) => {
                    if (e.Data == null) {
                        try { errDone.Set(); } catch {}
                    } else {
                        lock (errSb) { errSb.AppendLine(e.Data); }
                    }
                };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                if (!p.WaitForExit(timeoutMs)) {
                    try { p.Kill(); } catch {}
                    outDone.Wait(200);
                    errDone.Wait(200);
                    lock (outSb) { stdout = outSb.ToString(); }
                    lock (errSb) { stderr = errSb.ToString(); }
                    return false;
                }
                outDone.Wait(500);
                errDone.Wait(500);
                exitCode = p.ExitCode;
                lock (outSb) { stdout = outSb.ToString(); }
                lock (errSb) { stderr = errSb.ToString(); }
                return true;
            }
        } catch (Exception ex) {
            stderr = ex.Message ?? "";
            AppLogger.Error("RunSystemCommandCapture", ex);
            return false;
        }
    }

    private static bool RunCheckNetIsolation(string arguments, out string stdout, int timeoutMs = 3500) {
        stdout = "";
        string stderr;
        int exitCode;
        bool completed = RunSystemCommandCapture(
            ResolveSystemExePath("CheckNetIsolation.exe"),
            arguments,
            timeoutMs,
            out stdout,
            out stderr,
            out exitCode);
        if (!completed) {
            AppLogger.Error("RunCheckNetIsolation", "Timed out or failed (" + timeoutMs + "ms): " + arguments + (string.IsNullOrEmpty(stderr) ? "" : (" | " + stderr.Trim())));
            return false;
        }
        return exitCode == 0;
    }

    private static void GetUwpExemptSnapshot(
        out HashSet<string> names,
        out HashSet<string> sids,
        out Dictionary<string, string> nameToSid,
        out bool queryOk)
    {
        var localNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var localSids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var localNameToSid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        queryOk = false;

        string output;
        RunCheckNetIsolation("LoopbackExempt -s", out output, 5000);
        if (string.IsNullOrEmpty(output)) {
            names = localNames;
            sids = localSids;
            nameToSid = localNameToSid;
            return;
        }

        queryOk = true;
        string[] lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        string curName = null;
        string curSid = null;

        Action flushBlock = () => {
            if (!string.IsNullOrEmpty(curSid)) {
                localSids.Add(curSid);
                if (!string.IsNullOrEmpty(curName)) {
                    localNameToSid[curName] = curSid;
                }
            }
            if (!string.IsNullOrEmpty(curName)) {
                localNames.Add(curName);
            }
            curName = null;
            curSid = null;
        };

        for (int i = 0; i < lines.Length; i++) {
            string trimmed = lines[i].Trim();
            if (Regex.IsMatch(trimmed, @"^\[\d+\]")) {
                flushBlock();
                continue;
            }
            if (string.IsNullOrEmpty(trimmed)) continue;

            Match sidM = Regex.Match(trimmed, @"(?:^|[:：]\s*)(S-1-15-[\d-]+)\b", RegexOptions.IgnoreCase);
            if (sidM.Success) {
                curSid = sidM.Groups[1].Value.Trim();
                continue;
            }

            int colonIdx = trimmed.IndexOf(':');
            if (colonIdx <= 0) colonIdx = trimmed.IndexOf('：');
            if (colonIdx > 0) {
                string val = trimmed.Substring(colonIdx + 1).Trim();
                if (!string.IsNullOrEmpty(val) &&
                    !val.Equals("AppContainer NOT FOUND", StringComparison.OrdinalIgnoreCase) &&
                    !val.StartsWith("<", StringComparison.Ordinal) &&
                    val.IndexOf(' ') < 0) {
                    curName = val;
                }
            }
        }
        flushBlock();
        names = localNames;
        sids = localSids;
        nameToSid = localNameToSid;
    }

    public static int GetUwpExemptCount() {
        HashSet<string> names;
        HashSet<string> sids;
        Dictionary<string, string> n2s;
        bool ok;
        GetUwpExemptSnapshot(out names, out sids, out n2s, out ok);
        return Math.Max(names.Count, sids.Count);
    }

    private class UwpTrackedEntry {
        public string Pfn;
        public string Sid;
    }

    private static List<UwpTrackedEntry> ReadTrackedUwpEntries() {
        var list = new List<UwpTrackedEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try {
            if (!File.Exists(UwpAddedFilePath)) return list;
            string[] lines = File.ReadAllLines(UwpAddedFilePath, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++) {
                string line = lines[i].Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                int sep = line.IndexOf('|');
                string pfn = (sep >= 0 ? line.Substring(0, sep) : line).Trim();
                string sid = (sep >= 0 ? line.Substring(sep + 1) : "").Trim();
                if (!string.IsNullOrEmpty(pfn) && seen.Add(pfn)) {
                    list.Add(new UwpTrackedEntry { Pfn = pfn, Sid = sid });
                }
            }
        } catch (Exception ex) {
            AppLogger.Error("ReadTrackedUwpEntries", ex);
        }
        return list;
    }

    private static void ShowUwpProgressDialog(
        int posX, int posY, string initMain, string initSub,
        Action<Action<int, string, string>> work)
    {
        Color cBg = ColorTranslator.FromHtml("#ECEAE4");
        Color cText = ColorTranslator.FromHtml("#2D3339");
        Color cSub = ColorTranslator.FromHtml("#888E94");
        Color cTrack = ColorTranslator.FromHtml("#DDD8CD");
        Color cFill = ColorTranslator.FromHtml("#923D4D");

        using (var frm = new Form()) {
            frm.AutoScaleMode = AutoScaleMode.None;
            frm.Text = "UWP 回环豁免 / UWP Loopback Exemption";
            frm.Font = new Font("Microsoft YaHei UI", 9.0f);
            frm.FormBorderStyle = FormBorderStyle.FixedDialog;
            frm.MaximizeBox = false;
            frm.MinimizeBox = false;
            frm.ControlBox = false;
            frm.ShowInTaskbar = false;
            frm.TopMost = false;
            frm.BackColor = cBg;
            frm.ClientSize = new Size(440, 146);

            try {
                string candExe = ExePath;
                if (File.Exists(candExe) && !candExe.ToLower().EndsWith("powershell.exe")) {
                    frm.Icon = Icon.ExtractAssociatedIcon(candExe);
                }
            } catch {}

            Form resolvedOwner;
            bool hasVisibleOwner = DialogOwnerHelper.AttachToOwner(frm, null, out resolvedOwner);
            if (!hasVisibleOwner && posX != -9999 && posY != -9999) {
                frm.StartPosition = FormStartPosition.Manual;
                frm.Location = new Point(posX, posY);
            }

            var lbl = new Label();
            lbl.Text = initMain;
            lbl.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lbl.ForeColor = cText;
            lbl.Location = new Point(24, 18);
            lbl.Size = new Size(310, 22);
            frm.Controls.Add(lbl);

            var lblPct = new Label();
            lblPct.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
            lblPct.ForeColor = cFill;
            lblPct.Location = new Point(344, 16);
            lblPct.Size = new Size(72, 22);
            lblPct.TextAlign = ContentAlignment.MiddleRight;
            lblPct.Text = "0%";
            frm.Controls.Add(lblPct);

            int uwpPct = 0;
            var barBox = new PictureBox();
            barBox.Location = new Point(24, 49);
            barBox.Size = new Size(392, 9);
            barBox.BackColor = Color.Transparent;
            barBox.Paint += delegate(object s, PaintEventArgs e) {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int w = barBox.Width;
                int h = barBox.Height;
                double ratio = Math.Max(0, Math.Min(100, uwpPct)) / 100.0;

                using (var bTrack = new SolidBrush(cTrack))
                using (var pTrack = new GraphicsPath()) {
                    int rad = 4;
                    int diam = rad * 2;
                    pTrack.AddArc(0, 0, diam, diam, 180, 90);
                    pTrack.AddArc(w - diam, 0, diam, diam, 270, 90);
                    pTrack.AddArc(w - diam, h - diam, diam, diam, 0, 90);
                    pTrack.AddArc(0, h - diam, diam, diam, 90, 90);
                    pTrack.CloseFigure();
                    g.FillPath(bTrack, pTrack);
                }

                if (ratio > 0.005) {
                    int diam = 8;
                    int fillW = Math.Max(diam, (int)(w * ratio));
                    using (var bFill = new SolidBrush(cFill))
                    using (var pFill = new GraphicsPath()) {
                        pFill.AddArc(0, 0, diam, diam, 180, 90);
                        pFill.AddArc(fillW - diam, 0, diam, diam, 270, 90);
                        pFill.AddArc(fillW - diam, h - diam, diam, diam, 0, 90);
                        pFill.AddArc(0, h - diam, diam, diam, 90, 90);
                        pFill.CloseFigure();
                        g.FillPath(bFill, pFill);
                    }
                }
            };
            frm.Controls.Add(barBox);

            var lblSub = new Label();
            lblSub.Text = initSub;
            lblSub.ForeColor = cSub;
            lblSub.Font = new Font("Microsoft YaHei UI", 8.5f);
            lblSub.Location = new Point(24, 71);
            lblSub.Size = new Size(392, 42);
            frm.Controls.Add(lblSub);

            Action<int, string, string> setProgress = delegate(int pVal, string mainTxt, string subTxt) {
                uwpPct = Math.Max(0, Math.Min(100, pVal));
                if (!string.IsNullOrEmpty(mainTxt)) lbl.Text = mainTxt;
                if (!string.IsNullOrEmpty(subTxt)) lblSub.Text = subTxt;
                lblPct.Text = uwpPct + "%";
                barBox.Invalidate();
                frm.Update();
                Application.DoEvents();
            };

            if (hasVisibleOwner) frm.Show(resolvedOwner);
            else frm.Show();
            frm.Activate();
            frm.BringToFront();
            work(setProgress);
            Thread.Sleep(420);
            frm.Close();
        }
    }

    private static void ResetUwpExemptCore(Action<int, string, string> progressCb) {
        List<UwpTrackedEntry> entries = ReadTrackedUwpEntries();
        int total = entries.Count;
        var failedEntries = new List<UwpTrackedEntry>();
        DateTime lastUi = DateTime.UtcNow;

        for (int i = 0; i < total; i++) {
            UwpTrackedEntry entry = entries[i];
            string unused;
            bool ok = RunCheckNetIsolation("LoopbackExempt -d -n=\"" + entry.Pfn + "\"", out unused, 3000);
            if (!ok && !string.IsNullOrEmpty(entry.Sid)) {
                ok = RunCheckNetIsolation("LoopbackExempt -d -p=\"" + entry.Sid + "\"", out unused, 3000);
            }
            if (!ok) {
                // 检查是否本来就已经不在系统白名单里
                failedEntries.Add(entry);
            }

            if (progressCb != null) {
                DateTime now = DateTime.UtcNow;
                if ((now - lastUi).TotalMilliseconds >= 40 || (i + 1) == total) {
                    lastUi = now;
                    int pct = (total > 0) ? (int)(((i + 1) * 100.0) / total) : 100;
                    string disp = (entry.Pfn.Length > 28) ? (entry.Pfn.Substring(0, 25) + "...") : entry.Pfn;
                    progressCb(pct, "正在移除 UWP 回环豁免... / Removing UWP Exemptions...", "正在移除 / Removing (" + (i + 1) + " / " + total + "): " + disp + "\r\n仅移除由 dekisugiwin 添加的豁免 / Only dekisugiwin-added items");
                }
            }
        }

        // 若有 -d 退码非0条目，对比当前系统豁免快照，确认哪些是真的已不存在而可安全清掉记录
        if (failedEntries.Count > 0) {
            HashSet<string> curNames;
            HashSet<string> curSids;
            Dictionary<string, string> curN2S;
            bool snapOk;
            GetUwpExemptSnapshot(out curNames, out curSids, out curN2S, out snapOk);
            if (snapOk) {
                for (int i = failedEntries.Count - 1; i >= 0; i--) {
                    var fe = failedEntries[i];
                    bool stillExists = curNames.Contains(fe.Pfn) ||
                                       (!string.IsNullOrEmpty(fe.Sid) && curSids.Contains(fe.Sid));
                    if (!stillExists) failedEntries.RemoveAt(i);
                }
            } else {
                failedEntries.Clear();
            }
        }

        try {
            if (File.Exists(UwpAddedFilePath)) File.Delete(UwpAddedFilePath);
        } catch {}
        SetUwpExemptSetting(false);
        if (progressCb != null) {
            progressCb(100, "移除完成！/ Exemptions Removed", "已安全移除 " + total + " 项由 dekisugiwin 添加的豁免 / Safely removed " + total + " added items.");
        }
    }

    public static void ResetUwpExempt() {
        try {
            ResetUwpExemptCore(null);
        } catch (Exception ex) {
            AppLogger.Error("ResetUwpExempt", ex);
        }
    }

    public static void RunUwpResetDialog(int posX, int posY) {
        try {
            List<UwpTrackedEntry> entries = ReadTrackedUwpEntries();
            if (entries.Count == 0) {
                ResetUwpExempt();
                return;
            }
            ShowUwpProgressDialog(
                posX, posY,
                "正在移除 UWP 回环豁免... / Removing UWP Exemptions...",
                "正在准备移除由 dekisugiwin 添加的豁免记录...\r\nPreparing to remove exemptions added by dekisugiwin...",
                setProgress => {
                    setProgress(2, "正在移除 UWP 回环豁免... / Removing UWP Exemptions...", "正在清理 " + entries.Count + " 项历史豁免记录...\r\nRemoving " + entries.Count + " added UWP exemptions...");
                    ResetUwpExemptCore(setProgress);
                });
        } catch {
            ResetUwpExempt();
        }
    }

    public static void RunUwpExemptDialog(int posX, int posY) {
        try {
            ShowUwpProgressDialog(
                posX, posY,
                "正在配置 UWP 回环豁免... / Configuring UWP Exemption...",
                "正在扫描已安装的 Windows UWP 应用...\r\nScanning installed Windows UWP packages...",
                setProgress => {
                    setProgress(2, "正在扫描 UWP 应用... / Scanning UWP Apps...", "正在读取当前系统豁免快照与应用列表...\r\nChecking existing system exemptions and UWP packages...");

                    HashSet<string> preNames;
                    HashSet<string> preSids;
                    Dictionary<string, string> preNameToSid;
                    bool preOk;
                    GetUwpExemptSnapshot(out preNames, out preSids, out preNameToSid, out preOk);

                    // 读入既往已由本软件记录过的包（若本次复开，防止丢失早期记录归属）
                    List<UwpTrackedEntry> oldEntries = ReadTrackedUwpEntries();
                    var oldTrackedByPfn = new Dictionary<string, UwpTrackedEntry>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < oldEntries.Count; i++) {
                        oldTrackedByPfn[oldEntries[i].Pfn] = oldEntries[i];
                    }

                    // 枚举当前系统已安装的 UWP 包 PackageFamilyName
                    var packages = new List<string>();
                    var pkgSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try {
                        using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages")) {
                            if (rk != null) {
                                string[] subKeys = rk.GetSubKeyNames();
                                for (int i = 0; i < subKeys.Length; i++) {
                                    using (RegistryKey sk = rk.OpenSubKey(subKeys[i])) {
                                        if (sk != null) {
                                            object pfn = sk.GetValue("PackageFamilyName");
                                            if (pfn is string && !string.IsNullOrEmpty((string)pfn)) {
                                                string sPfn = ((string)pfn).Trim();
                                                if (pkgSet.Add(sPfn)) packages.Add(sPfn);
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    } catch (Exception ex) {
                        AppLogger.Error("RunUwpExemptDialog.EnumRegistry", ex);
                    }

                    if (packages.Count == 0) {
                        string psOut, psErr;
                        int psExit;
                        bool psOk = RunSystemCommandCapture(
                            ResolveSystemExePath(@"WindowsPowerShell\v1.0\powershell.exe"),
                            "-NoProfile -Command \"Get-AppxPackage | Select-Object -ExpandProperty PackageFamilyName -Unique\"",
                            4000,
                            out psOut,
                            out psErr,
                            out psExit);
                        if (!psOk) {
                            AppLogger.Error("UwpFallbackPackages", "PowerShell fallback timed out or failed" + (string.IsNullOrEmpty(psErr) ? "" : (": " + psErr.Trim())));
                        }
                        if (!string.IsNullOrEmpty(psOut)) {
                            string[] psLines = psOut.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                            for (int i = 0; i < psLines.Length; i++) {
                                string s = psLines[i].Trim();
                                if (!string.IsNullOrEmpty(s) && pkgSet.Add(s)) {
                                    packages.Add(s);
                                }
                            }
                        }
                    }

                    int total = packages.Count;
                    int count = 0;
                    int newlyAddedCount = 0;
                    var attemptedAdded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    DateTime lastUiTime = DateTime.UtcNow;

                    for (int i = 0; i < packages.Count; i++) {
                        count++;
                        string pfn = packages[i];
                        // 原本已在系统白名单中的包不重复添加，也不视为我方新增（除非原本就是我方记录过的）
                        if (!preNames.Contains(pfn)) {
                            string unused;
                            bool addOk = RunCheckNetIsolation("LoopbackExempt -a -n=\"" + pfn + "\"", out unused, 3000);
                            if (addOk) {
                                attemptedAdded.Add(pfn);
                                newlyAddedCount++;
                            }
                        }

                        DateTime now = DateTime.UtcNow;
                        if ((now - lastUiTime).TotalMilliseconds >= 40 || count == total) {
                            lastUiTime = now;
                            int pct = (total > 0) ? (int)((count * 95.0) / total) : 95;
                            string disp = (pfn.Length > 28) ? (pfn.Substring(0, 25) + "...") : pfn;
                            setProgress(pct, "正在配置 UWP 回环豁免... / Configuring UWP Exemption...", "正在处理 / Processing (" + count + " / " + total + "): " + disp + "\r\n正在为 UWP 应用放行本地代理回环访问 / Enabling loopback access");
                        }
                    }

                    // 开启后再次读取系统白名单快照，记录真正由本软件加入的有效 pfn|sid
                    HashSet<string> postNames;
                    HashSet<string> postSids;
                    Dictionary<string, string> postNameToSid;
                    bool postOk;
                    GetUwpExemptSnapshot(out postNames, out postSids, out postNameToSid, out postOk);

                    var outLines = new List<string>();
                    outLines.Add(UwpTrackedHeader);
                    var finalPfns = new List<string>();
                    var finalSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (string pfn in oldTrackedByPfn.Keys) {
                        if ((!postOk || postNames.Contains(pfn)) && finalSeen.Add(pfn)) {
                            finalPfns.Add(pfn);
                        }
                    }
                    foreach (string pfn in attemptedAdded) {
                        bool isTrulyOurs = (!preOk || !preNames.Contains(pfn)) && (!postOk || postNames.Contains(pfn));
                        if (isTrulyOurs && finalSeen.Add(pfn)) {
                            finalPfns.Add(pfn);
                        }
                    }
                    finalPfns.Sort(StringComparer.OrdinalIgnoreCase);

                    for (int i = 0; i < finalPfns.Count; i++) {
                        string pfn = finalPfns[i];
                        string sid = "";
                        if (postNameToSid.ContainsKey(pfn)) sid = postNameToSid[pfn];
                        else if (oldTrackedByPfn.ContainsKey(pfn)) sid = oldTrackedByPfn[pfn].Sid;
                        outLines.Add(!string.IsNullOrEmpty(sid) ? (pfn + "|" + sid) : pfn);
                    }

                    try {
                        if (!Directory.Exists(ConfigDir)) Directory.CreateDirectory(ConfigDir);
                        File.WriteAllLines(UwpAddedFilePath, outLines.ToArray(), new UTF8Encoding(false));
                    } catch (Exception ex) {
                        AppLogger.Error("RunUwpExemptDialog.WriteTracked", ex);
                    }

                    setProgress(100, "配置完成！/ UWP Exemption Applied", "已记录 " + finalPfns.Count + " 项豁免（本次新增 " + newlyAddedCount + " 项）/ Recorded " + finalPfns.Count + " exemptions.");
                    SetUwpExemptSetting(true);
                });
        } catch (Exception ex) {
            AppLogger.Error("RunUwpExemptDialog", ex);
        }
    }

    public static void HandleRestartWaitArg(string[] args) {
        if (args == null || args.Length == 0) return;
        int parentPid = 0;
        for (int i = 0; i < args.Length - 1; i++) {
            if (string.Equals(args[i], "-RestartWait", StringComparison.OrdinalIgnoreCase)) {
                int.TryParse(args[i + 1], out parentPid);
                break;
            }
        }
        if (parentPid <= 0 || parentPid == Process.GetCurrentProcess().Id) return;
        try {
            using (Process parent = Process.GetProcessById(parentPid)) {
                if (!parent.HasExited) {
                    parent.WaitForExit(8000);
                }
            }
        } catch (Exception ex) {
            AppLogger.Error("HandleRestartWaitArg.Wait", ex);
        }
        Thread.Sleep(150);
        try {
            string oldFile = Path.Combine(BaseDir, "dekisugiwin.exe.old");
            if (File.Exists(oldFile)) File.Delete(oldFile);
            string curExeOld = Path.Combine(BaseDir, Path.GetFileName(ExePath) + ".old");
            if (File.Exists(curExeOld)) File.Delete(curExeOld);
        } catch {}
    }

    public static bool ProcessCommandLineArgs(string[] args) {
        if (args == null || args.Length == 0) return false;
        int posX = -9999;
        int posY = -9999;
        for (int i = 0; i < args.Length; i++) {
            string a = args[i].ToLowerInvariant();
            if ((a == "-posx" || a == "posx") && i + 1 < args.Length) {
                int.TryParse(args[i + 1], out posX);
            }
            if ((a == "-posy" || a == "posy") && i + 1 < args.Length) {
                int.TryParse(args[i + 1], out posY);
            }
        }

        for (int i = 0; i < args.Length; i++) {
            string a = args[i].ToLowerInvariant();
            if (a == "-start") {
                string err;
                StartCoreProcess(out err);
                Environment.Exit(0);
                return true;
            }
            if (a == "-stop") {
                StopCoreProcess();
                Environment.Exit(0);
                return true;
            }
            if (a == "-autostart") {
                SetAutoStart(true);
                Environment.Exit(0);
                return true;
            }
            if (a == "-noautostart") {
                SetAutoStart(false);
                Environment.Exit(0);
                return true;
            }
            if (a == "-uwpexempt") {
                RunUwpExemptDialog(posX, posY);
                Environment.Exit(0);
                return true;
            }
            if (a == "-uwpreset") {
                if (posX != -9999 && posY != -9999) {
                    RunUwpResetDialog(posX, posY);
                } else {
                    ResetUwpExempt();
                }
                Environment.Exit(0);
                return true;
            }
            if (a == "-startup" || a == "-minimized") {
                if (a == "-startup") {
                    try {
                        int myPid = Process.GetCurrentProcess().Id;
                        string myName = Process.GetCurrentProcess().ProcessName;
                        var namesToKill = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        namesToKill.Add("dekisugiwin");
                        if (!string.IsNullOrEmpty(myName)) namesToKill.Add(myName);
                        foreach (string pname in namesToKill) {
                            Process[] olds = null;
                            try { olds = Process.GetProcessesByName(pname); } catch {}
                            if (olds != null) {
                                for (int j = 0; j < olds.Length; j++) {
                                    if (olds[j].Id != myPid) {
                                        try { olds[j].Kill(); olds[j].WaitForExit(2000); } catch {}
                                    }
                                    try { olds[j].Dispose(); } catch {}
                                }
                            }
                        }
                    } catch (Exception ex) {
                        AppLogger.Error("Startup.CleanupPreviousInstance", ex);
                    }
                    try {
                        string oldFile = Path.Combine(BaseDir, "dekisugiwin.exe.old");
                        if (File.Exists(oldFile)) File.Delete(oldFile);
                        string curExeOld = Path.Combine(BaseDir, Path.GetFileName(ExePath) + ".old");
                        if (File.Exists(curExeOld)) File.Delete(curExeOld);
                    } catch {}
                    string err2;
                    StartCoreProcess(out err2);
                }
                StartMinimizedFlag = true;
                return false; // 流入正常 GUI 启动流程
            }
        }
        return false;
    }

    public static void InvokeSafeProcess(string argList) {
        try {
            string targetExe = (!string.IsNullOrEmpty(ExePath) && File.Exists(ExePath)) ? ExePath : Application.ExecutablePath;
            bool isUwp = !string.IsNullOrEmpty(argList) &&
                         (argList.IndexOf("-UwpExempt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          (argList.IndexOf("-UwpReset", StringComparison.OrdinalIgnoreCase) >= 0 &&
                           argList.IndexOf("-PosX", StringComparison.OrdinalIgnoreCase) >= 0));
            var psi = new ProcessStartInfo(targetExe, argList ?? "");
            psi.WorkingDirectory = BaseDir;
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            psi.WindowStyle = isUwp ? ProcessWindowStyle.Normal : ProcessWindowStyle.Hidden;
            using (var proc = Process.Start(psi)) {
                if (proc != null) {
                    int timeout = 1200; // max 60s
                    while (timeout > 0 && !proc.HasExited) {
                        Thread.Sleep(50);
                        Application.DoEvents();
                        timeout--;
                    }
                }
            }
        } catch (Exception ex) {
            AppLogger.Error("InvokeSafeProcess", ex);
        }
    }

    public static void RunStartupAutoHealCleanup() {
        try {
            if (Directory.Exists(BaseDir)) {
                string[] oldFiles = Directory.GetFiles(BaseDir, "*.old", SearchOption.AllDirectories);
                for (int i = 0; i < oldFiles.Length; i++) {
                    string oldPath = oldFiles[i];
                    try {
                        if (oldPath.Length <= 4) continue;
                        string origPath = oldPath.Substring(0, oldPath.Length - 4);
                        bool origMissingOrEmpty = !File.Exists(origPath);
                        if (!origMissingOrEmpty) {
                            try { origMissingOrEmpty = (new FileInfo(origPath).Length == 0); } catch { origMissingOrEmpty = false; }
                        }
                        if (origMissingOrEmpty) {
                            try {
                                if (File.Exists(origPath)) File.Delete(origPath);
                                File.Move(oldPath, origPath);
                                AppLogger.Error("StartupAutoHeal.RestoreFromOld", new Exception("Restored missing/empty file from backup: " + origPath));
                            } catch (Exception restoreEx) {
                                AppLogger.Error("StartupAutoHeal.RestoreFromOld", restoreEx);
                            }
                        } else {
                            File.Delete(oldPath);
                        }
                    } catch {}
                }
                string[] newFiles = Directory.GetFiles(BaseDir, "*.new", SearchOption.AllDirectories);
                for (int i = 0; i < newFiles.Length; i++) {
                    string newPath = newFiles[i];
                    try {
                        if (newPath.Length <= 4) continue;
                        string origPath = newPath.Substring(0, newPath.Length - 4);
                        bool origHealthy = File.Exists(origPath);
                        if (origHealthy) {
                            try { origHealthy = (new FileInfo(origPath).Length > 0); } catch { origHealthy = false; }
                        }
                        if (origHealthy) {
                            File.Delete(newPath);
                        }
                    } catch {}
                }
                string tempUpd = Path.Combine(BaseDir, "temp_update");
                if (Directory.Exists(tempUpd)) {
                    try { Directory.Delete(tempUpd, true); } catch {}
                }
            }
        } catch {}
    }
}
}
