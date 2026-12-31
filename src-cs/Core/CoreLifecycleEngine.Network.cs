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

// Transactional system proxy restore, DNS flushing, TUN toggle, and IPv4 forwarding diagnostics.
namespace dekisugiwin.Core
{
    public static partial class CoreLifecycleEngine
    {
    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern int DnsFlushResolverCache();

    public static void FlushDns() {
        try { DnsFlushResolverCache(); } catch {}
    }

    public static void RefreshWinInet() {
        WinInetHelper.Refresh();
    }

    public static readonly string ProxyBypassList = "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*;*.local;*.lan;*.msftconnecttest.com;*.msftncsi.com;captive.apple.com;connectivitycheck.gstatic.com;detectportal.firefox.com;nmcheck.gnome.org;*.neverssl.com;neverssl.com;<local>";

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
            } catch (Exception ex) {
                AppLogger.Error("TrySaveOriginalSystemProxyToSettings", ex);
            }
        }
    }

    internal static bool TryReadSavedSystemProxyFromSettings(out int enable, out string server, out string ovr) {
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
                return true;
            } catch {
                return false;
            }
        }
    }

    internal static bool TryClearSavedSystemProxyFromSettings() {
        lock (SettingsXmlLock) {
            try {
                if (!File.Exists(SettingsPath)) return true;
                var doc = CreateSafeXmlDocument();
                doc.Load(SettingsPath);
                var root = doc.DocumentElement;
                if (root == null) return false;
                var el = root.SelectSingleNode("SavedSystemProxy") as XmlElement;
                if (el == null) return true;
                root.RemoveChild(el);
                doc.Save(SettingsPath);
                return true;
            } catch (Exception ex) {
                AppLogger.Error("TryClearSavedSystemProxyFromSettings", ex);
                return false;
            }
        }
    }

    internal static bool RestoreSavedSystemProxyTransactional(
        Func<int, string, string, bool> applyToSystem,
        out bool hadSavedProxy,
        out int restoredEnableBit)
    {
        hadSavedProxy = false;
        restoredEnableBit = 0;
        int bakEn;
        string bakSrv;
        string bakOvr;
        if (!TryReadSavedSystemProxyFromSettings(out bakEn, out bakSrv, out bakOvr)) {
            return false;
        }
        if (!string.IsNullOrEmpty(bakSrv) && IsLocalOrInvalidProxyServer(bakSrv)) {
            // Stale local/invalid backup: drop it so we fall through to clean disable.
            TryClearSavedSystemProxyFromSettings();
            return false;
        }
        hadSavedProxy = true;
        restoredEnableBit = bakEn;
        if (applyToSystem == null) return false;

        try {
            bool applied = applyToSystem(bakEn, bakSrv, bakOvr);
            if (!applied) {
                AppLogger.Error("RestoreSavedSystemProxyTransactional", "System proxy restore callback returned false; keeping SavedSystemProxy backup.");
                return false;
            }
            TryClearSavedSystemProxyFromSettings();
            return true;
        } catch (Exception ex) {
            AppLogger.Error("RestoreSavedSystemProxyTransactional", ex);
            return false;
        }
    }

    private static void UpdateWinInetConnectionProxyBit(bool setProxyBit) {
        using (RegistryKey ck = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings\Connections", true)) {
            if (ck != null) {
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
    }

    public static void SetSystemProxy(bool enable) {
        try {
            if (enable) {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true)) {
                    if (rk != null) {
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
                    }
                }
                try { UpdateWinInetConnectionProxyBit(true); } catch (Exception ex) { AppLogger.Error("SetSystemProxy.UpdateConnBit(true)", ex); }
                RefreshWinInet();
            } else {
                bool hadSavedProxy;
                int restoredEnableBit;
                RestoreSavedSystemProxyTransactional(delegate(int bakEn, string bakSrv, string bakOvr) {
                    using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true)) {
                        if (rk == null) return false;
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
                    }
                    try { UpdateWinInetConnectionProxyBit(bakEn == 1); } catch (Exception ex) { AppLogger.Error("SetSystemProxy.UpdateConnBit(restore)", ex); }
                    RefreshWinInet();
                    return true;
                }, out hadSavedProxy, out restoredEnableBit);

                if (!hadSavedProxy) {
                    using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true)) {
                        if (rk != null) {
                            rk.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                            try { rk.DeleteValue("ProxyOverride", false); } catch {}
                            try { rk.DeleteValue("ProxyServer", false); } catch {}
                        }
                    }
                    try { UpdateWinInetConnectionProxyBit(false); } catch (Exception ex) { AppLogger.Error("SetSystemProxy.UpdateConnBit(false)", ex); }
                    RefreshWinInet();
                }
            }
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
        } catch (Exception ex) {
            AppLogger.Error("QueryIpv4ForwardingNative", ex);
        }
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

    public static bool SetCoreTun(bool enable) {
        if (!IsCoreRunning()) return false;
        int cPort = GetConfiguredControllerPort();
        CoreApiHelper.PatchTun(enable, cPort.ToString());
        return true;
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
                        } catch (Exception ex) {
                            AppLogger.Error("UpdateYamlTunEnable.ReadTunConfig", ex);
                        }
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

    internal static bool EvaluateTunTransitionOutcome(
        bool targetEnable,
        bool coreRunning,
        bool? liveTunAfterApply,
        bool configTunAfterApply,
        string applyErr,
        out bool actualTunEnabled,
        out bool shouldEnableSystemProxy,
        out string errorDetail)
    {
        errorDetail = "";
        if (!coreRunning) {
            actualTunEnabled = configTunAfterApply;
            shouldEnableSystemProxy = false;
            if (actualTunEnabled != targetEnable) {
                errorDetail = !string.IsNullOrEmpty(applyErr)
                    ? applyErr
                    : (targetEnable
                        ? "未能将 TUN 开启状态写入配置文件。\nFailed to write TUN enabled state into config file."
                        : "未能将 TUN 关闭状态写入配置文件。\nFailed to write TUN disabled state into config file.");
                return false;
            }
            return true;
        }

        actualTunEnabled = liveTunAfterApply.HasValue ? liveTunAfterApply.Value : configTunAfterApply;
        shouldEnableSystemProxy = !actualTunEnabled;
        if (actualTunEnabled != targetEnable) {
            string baseMsg = targetEnable
                ? "开启 TUN 模式未生效，已自动保持系统代理开启以避免断网。请检查是否以管理员权限运行、Wintun 驱动是否被安全软件拦截或存在网卡冲突。\nEnabling TUN mode did not take effect; system proxy was kept enabled to avoid losing connectivity."
                : "关闭 TUN 模式未生效，当前内核仍处于 TUN 模式。\nDisabling TUN mode did not take effect; core is still in TUN mode.";
            errorDetail = string.IsNullOrEmpty(applyErr) ? baseMsg : (baseMsg + "\n\n" + applyErr);
            return false;
        }
        return true;
    }

    private static string WriteTunEnableToConfigs(bool enable) {
        var utf8NoBom = new UTF8Encoding(false);
        var errs = new List<string>();
        try {
            if (File.Exists(ConfigPath)) {
                string c = File.ReadAllText(ConfigPath, Encoding.UTF8);
                c = UpdateYamlTunEnable(c, enable, SettingsPath);
                File.WriteAllText(ConfigPath, c, utf8NoBom);
            }
        } catch (Exception ex) {
            AppLogger.Error("WriteTunEnableToConfigs.Config", ex);
            errs.Add(ex.Message);
        }
        try {
            if (File.Exists(NativeConfigPath)) {
                string c = File.ReadAllText(NativeConfigPath, Encoding.UTF8);
                c = UpdateYamlTunEnable(c, enable, SettingsPath);
                File.WriteAllText(NativeConfigPath, c, utf8NoBom);
            }
        } catch (Exception ex) {
            AppLogger.Error("WriteTunEnableToConfigs.Native", ex);
            errs.Add(ex.Message);
        }
        return errs.Count > 0 ? string.Join("\n", errs.ToArray()) : "";
    }

    public static bool TryHandleTunChange(bool enable, out bool actualTunEnabled, out string errorDetail) {
        actualTunEnabled = IsTunEnabledInConfigFile();
        errorDetail = "";
        string writeErr = WriteTunEnableToConfigs(enable);

        if (IsCoreRunning()) {
            int cPort = GetConfiguredControllerPort();
            string cPortStr = cPort.ToString();
            string activeCfg = (GetRunMode() == "native" && File.Exists(NativeConfigPath)) ? NativeConfigPath : ConfigPath;
            string reloadErr = "";
            string applyErr = writeErr;
            if (!ReloadCoreConfig(activeCfg, out reloadErr, true)) {
                AppLogger.Error("HandleTunChange.ReloadCoreConfig", reloadErr);
                bool patched = CoreApiHelper.TryPatchTun(enable, cPortStr, 2500);
                if (!patched) {
                    applyErr = string.IsNullOrEmpty(reloadErr) ? "PATCH /configs tun failed" : reloadErr;
                }
            }

            bool? liveTun = null;
            for (int i = 0; i < 5; i++) {
                liveTun = QueryLiveTunState(cPort, 300);
                if (liveTun.HasValue && liveTun.Value == enable) break;
                Thread.Sleep(100);
            }

            bool shouldEnableSysProxy;
            bool ok = EvaluateTunTransitionOutcome(
                enable,
                true,
                liveTun,
                IsTunEnabledInConfigFile(),
                applyErr,
                out actualTunEnabled,
                out shouldEnableSysProxy,
                out errorDetail);

            if (!ok) {
                WriteTunEnableToConfigs(actualTunEnabled);
            }
            SetSystemProxy(shouldEnableSysProxy);
            FlushDns();
            try { CoreApiHelper.CloseAllConnections(cPortStr); } catch {}
            return ok;
        } else {
            SetSystemProxy(false);
            bool unusedSysProxy;
            bool ok = EvaluateTunTransitionOutcome(
                enable,
                false,
                null,
                IsTunEnabledInConfigFile(),
                writeErr,
                out actualTunEnabled,
                out unusedSysProxy,
                out errorDetail);
            FlushDns();
            return ok;
        }
    }

    public static void HandleTunChange(bool enable) {
        bool unusedActual;
        string unusedErr;
        TryHandleTunChange(enable, out unusedActual, out unusedErr);
    }

    public static void RecoverAfterSystemResume() {
        try {
            if (!IsCoreRunning()) {
                HealOrphanSystemProxy();
                FlushDns();
                return;
            }
            int cPort = GetConfiguredControllerPort();
            string cPortStr = cPort.ToString();
            FlushDns();
            CoreApiHelper.CloseAllConnections(cPortStr, 1000);
            bool expectTun = IsTunEnabledInConfigFile();
            bool? liveTun = QueryLiveTunState(cPort, 600);
            if (expectTun && liveTun.HasValue && !liveTun.Value) {
                AppLogger.Error("PowerResume", "TUN dropped after system resume; attempting to re-enable.");
                bool patched = CoreApiHelper.TryPatchTun(true, cPortStr, 2500);
                if (patched) {
                    SetSystemProxy(false);
                } else {
                    SetSystemProxy(true);
                }
            } else if (liveTun.HasValue) {
                SetSystemProxy(!liveTun.Value);
            }
        } catch (Exception ex) {
            AppLogger.Error("RecoverAfterSystemResume", ex);
        }
    }
    }
}
