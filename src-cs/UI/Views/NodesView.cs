using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.Core;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.UI.Views
{
    public partial class NodesView : UserControl
    {
        public Panel PnlTopTabs;
        public TabPillButton TabBtnGroups;
        public TabPillButton TabBtnProviders;
        public OutboundModeSwitch OutboundSwitch;

        public CompositedPanel PnlSubGroups;
        public CompositedPanel PnlSubProviders;

        private string _baseUrl = "http://127.0.0.1:9090";
        private Dictionary<string, bool> _collapseGroupMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, bool> _collapseProviderMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private bool _suppressOutboundChange = false;
        private bool _isTabSwitching = false;
        private bool _groupsRendered = false;
        private bool _providersRendered = false;
        private int _lastAutoDelayTestTick = 0;
        private int _lastStaleReloadTick = 0;
        private int _bgProviderRefreshInFlight = 0;

        public bool HasRenderedAny
        {
            get { return _groupsRendered || _providersRendered; }
        }

        private static int CalcGridHeight(int itemCount)
        {
            if (itemCount <= 0) return 0;
            int rows = (int)Math.Ceiling(itemCount / 3.0);
            return (rows - 1) * (46 + 6) + 46 + 12;
        }

        private class GroupItemTag
        {
            public int ColIndex;
            public bool IsHeader;
            public bool IsGrid;
            public bool IsExpanded;
            public bool Rendered;
            public bool IsSpacer;
            public ProxyGridPanel GridPanel;
            public string GroupName;
            public List<string> NodeNames;
            public Dictionary<string, object> ProxiesDict;
        }

        private class ProviderItemTag
        {
            public int ColIndex;
            public bool IsHeader;
            public bool IsGrid;
            public bool IsExpanded;
            public bool Rendered;
            public ProxyGridPanel GridPanel;
            public string ProviderName;
            public ArrayList ProxiesList;
        }

        public NodesView()
        {
            this.DoubleBuffered = true;
            this.BackColor = Theme.ColorBg;
            this.Size = new Size(760, 366);
            InitializeComponents();
        }

        private void InitializeComponents()
        {
            PnlTopTabs = new Panel
            {
                Location = new Point(16, 9),
                Size = new Size(728, 36),
                BackColor = Theme.ColorBg
            };
            this.Controls.Add(PnlTopTabs);

            TabBtnGroups = new TabPillButton
            {
                Location = new Point(0, 1),
                Size = new Size(130, 34),
                Title = "代理组",
                SubTitle = "Groups",
                Badge = "",
                Active = true,
                ActiveBg = Theme.ColorStop,
                NormalBg = Theme.ColorPanelBg,
                BorderCol = Theme.ColorBorder,
                NormalFg = Theme.ColorText
            };
            TabBtnGroups.Click += (s, e) => SwitchTab(true);
            PnlTopTabs.Controls.Add(TabBtnGroups);

            TabBtnProviders = new TabPillButton
            {
                Location = new Point(138, 1),
                Size = new Size(140, 34),
                Title = "代理集合",
                SubTitle = "Providers",
                Badge = "",
                Active = false,
                ActiveBg = Theme.ColorStop,
                NormalBg = Theme.ColorPanelBg,
                BorderCol = Theme.ColorBorder,
                NormalFg = Theme.ColorText
            };
            TabBtnProviders.Click += (s, e) => SwitchTab(false);
            PnlTopTabs.Controls.Add(TabBtnProviders);

            OutboundSwitch = new OutboundModeSwitch
            {
                Location = new Point(508, 1),
                Size = new Size(216, 34),
                SwitchBgColor = Theme.ColorPanelBg,
                SwitchBorderColor = Theme.ColorPanelBorder,
                ActiveColorTop = Theme.ColorSwitchTop,
                ActiveColorBottom = Theme.ColorSwitchBottom,
                InactiveTextColor = Theme.ColorSwitchInactiveText,
                InactiveSubTextColor = Theme.ColorSwitchInactiveSub,
                HoverBgColor = Color.White
            };
            OutboundSwitch.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressOutboundChange) return;
                string mode = OutboundSwitch.SelectedMode.ToLowerInvariant();
                SyncOutboundModeAsync(mode);
            };
            PnlTopTabs.Controls.Add(OutboundSwitch);

            PnlSubGroups = new CompositedPanel
            {
                Location = new Point(16, 50),
                Size = new Size(728, 306),
                AutoScroll = true,
                BackColor = Theme.ColorBg,
                Visible = true
            };
            PnlSubGroups.Scroll += (s, e) => { try { NodeBubbleToolTip.Instance.HideTip(); } catch { } PnlSubGroups.Invalidate(true); };
            PnlSubGroups.MouseWheel += (s, e) => { try { NodeBubbleToolTip.Instance.HideTip(); } catch { } PnlSubGroups.Invalidate(true); };
            this.Controls.Add(PnlSubGroups);

            PnlSubProviders = new CompositedPanel
            {
                Location = new Point(16, 50),
                Size = new Size(728, 306),
                AutoScroll = true,
                BackColor = Theme.ColorBg,
                Visible = false
            };
            PnlSubProviders.Scroll += (s, e) => { try { NodeBubbleToolTip.Instance.HideTip(); } catch { } PnlSubProviders.Invalidate(true); };
            PnlSubProviders.MouseWheel += (s, e) => { try { NodeBubbleToolTip.Instance.HideTip(); } catch { } PnlSubProviders.Invalidate(true); };
            this.Controls.Add(PnlSubProviders);
        }

        private void SyncOutboundModeAsync(string targetMode)
        {
            int port = CoreLifecycleEngine.GetConfiguredControllerPort();
            string portStr = (port > 0 ? port : 9090).ToString();

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    CoreApiHelper.PatchMode(targetMode, portStr);
                }
                catch { }

                try
                {
                    string activeCfg = string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase)
                        ? ConfigManager.OriginalYamlPath
                        : ConfigManager.ConfigYamlPath;

                    if (File.Exists(activeCfg))
                    {
                        string rawCfg = File.ReadAllText(activeCfg, Encoding.UTF8);
                        string newCfg = rawCfg;
                        if (Regex.IsMatch(rawCfg, @"(?m)^mode\s*:"))
                        {
                            newCfg = new Regex(@"(?m)^mode\s*:\s*[^\r\n]*").Replace(rawCfg, "mode: " + targetMode, 1);
                        }
                        else
                        {
                            Match mAllow = Regex.Match(rawCfg, @"(?m)^allow-lan\s*:\s*[^\r\n]*\r?\n");
                            if (mAllow.Success)
                            {
                                newCfg = rawCfg.Replace(mAllow.Value, mAllow.Value + "mode: " + targetMode + "\r\n");
                            }
                            else
                            {
                                newCfg = "mode: " + targetMode + "\r\n" + rawCfg;
                            }
                        }

                        if (!string.Equals(newCfg, rawCfg, StringComparison.Ordinal))
                        {
                            File.WriteAllText(activeCfg, newCfg, new UTF8Encoding(false));
                        }
                    }

                    if (CoreLifecycleEngine.HasActiveOverrides() && File.Exists(CoreLifecycleEngine.RuntimeConfigPath))
                    {
                        string rtRaw = File.ReadAllText(CoreLifecycleEngine.RuntimeConfigPath, Encoding.UTF8);
                        string rtNew = rtRaw;
                        if (Regex.IsMatch(rtRaw, @"(?m)^mode\s*:"))
                        {
                            rtNew = new Regex(@"(?m)^mode\s*:\s*[^\r\n]*").Replace(rtRaw, "mode: " + targetMode, 1);
                        }
                        else
                        {
                            Match mAllow = Regex.Match(rtRaw, @"(?m)^allow-lan\s*:\s*[^\r\n]*\r?\n");
                            if (mAllow.Success)
                            {
                                rtNew = rtRaw.Replace(mAllow.Value, mAllow.Value + "mode: " + targetMode + "\r\n");
                            }
                            else
                            {
                                rtNew = "mode: " + targetMode + "\r\n" + rtRaw;
                            }
                        }
                        if (!string.Equals(rtNew, rtRaw, StringComparison.Ordinal))
                        {
                            File.WriteAllText(CoreLifecycleEngine.RuntimeConfigPath, rtNew, new UTF8Encoding(false));
                        }
                    }
                }
                catch { }
            });
        }

        public void ResetViews()
        {
            _groupsRendered = false;
            _providersRendered = false;
            _lastAutoDelayTestTick = 0;
            _lastStaleReloadTick = 0;
            if (PnlSubGroups != null) Win32.SafeClearControls(PnlSubGroups);
            if (PnlSubProviders != null) Win32.SafeClearControls(PnlSubProviders);
        }

        public void SyncFromPreloadCache()
        {
            if (!CoreLifecycleEngine.IsCoreRunning()) return;
            bool isNative = string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase);
            int port = CoreLifecycleEngine.GetConfiguredControllerPort();
            _baseUrl = "http://127.0.0.1:" + (port > 0 ? port : 9090);

            if (!string.IsNullOrEmpty(ProxyPreloadHelper.CachedProxiesJson))
            {
                if (_groupsRendered && PnlSubGroups != null && PnlSubGroups.Controls.Count > 0)
                {
                    SyncProxyGroupsCardDelays(ProxyPreloadHelper.CachedProxiesJson);
                }
                else if (this.Visible)
                {
                    RenderProxies(ProxyPreloadHelper.CachedProxiesJson);
                }
            }
            if (!isNative && !string.IsNullOrEmpty(ProxyPreloadHelper.CachedProvidersJson))
            {
                if (_providersRendered && PnlSubProviders != null && PnlSubProviders.Controls.Count > 0)
                {
                    SyncProxyProvidersCards(ProxyPreloadHelper.CachedProvidersJson);
                }
                else if (this.Visible)
                {
                    RenderProviders(ProxyPreloadHelper.CachedProvidersJson);
                }
            }
        }

        private void ApplyNativeModeTabState(bool isNative)
        {
            if (TabBtnGroups != null) TabBtnGroups.Visible = true;
            if (isNative)
            {
                if (TabBtnProviders != null)
                {
                    TabBtnProviders.Visible = false;
                    TabBtnProviders.Active = false;
                }
                if (TabBtnGroups != null) TabBtnGroups.Active = true;
                if (PnlSubProviders != null) PnlSubProviders.Visible = false;
                if (PnlSubGroups != null) PnlSubGroups.Visible = true;
            }
            else
            {
                if (TabBtnProviders != null) TabBtnProviders.Visible = true;
                if (ProxyPreloadHelper.CachedProvidersCount > 0 && TabBtnProviders != null)
                {
                    TabBtnProviders.Badge = ProxyPreloadHelper.CachedProvidersCount.ToString();
                }
            }
        }

        private void SwitchTab(bool showGroups)
        {
            if (_isTabSwitching) return;
            _isTabSwitching = true;
            try
            {
                try { NodeBubbleToolTip.Instance.HideTip(); } catch { }

                bool isNative = string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase);
                if (isNative && !showGroups) showGroups = true;

                TabBtnGroups.Active = showGroups;
                TabBtnProviders.Active = !showGroups;
                TabBtnGroups.Invalidate();
                TabBtnProviders.Invalidate();

                if (showGroups)
                {
                    PnlSubProviders.Visible = false;
                    PnlSubGroups.Visible = true;
                    PnlSubGroups.BringToFront();
                    if (!_groupsRendered || PnlSubGroups.Controls.Count == 0)
                    {
                        RefreshData();
                    }
                    else
                    {
                        UpdateDoubleColumnLayout(PnlSubGroups);
                        int port = CoreLifecycleEngine.GetConfiguredControllerPort();
                        string baseUrl = "http://127.0.0.1:" + (port > 0 ? port : 9090);
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            string liveRaw = CoreApiHelper.HttpGet(baseUrl + "/proxies", 1500);
                            if (string.IsNullOrEmpty(liveRaw) || this.IsDisposed || !this.IsHandleCreated) return;
                            ProxyPreloadHelper.CachedProxiesJson = liveRaw;
                            try
                            {
                                this.BeginInvoke((MethodInvoker)delegate
                                {
                                    SyncProxyGroupsCardDelays(liveRaw);
                                    TriggerAutoProxyDelayTest(false);
                                });
                            }
                            catch { }
                        });
                    }
                }
                else
                {
                    PnlSubGroups.Visible = false;
                    PnlSubProviders.Visible = true;
                    PnlSubProviders.BringToFront();
                    if (!_providersRendered || PnlSubProviders.Controls.Count == 0)
                    {
                        RefreshProvidersOnly();
                    }
                    else
                    {
                        UpdateDoubleColumnLayout(PnlSubProviders);
                        RefreshProvidersOnly();
                    }
                }
            }
            finally
            {
                _isTabSwitching = false;
            }
        }

        public void RefreshData()
        {
            bool isNative = string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase);

            if (!CoreLifecycleEngine.IsCoreRunning())
            {
                _groupsRendered = false;
                _providersRendered = false;
                if (PnlTopTabs != null) PnlTopTabs.Visible = false;
                if (PnlSubProviders != null) PnlSubProviders.Visible = false;
                TabBtnGroups.Badge = "";
                TabBtnProviders.Badge = "";

                if (PnlSubGroups != null && PnlSubGroups.Controls.Count == 1 && PnlSubGroups.Controls[0] is Label &&
                    string.Equals(PnlSubGroups.Controls[0].Tag as string, "core_stopped", StringComparison.Ordinal))
                {
                    PnlSubGroups.Location = new Point(16, 16);
                    PnlSubGroups.Size = new Size(728, 340);
                    PnlSubGroups.Visible = true;
                    return;
                }

                Win32.SafeClearControls(PnlSubGroups);
                Win32.SafeClearControls(PnlSubProviders);

                if (PnlSubGroups != null)
                {
                    PnlSubGroups.Location = new Point(16, 16);
                    PnlSubGroups.Size = new Size(728, 340);
                    PnlSubGroups.Visible = true;
                }

                Label lbl = new Label
                {
                    Tag = "core_stopped",
                    Text = "● Core service is not running\nPlease start the proxy service on [Panel] before managing nodes",
                    Font = DpiFont.Get("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
                    ForeColor = Theme.ColorTextDisabled,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Dock = DockStyle.Fill
                };
                PnlSubGroups.Controls.Add(lbl);
                return;
            }

            if (PnlTopTabs != null) PnlTopTabs.Visible = true;
            if (OutboundSwitch != null) OutboundSwitch.Visible = true;
            ApplyNativeModeTabState(isNative);

            if (PnlSubGroups != null)
            {
                PnlSubGroups.Location = new Point(16, 50);
                PnlSubGroups.Size = new Size(728, 306);
                PnlSubGroups.Visible = TabBtnGroups.Active;
            }
            if (PnlSubProviders != null)
            {
                PnlSubProviders.Visible = !isNative && TabBtnProviders.Active;
            }

            int port = CoreLifecycleEngine.GetConfiguredControllerPort();
            string portStr = (port > 0 ? port : 9090).ToString();
            _baseUrl = "http://127.0.0.1:" + portStr;

            // 先秒展缓存（避免已渲染状态下反复清空控件引起闪烁或滚动位置跳动）
            if (!_groupsRendered && !string.IsNullOrEmpty(ProxyPreloadHelper.CachedProxiesJson))
            {
                RenderProxies(ProxyPreloadHelper.CachedProxiesJson);
            }
            if (!isNative && !_providersRendered && !string.IsNullOrEmpty(ProxyPreloadHelper.CachedProvidersJson))
            {
                RenderProviders(ProxyPreloadHelper.CachedProvidersJson);
            }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                string currentMode = null;
                try { currentMode = CoreApiHelper.GetCurrentMode(portStr); } catch { }

                string providersJson = null;
                if (!isNative)
                {
                    providersJson = CoreApiHelper.HttpGet(_baseUrl + "/providers/proxies", 3000);
                    if (!string.IsNullOrEmpty(providersJson))
                    {
                        ProxyPreloadHelper.CachedProvidersJson = providersJson;
                    }
                }

                int proxiesStatus;
                string proxiesErr;
                string proxiesJson = CoreApiHelper.HttpGetWithStatus(_baseUrl + "/proxies", 3000, out proxiesStatus, out proxiesErr);
                if (!string.IsNullOrEmpty(proxiesJson))
                {
                    ProxyPreloadHelper.CachedProxiesJson = proxiesJson;
                }

                if (this.IsDisposed || !this.IsHandleCreated) return;

                try
                {
                    this.BeginInvoke((MethodInvoker)delegate
                    {
                        if (!string.IsNullOrEmpty(currentMode))
                        {
                            _suppressOutboundChange = true;
                            try { OutboundSwitch.SelectedMode = currentMode; }
                            finally { _suppressOutboundChange = false; }
                        }

                        if (!string.IsNullOrEmpty(proxiesJson))
                        {
                            if (_groupsRendered && PnlSubGroups != null && PnlSubGroups.Controls.Count > 0)
                            {
                                SyncProxyGroupsCardDelays(proxiesJson);
                            }
                            else
                            {
                                RenderProxies(proxiesJson);
                            }
                            TriggerAutoProxyDelayTest(false);
                        }
                        else if (!_groupsRendered && CoreLifecycleEngine.IsCoreRunning())
                        {
                            ShowApiErrorPlaceholder(proxiesStatus, proxiesErr);
                        }
                        if (!isNative && !string.IsNullOrEmpty(providersJson))
                        {
                            if (_providersRendered && PnlSubProviders != null && PnlSubProviders.Controls.Count > 0)
                            {
                                SyncProxyProvidersCards(providersJson);
                            }
                            else
                            {
                                RenderProviders(providersJson);
                            }
                        }
                    });
                }
                catch { }
            });
        }

        private void ShowApiErrorPlaceholder(int statusCode, string errorMsg)
        {
            if (PnlSubGroups == null) return;
            Win32.SafeClearControls(PnlSubGroups);
            string text;
            if (statusCode == 401)
            {
                text = "● 控制接口鉴权失败（HTTP 401）：运行中核心的 Secret 与当前配置不一致\n请前往 [面板] 重启核心，或在 [高级] 中检查 Secret\nController authentication failed (HTTP 401). Please restart core on [Panel] or check Secret in [Advanced].";
            }
            else
            {
                string codeTag = statusCode > 0 ? (" [HTTP " + statusCode + "]") : "";
                string detail = !string.IsNullOrEmpty(errorMsg) ? ("\n" + errorMsg) : "";
                text = "● 无法连接控制接口 " + _baseUrl + codeTag + "\n请等待内核初始化完成，或在 [面板] 重启核心\nUnable to reach controller API at " + _baseUrl + codeTag + "." + detail;
            }
            Label lbl = new Label
            {
                Tag = "api_error",
                Text = text,
                Font = DpiFont.Get("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                ForeColor = Theme.ColorTextDisabled,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill
            };
            PnlSubGroups.Controls.Add(lbl);
        }

        private void RefreshProvidersOnly()
        {
            if (!CoreLifecycleEngine.IsCoreRunning()) return;
            if (string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase)) return;

            int port = CoreLifecycleEngine.GetConfiguredControllerPort();
            _baseUrl = "http://127.0.0.1:" + (port > 0 ? port : 9090);

            if (!_providersRendered && !string.IsNullOrEmpty(ProxyPreloadHelper.CachedProvidersJson))
            {
                RenderProviders(ProxyPreloadHelper.CachedProvidersJson);
            }
            else if (_providersRendered && !string.IsNullOrEmpty(ProxyPreloadHelper.CachedProvidersJson))
            {
                SyncProxyProvidersCards(ProxyPreloadHelper.CachedProvidersJson);
            }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                string raw = CoreApiHelper.HttpGet(_baseUrl + "/providers/proxies", 3000);
                if (string.IsNullOrEmpty(raw)) return;
                ProxyPreloadHelper.CachedProvidersJson = raw;
                if (this.IsDisposed || !this.IsHandleCreated) return;
                try
                {
                    this.BeginInvoke((MethodInvoker)delegate
                    {
                        if (_providersRendered && PnlSubProviders != null && PnlSubProviders.Controls.Count > 0)
                        {
                            SyncProxyProvidersCards(raw);
                        }
                        else
                        {
                            RenderProviders(raw);
                        }
                    });
                }
                catch { }
            });
        }

        private Dictionary<string, string> GetConfigGroupIcons()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string cfg = CoreLifecycleEngine.GetActiveBaseConfigPath();
                if (!File.Exists(cfg)) return map;

                string[] lines = File.ReadAllLines(cfg, Encoding.UTF8);
                bool inGroups = false;
                string curName = null;
                foreach (string rawLine in lines)
                {
                    string trim = rawLine.Trim();
                    if (trim.StartsWith("proxy-groups:")) { inGroups = true; curName = null; continue; }
                    if (inGroups && rawLine.Length > 0 && !char.IsWhiteSpace(rawLine[0]) && !trim.StartsWith("#"))
                    {
                        break;
                    }
                    if (!inGroups) continue;

                    Match mName = Regex.Match(trim, @"^-\s*name\s*:\s*['""]?([^'""#\r\n]+)['""]?");
                    if (mName.Success)
                    {
                        curName = mName.Groups[1].Value.Trim();
                        continue;
                    }
                    if (!string.IsNullOrEmpty(curName))
                    {
                        Match mIcon = Regex.Match(trim, @"^icon\s*:\s*['""]?([^'""#\s]+)['""]?");
                        if (mIcon.Success)
                        {
                            map[curName] = mIcon.Groups[1].Value.Trim();
                        }
                    }
                }
            }
            catch { }
            return map;
        }

        private int GetEffectiveDelayValue(string nodeName, Dictionary<string, object> proxiesDict)
        {
            if (string.IsNullOrEmpty(nodeName) || proxiesDict == null) return 0;
            if (!proxiesDict.ContainsKey(nodeName)) return 0;

            var detail = proxiesDict[nodeName] as Dictionary<string, object>;
            if (detail == null) return 0;

            if (detail.ContainsKey("history"))
            {
                var hist = detail["history"] as ArrayList;
                if (hist != null && hist.Count > 0)
                {
                    var last = hist[hist.Count - 1] as Dictionary<string, object>;
                    if (last != null && last.ContainsKey("delay"))
                    {
                        try { return Convert.ToInt32(last["delay"]); } catch { }
                    }
                }
            }
            return 0;
        }

        private string GetStringVal(Dictionary<string, object> dict, string key, string defVal = "")
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return defVal;
            return dict[key].ToString();
        }

        private List<string> ExtractSortedValidGroups(
            Dictionary<string, object> proxiesDict,
            out Dictionary<string, Dictionary<string, object>> validGroupData)
        {
            validGroupData = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            var groupNames = new List<string>();
            if (proxiesDict == null) return groupNames;

            foreach (var kv in proxiesDict)
            {
                var item = kv.Value as Dictionary<string, object>;
                if (item == null) continue;
                if (string.Equals(kv.Key, "GLOBAL", StringComparison.OrdinalIgnoreCase)) continue;
                if (item.ContainsKey("hidden") && Convert.ToBoolean(item["hidden"])) continue;

                var allArr = item.ContainsKey("all") ? (item["all"] as ArrayList) : null;
                if (allArr == null || allArr.Count == 0) continue;

                bool hasRealNode = false;
                foreach (object obj in allArr)
                {
                    if (obj != null && obj.ToString() != "COMPATIBLE")
                    {
                        hasRealNode = true;
                        break;
                    }
                }
                if (!hasRealNode) continue;

                validGroupData[kv.Key] = item;
                groupNames.Add(kv.Key);
            }

            var orderedByGlobal = new List<string>();
            if (proxiesDict.ContainsKey("GLOBAL"))
            {
                var globalItem = proxiesDict["GLOBAL"] as Dictionary<string, object>;
                if (globalItem != null && globalItem.ContainsKey("all"))
                {
                    var globalAll = globalItem["all"] as ArrayList;
                    if (globalAll != null)
                    {
                        foreach (object o in globalAll)
                        {
                            if (o == null) continue;
                            string gn = o.ToString();
                            if (groupNames.Contains(gn) && !orderedByGlobal.Contains(gn))
                            {
                                orderedByGlobal.Add(gn);
                            }
                        }
                    }
                }
            }
            foreach (string rem in groupNames)
            {
                if (!orderedByGlobal.Contains(rem)) orderedByGlobal.Add(rem);
            }

            var sortedGroups = new List<string>();
            if (orderedByGlobal.Contains("Main Proxy"))
            {
                sortedGroups.Add("Main Proxy");
                foreach (string gn in orderedByGlobal)
                {
                    if (gn != "Main Proxy") sortedGroups.Add(gn);
                }
            }
            else
            {
                sortedGroups.AddRange(orderedByGlobal);
            }
            return sortedGroups;
        }

        private static List<string> ExtractGroupNodeNames(Dictionary<string, object> grp)
        {
            var nodeNames = new List<string>();
            if (grp != null && grp.ContainsKey("all"))
            {
                var rawAll = grp["all"] as ArrayList;
                if (rawAll != null)
                {
                    foreach (object o in rawAll)
                    {
                        if (o != null) nodeNames.Add(o.ToString());
                    }
                }
            }
            return nodeNames;
        }

        private void RenderProxies(string proxiesJson)
        {
            if (string.IsNullOrEmpty(proxiesJson)) return;
            try
            {
                try { NodeBadgeHelper.RegisterRawJson(proxiesJson); } catch { }

                var jss = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = jss.Deserialize<Dictionary<string, object>>(proxiesJson);
                if (root == null || !root.ContainsKey("proxies")) return;

                var proxiesDict = root["proxies"] as Dictionary<string, object>;
                if (proxiesDict == null) return;

                Dictionary<string, Dictionary<string, object>> validGroupData;
                List<string> sortedGroups = ExtractSortedValidGroups(proxiesDict, out validGroupData);

                TabBtnGroups.Badge = sortedGroups.Count.ToString();

                Dictionary<string, string> iconsMap = GetConfigGroupIcons();
                var preloadIcons = new List<string>();
                foreach (string gn in sortedGroups)
                {
                    var gItem = validGroupData[gn];
                    string u = GetStringVal(gItem, "icon");
                    if (string.IsNullOrEmpty(u) && iconsMap.ContainsKey(gn)) u = iconsMap[gn];
                    if (!string.IsNullOrEmpty(u)) preloadIcons.Add(u);
                }
                if (preloadIcons.Count > 0)
                {
                    try { GroupIconHelper.PreloadIcons(preloadIcons.ToArray()); } catch { }
                }

                int prevScrollY = PnlSubGroups != null ? Math.Abs(PnlSubGroups.AutoScrollPosition.Y) : 0;

                PnlSubGroups.SuspendLayout();
                Win32.SafeClearControls(PnlSubGroups);

                var controlsList = new List<Control>();
                string firstGroup = sortedGroups.Count > 0 ? sortedGroups[0] : "";

                for (int gIdx = 0; gIdx < sortedGroups.Count; gIdx++)
                {
                    string gName = sortedGroups[gIdx];
                    var grp = validGroupData[gName];
                    string activeNode = GetStringVal(grp, "now");
                    string gType = GetStringVal(grp, "type", "SELECTOR").ToUpperInvariant();

                    var nodeNames = ExtractGroupNodeNames(grp);

                    int colIdx = gIdx % 2;
                    bool isExpanded = _collapseGroupMap.ContainsKey(gName)
                        ? _collapseGroupMap[gName]
                        : (gName == "Main Proxy" || gName == firstGroup);

                    string iconUrl = GetStringVal(grp, "icon");
                    if (string.IsNullOrEmpty(iconUrl) && iconsMap.ContainsKey(gName)) iconUrl = iconsMap[gName];

                    string activeIconUrl = "";
                    if (!string.IsNullOrEmpty(activeNode))
                    {
                        if (iconsMap.ContainsKey(activeNode)) activeIconUrl = iconsMap[activeNode];
                        else if (proxiesDict.ContainsKey(activeNode))
                        {
                            activeIconUrl = GetStringVal(proxiesDict[activeNode] as Dictionary<string, object>, "icon");
                        }
                    }

                    var headCard = new ProxyGroupHeaderCard
                    {
                        GroupName = gName,
                        GroupType = gType,
                        ActiveNodeName = activeNode,
                        ActiveNodeIconUrl = activeIconUrl,
                        IconUrl = iconUrl,
                        IsExpanded = isExpanded,
                        Size = new Size(346, 46),
                        CardBgColor = Theme.ColorPanelBg,
                        CardBorderColor = Theme.ColorPanelBorder
                    };

                    int gridH = CalcGridHeight(nodeNames.Count);

                    var pnlGrid = new ProxyGridPanel
                    {
                        BorderRadius = 7,
                        CardBgColor = Color.White,
                        BackColor = Color.White,
                        CardBorderColor = Color.FromArgb(160, 155, 145),
                        Size = new Size(346, gridH),
                        Visible = isExpanded
                    };

                    pnlGrid.Tag = new GroupItemTag
                    {
                        ColIndex = colIdx,
                        IsGrid = true,
                        IsExpanded = isExpanded,
                        Rendered = false
                    };

                    headCard.Tag = new GroupItemTag
                    {
                        ColIndex = colIdx,
                        IsHeader = true,
                        GridPanel = pnlGrid,
                        GroupName = gName,
                        NodeNames = nodeNames,
                        ProxiesDict = proxiesDict
                    };

                    if (isExpanded)
                    {
                        PopulateGroupNodes(pnlGrid, gName, nodeNames, activeNode, proxiesDict, headCard, iconsMap);
                        CheckAndStartGroupDelayTest(pnlGrid, gName, headCard);
                    }

                    headCard.OnHeaderToggleClick += (s, e) =>
                    {
                        var ctx = headCard.Tag as GroupItemTag;
                        if (ctx == null) return;
                        var grid = ctx.GridPanel;
                        var gTag = grid.Tag as GroupItemTag;

                        if (!gTag.IsExpanded)
                        {
                            int expectedH = CalcGridHeight(ctx.NodeNames != null ? ctx.NodeNames.Count : 0);
                            if (expectedH > 0 && grid.Height != expectedH)
                            {
                                grid.Size = new Size(346, expectedH);
                            }
                            if (!gTag.Rendered || (ctx.NodeNames != null && grid.Controls.Count != ctx.NodeNames.Count))
                            {
                                if (gTag != null) gTag.Rendered = false;
                                PopulateGroupNodes(grid, ctx.GroupName, ctx.NodeNames, headCard.ActiveNodeName, ctx.ProxiesDict, headCard, iconsMap);
                            }
                            headCard.IsExpanded = true;
                            gTag.IsExpanded = true;
                            grid.Visible = true;
                            _collapseGroupMap[ctx.GroupName] = true;
                            CheckAndStartGroupDelayTest(grid, ctx.GroupName, headCard);
                        }
                        else
                        {
                            headCard.IsExpanded = false;
                            gTag.IsExpanded = false;
                            grid.Visible = false;
                            _collapseGroupMap[ctx.GroupName] = false;
                        }
                        UpdateDoubleColumnLayout(PnlSubGroups);
                    };

                    headCard.OnSpeedTestClick += (s, e) =>
                    {
                        var ctx = headCard.Tag as GroupItemTag;
                        if (ctx == null) return;
                        var grid = ctx.GridPanel;
                        var gTag = grid.Tag as GroupItemTag;

                        if (!gTag.IsExpanded)
                        {
                            int expectedH = CalcGridHeight(ctx.NodeNames != null ? ctx.NodeNames.Count : 0);
                            if (expectedH > 0 && grid.Height != expectedH)
                            {
                                grid.Size = new Size(346, expectedH);
                            }
                            if (!gTag.Rendered || (ctx.NodeNames != null && grid.Controls.Count != ctx.NodeNames.Count))
                            {
                                if (gTag != null) gTag.Rendered = false;
                                PopulateGroupNodes(grid, ctx.GroupName, ctx.NodeNames, headCard.ActiveNodeName, ctx.ProxiesDict, headCard, iconsMap);
                            }
                            headCard.IsExpanded = true;
                            gTag.IsExpanded = true;
                            grid.Visible = true;
                            _collapseGroupMap[ctx.GroupName] = true;
                            UpdateDoubleColumnLayout(PnlSubGroups);
                        }
                        ProxyGroupDelayHelper.StartGroupDelayTest(_baseUrl, ctx.GroupName, 3500, grid, headCard, RequestStaleStructureRefresh);
                    };

                    controlsList.Add(headCard);
                    controlsList.Add(pnlGrid);
                }

                if (controlsList.Count > 0)
                {
                    PnlSubGroups.Controls.AddRange(controlsList.ToArray());
                }
                UpdateDoubleColumnLayout(PnlSubGroups);
                PnlSubGroups.ResumeLayout(true);
                if (prevScrollY > 0)
                {
                    PnlSubGroups.AutoScrollPosition = new Point(0, prevScrollY);
                }
                _groupsRendered = sortedGroups.Count > 0;
            }
            catch { }
        }

        private void CheckAndStartGroupDelayTest(ProxyGridPanel grid, string groupName, ProxyGroupHeaderCard headCard)
        {
            try
            {
                bool needTest = false;
                foreach (Control c in grid.Controls)
                {
                    var nc = c as ProxyNodeCard;
                    if (nc != null && (nc.DelayText == "--" || string.IsNullOrEmpty(nc.DelayText)))
                    {
                        needTest = true;
                        break;
                    }
                }
                if (needTest)
                {
                    ProxyGroupDelayHelper.StartGroupDelayTest(_baseUrl, groupName, 3500, grid, headCard, RequestStaleStructureRefresh);
                }
            }
            catch { }
        }

        private void PopulateGroupNodes(
            ProxyGridPanel grid,
            string groupName,
            List<string> nodeNames,
            string nowNode,
            Dictionary<string, object> proxiesDict,
            ProxyGroupHeaderCard headCard,
            Dictionary<string, string> iconsMap)
        {
            var gTag = grid.Tag as GroupItemTag;
            if (gTag != null && gTag.Rendered && grid.Controls.Count > 0) return;

            grid.SuspendLayout();
            Win32.SafeClearControls(grid);

            int colW = 108;
            int cardH = 46;
            int gapX = 6;
            int gapY = 6;
            int startX = 5;
            int startY = 5;

            var cards = new List<Control>();
            for (int i = 0; i < nodeNames.Count; i++)
            {
                string nName = nodeNames[i];
                Dictionary<string, object> detail = (proxiesDict != null && proxiesDict.ContainsKey(nName))
                    ? proxiesDict[nName] as Dictionary<string, object>
                    : null;

                string nodeIconUrl = GetStringVal(detail, "icon");
                if (string.IsNullOrEmpty(nodeIconUrl) && iconsMap != null && iconsMap.ContainsKey(nName))
                {
                    nodeIconUrl = iconsMap[nName];
                }

                string explicitType = GetStringVal(detail, "type", "PROXY");
                int row = i / 3;
                int col = i % 3;
                int nx = startX + col * (colW + gapX);
                int ny = startY + row * (cardH + gapY);

                int ms = GetEffectiveDelayValue(nName, proxiesDict);
                string delayVal = "--";
                Color delColor = Theme.ColorTextDisabled;
                Color delBg = Color.FromArgb(242, 244, 246);
                if (ms > 0)
                {
                    delayVal = ms + " ms";
                    if (ms < 120)
                    {
                        delColor = Color.FromArgb(25, 135, 84);
                        delBg = Color.FromArgb(232, 247, 238);
                    }
                    else if (ms < 300)
                    {
                        delColor = Color.FromArgb(180, 115, 0);
                        delBg = Color.FromArgb(255, 248, 225);
                    }
                    else
                    {
                        delColor = Color.FromArgb(220, 53, 69);
                        delBg = Color.FromArgb(254, 237, 238);
                    }
                }

                var nCard = new ProxyNodeCard
                {
                    Location = new Point(nx, ny),
                    Size = new Size(colW, cardH),
                    NodeName = nName,
                    NodeType = NodeBadgeHelper.GetNodeType(nName, explicitType),
                    IconUrl = nodeIconUrl,
                    AccentColor = Theme.ColorStop,
                    CardBgColor = Theme.ColorPanelBg,
                    CardBorderColor = Theme.ColorPanelBorder,
                    IsActive = string.Equals(nName, nowNode, StringComparison.Ordinal),
                    DelayText = delayVal,
                    DelayTextColor = delColor,
                    DelayBgColor = delBg
                };

                string capturedNode = nName;
                string capturedIcon = nodeIconUrl;

                nCard.Click += (s, e) =>
                {
                    ProxyGroupDelayHelper.SelectNodeOptimistic(_baseUrl, groupName, capturedNode, capturedIcon, headCard, grid);
                };

                nCard.DelayClick += (s, e) =>
                {
                    ProxyGroupDelayHelper.StartSingleNodeDelayTest(_baseUrl, capturedNode, 3500, nCard, headCard, RequestStaleStructureRefresh);
                };

                cards.Add(nCard);
            }

            grid.Controls.AddRange(cards.ToArray());
            grid.Size = new Size(346, CalcGridHeight(nodeNames.Count));

            if (gTag != null) gTag.Rendered = true;
            grid.ResumeLayout();
        }
    }
}
