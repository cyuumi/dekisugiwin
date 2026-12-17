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
        private static List<string> ExtractValidProviderNames(Dictionary<string, object> provDict)
        {
            var validNames = new List<string>();
            if (provDict == null) return validNames;
            foreach (var kv in provDict)
            {
                if (string.Equals(kv.Key, "default", StringComparison.OrdinalIgnoreCase)) continue;
                var pItem = kv.Value as Dictionary<string, object>;
                if (pItem == null) continue;
                string vt = "";
                if (pItem.ContainsKey("vehicleType") && pItem["vehicleType"] != null)
                {
                    vt = pItem["vehicleType"].ToString();
                }
                if (string.Equals(vt, "Compatible", StringComparison.OrdinalIgnoreCase)) continue;
                validNames.Add(kv.Key);
            }
            return validNames;
        }

        private static ArrayList ExtractProviderProxiesList(Dictionary<string, object> pItem)
        {
            if (pItem != null && pItem.ContainsKey("proxies"))
            {
                var list = pItem["proxies"] as ArrayList;
                if (list != null) return list;
            }
            return new ArrayList();
        }

        private Dictionary<string, object> TryExtractProviderItem(string rawProvJson, string providerName)
        {
            if (string.IsNullOrEmpty(rawProvJson) || string.IsNullOrEmpty(providerName)) return null;
            try
            {
                var jss = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = jss.Deserialize<Dictionary<string, object>>(rawProvJson);
                if (root == null || !root.ContainsKey("providers")) return null;
                var provDict = root["providers"] as Dictionary<string, object>;
                if (provDict != null && provDict.ContainsKey(providerName))
                {
                    return provDict[providerName] as Dictionary<string, object>;
                }
            }
            catch { }
            return null;
        }

        private void EnsureProviderLoadingPlaceholder(ProxyGridPanel grid, string providerName)
        {
            if (grid == null) return;
            var gTag = grid.Tag as ProviderItemTag;
            if (gTag != null) gTag.Rendered = false;
            grid.SuspendLayout();
            Win32.SafeClearControls(grid);
            var lbl = new Label
            {
                Text = "正在加载订阅节点，请稍候...",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = Theme.ColorTextDisabled,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(8, 8),
                Size = new Size(330, 36)
            };
            grid.Controls.Add(lbl);
            grid.Size = new Size(346, 54);
            grid.ResumeLayout();
        }

        private void TriggerBackgroundProviderRefresh()
        {
            if (!CoreLifecycleEngine.IsCoreRunning()) return;
            if (Interlocked.CompareExchange(ref _bgProviderRefreshInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        Thread.Sleep(450);
                        if (this.IsDisposed || !this.IsHandleCreated) break;
                        string raw = CoreApiHelper.HttpGet(_baseUrl + "/providers/proxies", 2500, "");
                        if (!string.IsNullOrEmpty(raw))
                        {
                            ProxyPreloadHelper.CachedProvidersJson = raw;
                            bool hasLoaded = ProxyPreloadHelper.HasLoadedExternalProviders(raw);
                            try
                            {
                                this.BeginInvoke((MethodInvoker)delegate
                                {
                                    if (!this.IsDisposed) SyncProxyProvidersCards(raw);
                                });
                            }
                            catch { }
                            if (hasLoaded) break;
                        }
                    }
                }
                catch { }
                finally
                {
                    _bgProviderRefreshInFlight = 0;
                }
            });
        }

        private bool EnsureProviderGridPopulated(ProxyProviderCard card)
        {
            if (card == null) return false;
            var ctx = card.Tag as ProviderItemTag;
            if (ctx == null || ctx.GridPanel == null) return false;
            var grid = ctx.GridPanel;
            var gTag = grid.Tag as ProviderItemTag;

            if (ctx.ProxiesList == null || ctx.ProxiesList.Count == 0 ||
                string.Equals(card.UpdateTime, "Never", StringComparison.OrdinalIgnoreCase))
            {
                Dictionary<string, object> pItem = TryExtractProviderItem(ProxyPreloadHelper.CachedProvidersJson, ctx.ProviderName);
                ArrayList list = ExtractProviderProxiesList(pItem);
                if (list.Count == 0 && CoreLifecycleEngine.IsCoreRunning())
                {
                    string liveRaw = CoreApiHelper.HttpGet(_baseUrl + "/providers/proxies", 1800, "");
                    if (!string.IsNullOrEmpty(liveRaw))
                    {
                        try { NodeBadgeHelper.RegisterRawJson(liveRaw); } catch { }
                        ProxyPreloadHelper.CachedProvidersJson = liveRaw;
                        pItem = TryExtractProviderItem(liveRaw, ctx.ProviderName);
                        list = ExtractProviderProxiesList(pItem);
                    }
                }
                if (pItem != null)
                {
                    UpdateProviderCardMeta(card, pItem, ctx.ProviderName);
                }
                if (list != null && list.Count > 0)
                {
                    ctx.ProxiesList = list;
                    if (gTag != null) gTag.Rendered = false;
                }
            }

            if (ctx.ProxiesList != null && ctx.ProxiesList.Count > 0)
            {
                int expectedH = CalcGridHeight(ctx.ProxiesList.Count);
                if (grid.Height != expectedH)
                {
                    grid.Size = new Size(346, expectedH);
                }
                if (gTag == null || !gTag.Rendered || grid.Controls.Count != ctx.ProxiesList.Count || !(grid.Controls[0] is ProxyNodeCard))
                {
                    if (gTag != null) gTag.Rendered = false;
                    PopulateProviderNodes(grid, ctx.ProviderName, ctx.ProxiesList);
                }
                return true;
            }

            EnsureProviderLoadingPlaceholder(grid, ctx.ProviderName);
            TriggerBackgroundProviderRefresh();
            return false;
        }

        private void RenderProviders(string providersJson)
        {
            if (string.IsNullOrEmpty(providersJson)) return;
            try
            {
                try { NodeBadgeHelper.RegisterRawJson(providersJson); } catch { }

                var jss = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = jss.Deserialize<Dictionary<string, object>>(providersJson);
                if (root == null || !root.ContainsKey("providers")) return;

                var provDict = root["providers"] as Dictionary<string, object>;
                if (provDict == null) return;

                int prevScrollY = PnlSubProviders != null ? Math.Abs(PnlSubProviders.AutoScrollPosition.Y) : 0;

                PnlSubProviders.SuspendLayout();
                Win32.SafeClearControls(PnlSubProviders);

                var validNames = ExtractValidProviderNames(provDict);

                TabBtnProviders.Badge = validNames.Count.ToString();
                ProxyPreloadHelper.CachedProvidersCount = validNames.Count;

                var provControls = new List<Control>();

                for (int pIdx = 0; pIdx < validNames.Count; pIdx++)
                {
                    string pName = validNames[pIdx];
                    var pItem = provDict[pName] as Dictionary<string, object>;
                    int colIdx = pIdx % 2;
                    bool isExpanded = _collapseProviderMap.ContainsKey(pName) && _collapseProviderMap[pName];

                    var card = new ProxyProviderCard
                    {
                        ProviderName = pName,
                        IsExpanded = isExpanded,
                        Size = new Size(346, 90),
                        CardBgColor = Theme.ColorPanelBg,
                        CardBorderColor = Theme.ColorPanelBorder
                    };
                    UpdateProviderCardMeta(card, pItem, pName);

                    ArrayList pList = ExtractProviderProxiesList(pItem);
                    int gridH = CalcGridHeight(pList.Count);

                    var pnlGrid = new ProxyGridPanel
                    {
                        BorderRadius = 8,
                        CardBgColor = Color.White,
                        BackColor = Color.White,
                        CardBorderColor = Color.FromArgb(160, 155, 145),
                        Size = new Size(346, gridH),
                        Visible = isExpanded
                    };

                    pnlGrid.Tag = new ProviderItemTag
                    {
                        ColIndex = colIdx,
                        IsGrid = true,
                        IsExpanded = isExpanded,
                        Rendered = false
                    };

                    card.Tag = new ProviderItemTag
                    {
                        ColIndex = colIdx,
                        IsHeader = true,
                        GridPanel = pnlGrid,
                        ProviderName = pName,
                        ProxiesList = pList
                    };

                    if (isExpanded)
                    {
                        if (pList.Count > 0)
                        {
                            PopulateProviderNodes(pnlGrid, pName, pList);
                        }
                        else
                        {
                            EnsureProviderLoadingPlaceholder(pnlGrid, pName);
                            TriggerBackgroundProviderRefresh();
                        }
                    }

                    card.OnToggleClick += (s, e) =>
                    {
                        var ctx = card.Tag as ProviderItemTag;
                        if (ctx == null) return;
                        var grid = ctx.GridPanel;
                        var gTag = grid.Tag as ProviderItemTag;

                        if (!gTag.IsExpanded)
                        {
                            EnsureProviderGridPopulated(card);
                            card.IsExpanded = true;
                            gTag.IsExpanded = true;
                            grid.Visible = true;
                            _collapseProviderMap[ctx.ProviderName] = true;
                        }
                        else
                        {
                            card.IsExpanded = false;
                            gTag.IsExpanded = false;
                            grid.Visible = false;
                            _collapseProviderMap[ctx.ProviderName] = false;
                        }
                        UpdateDoubleColumnLayout(PnlSubProviders);
                    };

                    card.OnHealthCheckClick += (s, e) =>
                    {
                        var ctx = card.Tag as ProviderItemTag;
                        if (ctx == null) return;
                        var grid = ctx.GridPanel;
                        var gTag = grid.Tag as ProviderItemTag;

                        bool hasNodes = EnsureProviderGridPopulated(card);
                        if (!gTag.IsExpanded)
                        {
                            card.IsExpanded = true;
                            gTag.IsExpanded = true;
                            grid.Visible = true;
                            _collapseProviderMap[ctx.ProviderName] = true;
                            UpdateDoubleColumnLayout(PnlSubProviders);
                        }
                        if (hasNodes)
                        {
                            ProxyProviderDelayHelper.StartProviderHealthCheck(_baseUrl, ctx.ProviderName, grid);
                        }
                    };

                    card.OnUpdateClick += (s, e) =>
                    {
                        var ctx = card.Tag as ProviderItemTag;
                        if (ctx == null) return;
                        int pPort = CoreLifecycleEngine.GetConfiguredProxyPort();
                        if (pPort <= 0) pPort = 7890;
                        string cfgFile = string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase)
                            ? ConfigManager.OriginalYamlPath
                            : ConfigManager.ConfigYamlPath;

                        ProxyProviderUpdateHelper.StartProviderUpdate(this.FindForm(), card, _baseUrl, ctx.ProviderName, cfgFile, pPort, () =>
                        {
                            ProxyPreloadHelper.ResetProvidersCache();
                            ProxyPreloadHelper.CachedProxiesJson = null;
                            _groupsRendered = false;
                            _providersRendered = false;
                            RefreshData();
                        });
                    };

                    provControls.Add(card);
                    provControls.Add(pnlGrid);
                }

                if (provControls.Count > 0)
                {
                    PnlSubProviders.Controls.AddRange(provControls.ToArray());
                }
                UpdateDoubleColumnLayout(PnlSubProviders);
                PnlSubProviders.ResumeLayout(true);
                if (prevScrollY > 0)
                {
                    PnlSubProviders.AutoScrollPosition = new Point(0, prevScrollY);
                }
                _providersRendered = validNames.Count > 0;
            }
            catch { }
        }

        private void UpdateProviderCardMeta(ProxyProviderCard card, Dictionary<string, object> p, string pName)
        {
            if (card == null || p == null) return;
            card.VehicleType = GetStringVal(p, "vehicleType", "HTTP").ToUpperInvariant();
            ArrayList pList = p.ContainsKey("proxies") ? (p["proxies"] as ArrayList) : null;
            int pNodeCount = pList != null ? pList.Count : 0;
            card.NodeCountText = pNodeCount.ToString();

            string diffStr = "Never";
            string updAt = GetStringVal(p, "updatedAt");
            if (!string.IsNullOrEmpty(updAt))
            {
                try
                {
                    DateTime dt = DateTime.Parse(updAt).ToLocalTime();
                    if (dt.Year > 1970)
                    {
                        TimeSpan diff = DateTime.Now - dt;
                        string timeExact = dt.ToString("HH:mm:ss");
                        if (diff.TotalSeconds >= 0 && diff.TotalSeconds < 60)
                            diffStr = "Just now (" + timeExact + ")";
                        else if (diff.TotalMinutes >= 1 && diff.TotalMinutes < 60)
                            diffStr = ((int)diff.TotalMinutes) + "m ago (" + timeExact + ")";
                        else if (diff.TotalHours >= 1 && diff.TotalHours < 24)
                            diffStr = ((int)diff.TotalHours) + "h ago (" + timeExact + ")";
                        else
                            diffStr = dt.ToString("yyyy/MM/dd HH:mm");
                    }
                }
                catch { }
            }
            card.UpdateTime = diffStr;

            long subUpload = 0, subDownload = 0, subTotal = 0, subExpire = 0;
            if (p.ContainsKey("subscriptionInfo"))
            {
                var sub = p["subscriptionInfo"] as Dictionary<string, object>;
                if (sub != null)
                {
                    try { if (sub.ContainsKey("Upload")) subUpload = Convert.ToInt64(sub["Upload"]); } catch { }
                    try { if (sub.ContainsKey("Download")) subDownload = Convert.ToInt64(sub["Download"]); } catch { }
                    try { if (sub.ContainsKey("Total")) subTotal = Convert.ToInt64(sub["Total"]); } catch { }
                    try { if (sub.ContainsKey("Expire")) subExpire = Convert.ToInt64(sub["Expire"]); } catch { }
                }
            }
            if ((subUpload + subDownload) <= 0 && subTotal <= 0 && subExpire <= 0)
            {
                try
                {
                    SubInfoEntry fb = ProxyProviderUpdateHelper.GetFallbackSubInfo(pName);
                    if (fb != null)
                    {
                        subUpload = fb.Upload;
                        subDownload = fb.Download;
                        subTotal = fb.Total;
                        subExpire = fb.Expire;
                    }
                }
                catch { }
            }

            long used = subUpload + subDownload;
            if (used > 0 || subTotal > 0 || subExpire > 0)
            {
                if (subTotal > 0)
                {
                    double uGB = Math.Round(used / (1024.0 * 1024.0 * 1024.0), 2);
                    const double oneTB = 1024.0 * 1024.0 * 1024.0 * 1024.0;
                    const double oneGB = 1024.0 * 1024.0 * 1024.0;
                    string tStr = subTotal >= oneTB
                        ? Math.Round(subTotal / oneTB, 1) + " TB"
                        : Math.Round(subTotal / oneGB, 0) + " GB";
                    card.TrafficText = uGB + " GB / " + tStr;
                    card.TrafficRatio = (float)Math.Min(1.0, Math.Max(0.0, (double)used / subTotal));
                }
                else if (used > 0)
                {
                    double uGB = Math.Round(used / (1024.0 * 1024.0 * 1024.0), 2);
                    card.TrafficText = uGB + " GB / Unlimited";
                    card.TrafficRatio = 0.0f;
                }
                else
                {
                    card.TrafficText = "N/A";
                    card.TrafficRatio = 0.0f;
                }

                if (subExpire > 0)
                {
                    DateTime expDt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(subExpire).ToLocalTime();
                    card.ExpireText = "Expires: " + expDt.ToString("yyyy/MM/dd");
                }
                else
                {
                    card.ExpireText = "Expires: Never";
                }
            }
            else if (pNodeCount > 0)
            {
                card.TrafficText = "N/A";
                card.ExpireText = "Expires: N/A";
                card.TrafficRatio = 0.0f;
            }
            else
            {
                card.TrafficText = "--";
                card.ExpireText = "Not configured";
                card.TrafficRatio = 0.0f;
            }
            card.Invalidate();
        }

        private void PopulateProviderNodes(ProxyGridPanel grid, string providerName, ArrayList pList)
        {
            var gTag = grid.Tag as ProviderItemTag;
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
            for (int i = 0; i < pList.Count; i++)
            {
                var nDict = pList[i] as Dictionary<string, object>;
                if (nDict == null) continue;
                string nName = GetStringVal(nDict, "name");
                string nType = GetStringVal(nDict, "type", "PROXY");

                int ms = 0;
                if (nDict.ContainsKey("history"))
                {
                    var hist = nDict["history"] as ArrayList;
                    if (hist != null && hist.Count > 0)
                    {
                        var last = hist[hist.Count - 1] as Dictionary<string, object>;
                        if (last != null && last.ContainsKey("delay"))
                        {
                            try { ms = Convert.ToInt32(last["delay"]); } catch { }
                        }
                    }
                }

                string delayVal = "--";
                Color delColor = Theme.ColorTextDisabled;
                Color delBg = Color.FromArgb(242, 244, 246);
                if (ms > 0)
                {
                    delayVal = ms + " ms";
                    if (ms < 120) { delColor = Color.FromArgb(25, 135, 84); delBg = Color.FromArgb(232, 247, 238); }
                    else if (ms < 300) { delColor = Color.FromArgb(180, 115, 0); delBg = Color.FromArgb(255, 248, 225); }
                    else { delColor = Color.FromArgb(220, 53, 69); delBg = Color.FromArgb(254, 237, 238); }
                }

                int row = i / 3;
                int col = i % 3;
                int nx = startX + col * (colW + gapX);
                int ny = startY + row * (cardH + gapY);

                var nCard = new ProxyNodeCard
                {
                    Location = new Point(nx, ny),
                    Size = new Size(colW, cardH),
                    NodeName = nName,
                    NodeType = NodeBadgeHelper.GetNodeType(nName, nType),
                    AccentColor = Theme.ColorStop,
                    CardBgColor = Theme.ColorPanelBg,
                    CardBorderColor = Theme.ColorPanelBorder,
                    IsActive = false,
                    DelayText = delayVal,
                    DelayTextColor = delColor,
                    DelayBgColor = delBg
                };

                string capturedNode = nName;
                nCard.DelayClick += (s, e) =>
                {
                    ProxyGroupDelayHelper.StartSingleNodeDelayTest(_baseUrl, capturedNode, 3500, nCard, null);
                };
                cards.Add(nCard);
            }

            grid.Controls.AddRange(cards.ToArray());
            grid.Size = new Size(346, CalcGridHeight(pList.Count));

            if (gTag != null) gTag.Rendered = true;
            grid.ResumeLayout();
        }

        public void UpdateDoubleColumnLayout(Panel container)
        {
            if (container == null || container.Controls.Count == 0) return;
            int prevY = Math.Abs(container.AutoScrollPosition.Y);
            container.SuspendLayout();
            container.AutoScrollPosition = new Point(0, 0);

            int colW = 346;
            int gapX = 12;
            int gapY = 8;
            int leftY = 0;
            int rightY = 0;

            Panel spacer = null;

            for (int i = 0; i < container.Controls.Count; i++)
            {
                Control c = container.Controls[i];

                var gTag = c.Tag as GroupItemTag;
                var pTag = c.Tag as ProviderItemTag;

                if (gTag != null && gTag.IsSpacer)
                {
                    spacer = c as Panel;
                    continue;
                }

                bool isGrid = (gTag != null && gTag.IsGrid) || (pTag != null && pTag.IsGrid);
                bool isExpanded = (gTag != null && gTag.IsExpanded) || (pTag != null && pTag.IsExpanded);

                if (isGrid)
                {
                    if (!isExpanded)
                    {
                        c.Visible = false;
                        continue;
                    }
                    c.Visible = true;
                }
                else
                {
                    c.Visible = true;
                }

                int colIdx = gTag != null ? gTag.ColIndex : (pTag != null ? pTag.ColIndex : 0);
                int effectiveGap = gapY;
                if (gTag != null && gTag.IsHeader && gTag.GridPanel != null)
                {
                    var childGTag = gTag.GridPanel.Tag as GroupItemTag;
                    var head = c as ProxyGroupHeaderCard;
                    if ((childGTag != null && childGTag.IsExpanded) || (head != null && head.IsExpanded))
                    {
                        effectiveGap = -1;
                    }
                }
                else if (pTag != null && pTag.IsHeader && pTag.GridPanel != null)
                {
                    var childPTag = pTag.GridPanel.Tag as ProviderItemTag;
                    var card = c as ProxyProviderCard;
                    if ((childPTag != null && childPTag.IsExpanded) || (card != null && card.IsExpanded))
                    {
                        effectiveGap = -1;
                    }
                }

                if (colIdx == 0)
                {
                    c.Left = 0;
                    c.Top = leftY;
                    leftY += c.Height + effectiveGap;
                }
                else
                {
                    c.Left = colW + gapX;
                    c.Top = rightY;
                    rightY += c.Height + effectiveGap;
                }
            }

            int maxY = Math.Max(leftY, rightY);
            if (maxY > 0)
            {
                if (spacer == null)
                {
                    spacer = new Panel
                    {
                        BackColor = Color.Transparent,
                        Tag = new GroupItemTag { IsSpacer = true }
                    };
                    container.Controls.Add(spacer);
                }
                spacer.Location = new Point(0, maxY);
                spacer.Size = new Size(1, 16);
                spacer.Visible = true;
            }

            container.AutoScrollPosition = new Point(0, prevY);
            container.ResumeLayout(true);
            if (prevY > 0 && Math.Abs(container.AutoScrollPosition.Y) != prevY)
            {
                container.AutoScrollPosition = new Point(0, prevY);
            }
        }

        public static bool AreStringListsEqualOrdinal(IList<string> a, IList<string> b)
        {
            int countA = a != null ? a.Count : 0;
            int countB = b != null ? b.Count : 0;
            if (countA == 0 && countB == 0) return true;
            if (countA != countB) return false;
            for (int i = 0; i < countA; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            }
            return true;
        }

        public static List<string> ExtractProviderNodeNames(ArrayList pList)
        {
            var names = new List<string>();
            if (pList == null) return names;
            for (int i = 0; i < pList.Count; i++)
            {
                var nDict = pList[i] as Dictionary<string, object>;
                if (nDict != null && nDict.ContainsKey("name") && nDict["name"] != null)
                {
                    names.Add(nDict["name"].ToString());
                }
            }
            return names;
        }

        private static List<string> ExtractRenderedCardNames(Control grid)
        {
            var names = new List<string>();
            if (grid == null || grid.Controls == null) return names;
            foreach (Control child in grid.Controls)
            {
                ProxyNodeCard nCard = child as ProxyNodeCard;
                if (nCard != null)
                {
                    names.Add(nCard.NodeName ?? "");
                }
            }
            return names;
        }

        private void RequestStaleStructureRefresh()
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            int nowTick = Environment.TickCount;
            int elapsed = unchecked(nowTick - _lastStaleReloadTick);
            if (_lastStaleReloadTick != 0 && elapsed >= 0 && elapsed < 1500)
            {
                return;
            }
            _lastStaleReloadTick = nowTick;
            RefreshData();
        }

        private void SyncProxyGroupsCardDelays(string proxiesJson)
        {
            if (string.IsNullOrEmpty(proxiesJson) || PnlSubGroups == null || PnlSubGroups.Controls.Count == 0) return;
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
                if (TabBtnGroups != null) TabBtnGroups.Badge = sortedGroups.Count.ToString();

                var renderedOrder = new List<string>();
                var renderedMap = new Dictionary<string, GroupItemTag>(StringComparer.Ordinal);
                foreach (Control ctl in PnlSubGroups.Controls)
                {
                    ProxyGroupHeaderCard hc = ctl as ProxyGroupHeaderCard;
                    if (hc == null) continue;
                    var ctx = hc.Tag as GroupItemTag;
                    if (ctx != null && !string.IsNullOrEmpty(ctx.GroupName))
                    {
                        renderedOrder.Add(ctx.GroupName);
                        renderedMap[ctx.GroupName] = ctx;
                    }
                }

                // 结构性变更检测：组名/顺序变化，或组内节点数量/名称/顺序变化（含仅改 Emoji 名称的情况）时自动保位无感重绘
                bool structureChanged = !AreStringListsEqualOrdinal(renderedOrder, sortedGroups);
                if (!structureChanged)
                {
                    foreach (string gn in sortedGroups)
                    {
                        if (!renderedMap.ContainsKey(gn))
                        {
                            structureChanged = true;
                            break;
                        }
                        List<string> newNodes = ExtractGroupNodeNames(validGroupData[gn]);
                        GroupItemTag tag = renderedMap[gn];
                        if (!AreStringListsEqualOrdinal(tag.NodeNames, newNodes))
                        {
                            structureChanged = true;
                            break;
                        }
                        if (tag.GridPanel != null && tag.GridPanel.Controls.Count > 0)
                        {
                            List<string> renderedCards = ExtractRenderedCardNames(tag.GridPanel);
                            if (!AreStringListsEqualOrdinal(renderedCards, newNodes))
                            {
                                structureChanged = true;
                                break;
                            }
                        }
                    }
                }
                if (structureChanged)
                {
                    RenderProxies(proxiesJson);
                    return;
                }

                Dictionary<string, string> iconsMap = GetConfigGroupIcons();

                foreach (Control ctl in PnlSubGroups.Controls)
                {
                    ProxyGroupHeaderCard headCard = ctl as ProxyGroupHeaderCard;
                    if (headCard == null) continue;
                    var ctx = headCard.Tag as GroupItemTag;
                    if (ctx == null || string.IsNullOrEmpty(ctx.GroupName)) continue;

                    ctx.ProxiesDict = proxiesDict;
                    string nowNode = "";
                    if (proxiesDict.ContainsKey(ctx.GroupName))
                    {
                        var grpObj = proxiesDict[ctx.GroupName] as Dictionary<string, object>;
                        nowNode = GetStringVal(grpObj, "now");
                    }

                    if (!string.IsNullOrEmpty(nowNode) && !string.Equals(headCard.ActiveNodeName, nowNode, StringComparison.Ordinal))
                    {
                        headCard.ActiveNodeName = nowNode;
                        string activeIcon = "";
                        if (iconsMap.ContainsKey(nowNode)) activeIcon = iconsMap[nowNode];
                        else if (proxiesDict.ContainsKey(nowNode))
                        {
                            activeIcon = GetStringVal(proxiesDict[nowNode] as Dictionary<string, object>, "icon");
                        }
                        headCard.ActiveNodeIconUrl = activeIcon;
                        headCard.Invalidate();
                    }

                    ProxyGridPanel grid = ctx.GridPanel;
                    if (grid == null || grid.Controls.Count == 0) continue;

                    foreach (Control child in grid.Controls)
                    {
                        ProxyNodeCard nCard = child as ProxyNodeCard;
                        if (nCard == null || string.IsNullOrEmpty(nCard.NodeName)) continue;

                        bool isAct = !string.IsNullOrEmpty(nowNode) && string.Equals(nCard.NodeName, nowNode, StringComparison.Ordinal);
                        bool dirty = false;
                        if (nCard.IsActive != isAct)
                        {
                            nCard.IsActive = isAct;
                            dirty = true;
                        }

                        int ms = GetEffectiveDelayValue(nCard.NodeName, proxiesDict);
                        if (ms > 0)
                        {
                            string delayText = ms + " ms";
                            Color delColor = ms < 120
                                ? Color.FromArgb(25, 135, 84)
                                : (ms < 300 ? Color.FromArgb(180, 115, 0) : Color.FromArgb(220, 53, 69));
                            Color delBg = ms < 120
                                ? Color.FromArgb(232, 247, 238)
                                : (ms < 300 ? Color.FromArgb(255, 248, 225) : Color.FromArgb(254, 237, 238));
                            if (nCard.DelayText != delayText)
                            {
                                nCard.DelayText = delayText;
                                nCard.DelayTextColor = delColor;
                                nCard.DelayBgColor = delBg;
                                dirty = true;
                            }
                        }

                        if (dirty) nCard.Invalidate();
                    }
                }
            }
            catch { }
        }

        private void SyncProxyProvidersCards(string provJson)
        {
            if (string.IsNullOrEmpty(provJson) || PnlSubProviders == null || PnlSubProviders.Controls.Count == 0) return;
            try
            {
                try { NodeBadgeHelper.RegisterRawJson(provJson); } catch { }
                var jss = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = jss.Deserialize<Dictionary<string, object>>(provJson);
                if (root == null || !root.ContainsKey("providers")) return;
                var provDict = root["providers"] as Dictionary<string, object>;
                if (provDict == null) return;

                List<string> validNames = ExtractValidProviderNames(provDict);
                int validCount = validNames.Count;
                if (validCount > 0)
                {
                    ProxyPreloadHelper.CachedProvidersCount = validCount;
                    if (TabBtnProviders != null) TabBtnProviders.Badge = validCount.ToString();
                }

                var renderedOrder = new List<string>();
                var renderedCards = new Dictionary<string, ProxyProviderCard>(StringComparer.Ordinal);
                foreach (Control ctl in PnlSubProviders.Controls)
                {
                    ProxyProviderCard c = ctl as ProxyProviderCard;
                    if (c != null && !string.IsNullOrEmpty(c.ProviderName))
                    {
                        renderedOrder.Add(c.ProviderName);
                        renderedCards[c.ProviderName] = c;
                    }
                }

                bool structureChanged = !AreStringListsEqualOrdinal(renderedOrder, validNames);
                if (structureChanged)
                {
                    RenderProviders(provJson);
                    return;
                }

                bool layoutDirty = false;
                foreach (var kv in renderedCards)
                {
                    ProxyProviderCard card = kv.Value;
                    if (!provDict.ContainsKey(card.ProviderName)) continue;
                    var pItem = provDict[card.ProviderName] as Dictionary<string, object>;
                    if (pItem == null) continue;

                    UpdateProviderCardMeta(card, pItem, card.ProviderName);

                    ArrayList newList = ExtractProviderProxiesList(pItem);
                    var ctx = card.Tag as ProviderItemTag;
                    if (ctx != null && ctx.GridPanel != null)
                    {
                        ProxyGridPanel grid = ctx.GridPanel;
                        var gTag = grid.Tag as ProviderItemTag;
                        bool hadPlaceholder = grid.Controls.Count > 0 && !(grid.Controls[0] is ProxyNodeCard);
                        int expectedH = CalcGridHeight(newList.Count);
                        List<string> oldNames = ExtractProviderNodeNames(ctx.ProxiesList);
                        List<string> newNames = ExtractProviderNodeNames(newList);
                        bool renderedGridMismatch = (gTag != null && gTag.Rendered && !AreStringListsEqualOrdinal(ExtractRenderedCardNames(grid), newNames));
                        bool nodesChanged = !AreStringListsEqualOrdinal(oldNames, newNames) || renderedGridMismatch;

                        if (nodesChanged || (newList.Count > 0 && (hadPlaceholder || ctx.ProxiesList == null || grid.Controls.Count != newList.Count || grid.Height != expectedH)))
                        {
                            ctx.ProxiesList = newList;
                            grid.Size = new Size(346, expectedH);
                            if (newList.Count > 0 && ((gTag != null && gTag.IsExpanded) || card.IsExpanded))
                            {
                                if (gTag != null) gTag.Rendered = false;
                                PopulateProviderNodes(grid, ctx.ProviderName, newList);
                                layoutDirty = true;
                            }
                            else
                            {
                                if (gTag != null) gTag.Rendered = false;
                                Win32.SafeClearControls(grid);
                                if (gTag != null && gTag.IsExpanded) layoutDirty = true;
                            }
                        }
                        else if (newList.Count > 0)
                        {
                            ctx.ProxiesList = newList;
                            if (gTag != null && gTag.Rendered && grid.Controls.Count == newList.Count)
                            {
                                SyncExpandedProviderNodeDelays(grid, newList);
                            }
                        }
                    }
                    card.Invalidate();
                }

                if (layoutDirty)
                {
                    UpdateDoubleColumnLayout(PnlSubProviders);
                }
            }
            catch { }
        }

        private void SyncExpandedProviderNodeDelays(ProxyGridPanel grid, ArrayList pList)
        {
            if (grid == null || pList == null || pList.Count == 0) return;
            var delayByName = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < pList.Count; i++)
            {
                var nDict = pList[i] as Dictionary<string, object>;
                if (nDict == null) continue;
                string name = GetStringVal(nDict, "name");
                if (string.IsNullOrEmpty(name)) continue;
                int ms = 0;
                if (nDict.ContainsKey("history"))
                {
                    var hist = nDict["history"] as ArrayList;
                    if (hist != null && hist.Count > 0)
                    {
                        var last = hist[hist.Count - 1] as Dictionary<string, object>;
                        if (last != null && last.ContainsKey("delay"))
                        {
                            try { ms = Convert.ToInt32(last["delay"]); } catch { }
                        }
                    }
                }
                delayByName[name] = ms;
            }
            foreach (Control child in grid.Controls)
            {
                ProxyNodeCard nCard = child as ProxyNodeCard;
                if (nCard == null || string.IsNullOrEmpty(nCard.NodeName)) continue;
                int ms;
                if (delayByName.TryGetValue(nCard.NodeName, out ms) && ms > 0)
                {
                    string delayText = ms + " ms";
                    if (nCard.DelayText != delayText)
                    {
                        nCard.DelayText = delayText;
                        nCard.DelayTextColor = ms < 120
                            ? Color.FromArgb(25, 135, 84)
                            : (ms < 300 ? Color.FromArgb(180, 115, 0) : Color.FromArgb(220, 53, 69));
                        nCard.DelayBgColor = ms < 120
                            ? Color.FromArgb(232, 247, 238)
                            : (ms < 300 ? Color.FromArgb(255, 248, 225) : Color.FromArgb(254, 237, 238));
                        nCard.Invalidate();
                    }
                }
            }
        }

        private void TriggerAutoProxyDelayTest(bool force)
        {
            try
            {
                if (!CoreLifecycleEngine.IsCoreRunning()) return;
                int nowTick = Environment.TickCount;
                int elapsed = unchecked(nowTick - _lastAutoDelayTestTick);
                if (!force && _lastAutoDelayTestTick != 0 && elapsed >= 0 && elapsed < 25000)
                {
                    return;
                }
                _lastAutoDelayTestTick = nowTick;

                if (PnlSubGroups != null && PnlSubGroups.Visible)
                {
                    int testedCount = 0;
                    foreach (Control ctl in PnlSubGroups.Controls)
                    {
                        ProxyGroupHeaderCard head = ctl as ProxyGroupHeaderCard;
                        if (head != null && head.IsExpanded && head.Tag is GroupItemTag)
                        {
                            GroupItemTag ctx = (GroupItemTag)head.Tag;
                            if (ctx.GridPanel != null && !string.IsNullOrEmpty(ctx.GroupName))
                            {
                                ProxyGroupDelayHelper.StartGroupDelayTest(_baseUrl, ctx.GroupName, 3500, ctx.GridPanel, head, RequestStaleStructureRefresh);
                                testedCount++;
                            }
                        }
                    }
                    if (testedCount == 0)
                    {
                        foreach (Control ctl in PnlSubGroups.Controls)
                        {
                            ProxyGroupHeaderCard head = ctl as ProxyGroupHeaderCard;
                            if (head != null && head.Tag is GroupItemTag)
                            {
                                GroupItemTag ctx = (GroupItemTag)head.Tag;
                                if (ctx.GridPanel != null && !string.IsNullOrEmpty(ctx.GroupName))
                                {
                                    ProxyGroupDelayHelper.StartGroupDelayTest(_baseUrl, ctx.GroupName, 3500, ctx.GridPanel, head, RequestStaleStructureRefresh);
                                    break;
                                }
                            }
                        }
                    }
                }

                if (PnlSubProviders != null && PnlSubProviders.Visible)
                {
                    foreach (Control ctl in PnlSubProviders.Controls)
                    {
                        ProxyProviderCard card = ctl as ProxyProviderCard;
                        if (card != null && card.IsExpanded && card.Tag is ProviderItemTag)
                        {
                            ProviderItemTag ctx = (ProviderItemTag)card.Tag;
                            if (ctx.GridPanel != null && !string.IsNullOrEmpty(ctx.ProviderName))
                            {
                                ProxyProviderDelayHelper.StartProviderHealthCheck(_baseUrl, ctx.ProviderName, ctx.GridPanel);
                            }
                        }
                    }
                }
            }
            catch { }
        }
    }
}
