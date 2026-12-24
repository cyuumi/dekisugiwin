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

namespace dekisugiwin.Core
{
// Proxy latency testers and subscription provider update coordinator.
public class ProxyGroupDelayHelper {
    private static readonly object _selectSeqLock = new object();
    private static readonly Dictionary<string, int> _groupSelectSeq = new Dictionary<string, int>(StringComparer.Ordinal);

    private static int NextSelectSeq(string groupName) {
        lock (_selectSeqLock) {
            int seq;
            _groupSelectSeq.TryGetValue(groupName, out seq);
            seq++;
            _groupSelectSeq[groupName] = seq;
            return seq;
        }
    }

    private static bool IsLatestSelectSeq(string groupName, int seq) {
        lock (_selectSeqLock) {
            int cur;
            return _groupSelectSeq.TryGetValue(groupName, out cur) && cur == seq;
        }
    }

    public static void SelectNodeOptimistic(string baseUrl, string groupName, string targetNode, string targetIconUrl, ProxyGroupHeaderCard headerCard, Control gridContainer) {
        if (headerCard == null || string.IsNullOrEmpty(groupName) || string.IsNullOrEmpty(targetNode)) return;
        if (headerCard.ActiveNodeName == targetNode) return;
        int mySeq = NextSelectSeq(groupName);
        string oldNode = headerCard.ActiveNodeName;
        string oldIconUrl = headerCard.ActiveNodeIconUrl;
        // 1. 立即在 UI 线程瞬间更新视觉（0ms 乐观响应，彻底告别 1 秒卡顿）
        headerCard.ActiveNodeName = targetNode;
        headerCard.ActiveNodeIconUrl = targetIconUrl;
        headerCard.Invalidate();
        if (gridContainer != null && gridContainer.Controls != null) {
            foreach (Control c in gridContainer.Controls) {
                ProxyNodeCard nc = c as ProxyNodeCard;
                if (nc != null) {
                    bool shouldBeActive = (nc.NodeName == targetNode);
                    if (nc.IsActive != shouldBeActive) {
                        nc.IsActive = shouldBeActive;
                    }
                }
            }
        }
        // 2. 线程池后台异步发起 PUT /proxies/{group}，绝不阻塞 UI 主事件循环
        ThreadPool.QueueUserWorkItem(_ => {
            bool ok = false;
            try {
                string escGroup = Uri.EscapeDataString(groupName);
                string url = string.Format("{0}/proxies/{1}", baseUrl, escGroup);
                string jsonBody = "{\"name\":\"" + targetNode.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}";
                byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
                HttpWebRequest req = CoreApiHelper.CreateControllerRequest(url, "PUT", 3000);
                req.ContentType = "application/json";
                req.ContentLength = bytes.Length;
                using (Stream st = req.GetRequestStream()) {
                    st.Write(bytes, 0, bytes.Length);
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) {
                    ok = ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300);
                }
            } catch {
                ok = false;
            }
            if (ok) {
                if (IsLatestSelectSeq(groupName, mySeq)) {
                    try {
                        CoreApiHelper.CloseGroupConnections(baseUrl, groupName, targetNode);
                    } catch {}
                }
            } else {
                // 若网络异常或内核超时，仅当仍是该组最新一次点击时才安全回调 UI 线程回滚状态
                if (IsLatestSelectSeq(groupName, mySeq)) {
                    try {
                        if (gridContainer != null && gridContainer.IsHandleCreated) {
                            gridContainer.BeginInvoke((MethodInvoker)delegate {
                                if (!IsLatestSelectSeq(groupName, mySeq)) return;
                                headerCard.ActiveNodeName = oldNode;
                                headerCard.ActiveNodeIconUrl = oldIconUrl;
                                headerCard.Invalidate();
                                if (gridContainer.Controls != null) {
                                    foreach (Control c in gridContainer.Controls) {
                                        ProxyNodeCard nc = c as ProxyNodeCard;
                                        if (nc != null) {
                                            bool wasActive = (nc.NodeName == oldNode);
                                            if (nc.IsActive != wasActive) {
                                                nc.IsActive = wasActive;
                                            }
                                        }
                                    }
                                }
                            });
                        }
                    } catch {}
                }
            }
        });
    }
    private static int ResolveEffectiveDelayFromProxies(Dictionary<string, object> proxiesDict, string targetName, int depth) {
        if (proxiesDict == null || string.IsNullOrEmpty(targetName) || depth > 4) return 0;
        if (!proxiesDict.ContainsKey(targetName)) return 0;
        var item = proxiesDict[targetName] as Dictionary<string, object>;
        if (item == null) return 0;
        if (item.ContainsKey("history")) {
            var hist = item["history"] as System.Collections.ArrayList;
            if (hist != null && hist.Count > 0) {
                var last = hist[hist.Count - 1] as Dictionary<string, object>;
                if (last != null && last.ContainsKey("delay") && last["delay"] != null) {
                    int d;
                    if (int.TryParse(last["delay"].ToString(), out d) && d > 0 && d < 5000) {
                        return d;
                    }
                }
            }
        }
        if (item.ContainsKey("now") && item["now"] != null) {
            string nowNode = item["now"].ToString();
            if (!string.IsNullOrEmpty(nowNode) && !string.Equals(nowNode, targetName, StringComparison.OrdinalIgnoreCase)) {
                int nd = ResolveEffectiveDelayFromProxies(proxiesDict, nowNode, depth + 1);
                if (nd > 0 && nd < 5000) return nd;
            }
        }
        if (item.ContainsKey("all")) {
            var allList = item["all"] as System.Collections.ArrayList;
            if (allList != null && allList.Count > 0) {
                int best = 0;
                foreach (object subObj in allList) {
                    if (subObj == null) continue;
                    string subName = subObj.ToString();
                    if (string.IsNullOrEmpty(subName) || string.Equals(subName, targetName, StringComparison.OrdinalIgnoreCase)) continue;
                    int sd = ResolveEffectiveDelayFromProxies(proxiesDict, subName, depth + 1);
                    if (sd > 0 && sd < 5000 && (best == 0 || sd < best)) {
                        best = sd;
                    }
                }
                if (best > 0) return best;
            }
        }
        return 0;
    }
    private static Dictionary<string, object> FetchProxiesDict(string baseUrl) {
        try {
            HttpWebRequest req = CoreApiHelper.CreateControllerRequest(baseUrl + "/proxies", "GET", 2500);
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) {
                string raw = r.ReadToEnd();
                if (!string.IsNullOrEmpty(raw)) {
                    var jss = new System.Web.Script.Serialization.JavaScriptSerializer();
                    jss.MaxJsonLength = int.MaxValue;
                    var root = jss.Deserialize<Dictionary<string, object>>(raw);
                    if (root != null && root.ContainsKey("proxies")) {
                        return root["proxies"] as Dictionary<string, object>;
                    }
                }
            }
        } catch {}
        return null;
    }
    public static List<string> ExtractLiveGroupMembers(Dictionary<string, object> proxiesDict, string groupName) {
        if (proxiesDict == null || string.IsNullOrEmpty(groupName) || !proxiesDict.ContainsKey(groupName)) {
            return null;
        }
        var grp = proxiesDict[groupName] as Dictionary<string, object>;
        if (grp == null) return null;
        var list = new List<string>();
        if (grp.ContainsKey("all")) {
            var allArr = grp["all"] as System.Collections.ArrayList;
            if (allArr != null) {
                foreach (object obj in allArr) {
                    if (obj != null) list.Add(obj.ToString());
                }
            }
        }
        return list;
    }

    public static bool IsGroupNodeListStale(Dictionary<string, object> proxiesDict, string groupName, IList<string> renderedCardNames) {
        if (proxiesDict == null || proxiesDict.Count == 0 || string.IsNullOrEmpty(groupName)) return false;
        List<string> live = ExtractLiveGroupMembers(proxiesDict, groupName);
        if (live == null) return true;
        if (renderedCardNames == null) return live.Count > 0;
        if (renderedCardNames.Count != live.Count) return true;
        for (int i = 0; i < live.Count; i++) {
            if (!string.Equals(renderedCardNames[i], live[i], StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static bool IsSingleGroupNodeStale(Dictionary<string, object> proxiesDict, string groupName, string nodeName) {
        if (proxiesDict == null || proxiesDict.Count == 0 || string.IsNullOrEmpty(groupName) || string.IsNullOrEmpty(nodeName)) {
            return false;
        }
        List<string> live = ExtractLiveGroupMembers(proxiesDict, groupName);
        if (live == null) return true;
        for (int i = 0; i < live.Count; i++) {
            if (string.Equals(live[i], nodeName, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    public static void StartGroupDelayTest(string baseUrl, string groupName, int timeoutMs, Control gridContainer, ProxyGroupHeaderCard headerCard, Action onStaleStructureDetected = null) {
        if (gridContainer != null && gridContainer.Controls != null) {
            foreach (Control c in gridContainer.Controls) {
                ProxyNodeCard card = c as ProxyNodeCard;
                if (card != null) {
                    card.DelayText = "...";
                    card.DelayTextColor = Color.FromArgb(85, 116, 137);
                    card.DelayBgColor = Color.FromArgb(235, 238, 244);
                    card.Invalidate();
                }
            }
        }
        ThreadPool.QueueUserWorkItem(_ => {
            string jsonResult = "";
            try {
                string escG = Uri.EscapeDataString(groupName);
                string testU = Uri.EscapeDataString("http://www.gstatic.com/generate_204");
                string url = string.Format("{0}/group/{1}/delay?timeout={2}&url={3}", baseUrl, escG, timeoutMs, testU);
                HttpWebRequest req = CoreApiHelper.CreateControllerRequest(url, "GET", timeoutMs + 4500);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) {
                    jsonResult = r.ReadToEnd();
                }
            } catch {}
            Dictionary<string, object> proxiesDict = FetchProxiesDict(baseUrl);
            if (gridContainer != null && gridContainer.IsHandleCreated) {
                try {
                    gridContainer.BeginInvoke((MethodInvoker)delegate {
                        ApplyDelays(gridContainer, groupName, jsonResult, headerCard, proxiesDict, onStaleStructureDetected);
                    });
                } catch {}
            }
        });
    }
    private static void ApplyDelays(Control gridContainer, string groupName, string jsonResult, ProxyGroupHeaderCard headerCard, Dictionary<string, object> proxiesDict, Action onStaleStructureDetected) {
        if (gridContainer != null && gridContainer.Controls != null && onStaleStructureDetected != null && proxiesDict != null && proxiesDict.Count > 0) {
            var renderedNames = new List<string>();
            foreach (Control c in gridContainer.Controls) {
                ProxyNodeCard card = c as ProxyNodeCard;
                if (card != null && !string.IsNullOrEmpty(card.NodeName)) {
                    renderedNames.Add(card.NodeName);
                }
            }
            if (renderedNames.Count > 0 && IsGroupNodeListStale(proxiesDict, groupName, renderedNames)) {
                try { onStaleStructureDetected(); } catch {}
                return;
            }
        }
        Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(jsonResult)) {
            try {
                var jss = new System.Web.Script.Serialization.JavaScriptSerializer();
                jss.MaxJsonLength = int.MaxValue;
                var rawMap = jss.Deserialize<Dictionary<string, object>>(jsonResult);
                if (rawMap != null) {
                    foreach (var kv in rawMap) {
                        if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null) {
                            int ms;
                            if (int.TryParse(kv.Value.ToString(), out ms) && ms > 0 && ms < 5000) {
                                map[kv.Key] = ms;
                            }
                        }
                    }
                }
            } catch {}
        }
        if (gridContainer != null && gridContainer.Controls != null) {
            foreach (Control c in gridContainer.Controls) {
                ProxyNodeCard card = c as ProxyNodeCard;
                if (card != null) {
                    int ms = 0;
                    if (!map.TryGetValue(card.NodeName, out ms) || ms <= 0 || ms >= 5000) {
                        ms = ResolveEffectiveDelayFromProxies(proxiesDict, card.NodeName, 0);
                        if (ms > 0 && ms < 5000) {
                            map[card.NodeName] = ms;
                        }
                    }
                    if (ms > 0 && ms < 5000) {
                        card.DelayText = ms + " ms";
                        if (ms < 120) {
                            card.DelayTextColor = Color.FromArgb(25, 135, 84);
                            card.DelayBgColor = Color.FromArgb(232, 247, 238);
                        } else if (ms < 300) {
                            card.DelayTextColor = Color.FromArgb(180, 115, 0);
                            card.DelayBgColor = Color.FromArgb(255, 248, 225);
                        } else {
                            card.DelayTextColor = Color.FromArgb(220, 53, 69);
                            card.DelayBgColor = Color.FromArgb(254, 237, 238);
                        }
                    } else {
                        card.DelayText = "Timeout";
                        card.DelayTextColor = Color.FromArgb(220, 53, 69);
                        card.DelayBgColor = Color.FromArgb(254, 237, 238);
                    }
                    card.Invalidate();
                }
            }
        }
        if (headerCard != null && !string.IsNullOrEmpty(headerCard.ActiveNodeName)) {
            int hMs = 0;
            if (!map.TryGetValue(headerCard.ActiveNodeName, out hMs) || hMs <= 0 || hMs >= 5000) {
                hMs = ResolveEffectiveDelayFromProxies(proxiesDict, headerCard.ActiveNodeName, 0);
            }
            if (hMs > 0 && hMs < 5000) {
                headerCard.DelayText = hMs + " ms";
                if (hMs < 120) {
                    headerCard.DelayTextColor = Color.FromArgb(25, 135, 84);
                    headerCard.DelayBgColor = Color.FromArgb(232, 247, 238);
                } else if (hMs < 300) {
                    headerCard.DelayTextColor = Color.FromArgb(180, 115, 0);
                    headerCard.DelayBgColor = Color.FromArgb(255, 248, 225);
                } else {
                    headerCard.DelayTextColor = Color.FromArgb(220, 53, 69);
                    headerCard.DelayBgColor = Color.FromArgb(254, 237, 238);
                }
            } else {
                headerCard.DelayText = "Timeout";
                headerCard.DelayTextColor = Color.FromArgb(220, 53, 69);
                headerCard.DelayBgColor = Color.FromArgb(254, 237, 238);
            }
            headerCard.Invalidate();
        }
    }
    public static void StartSingleNodeDelayTest(string baseUrl, string nodeName, int timeoutMs, ProxyNodeCard card, ProxyGroupHeaderCard headerCard, Action onStaleStructureDetected = null) {
        if (card == null || string.IsNullOrEmpty(nodeName)) return;
        if (card.DelayText == "...") return;
        string groupName = (headerCard != null) ? headerCard.GroupName : "";
        card.DelayText = "...";
        card.DelayTextColor = Color.FromArgb(85, 116, 137);
        card.DelayBgColor = Color.FromArgb(235, 238, 244);
        card.Invalidate();
        ThreadPool.QueueUserWorkItem(_ => {
            int delay = -1;
            bool nodeStale = false;
            string escName = Uri.EscapeDataString(nodeName);
            string testU = Uri.EscapeDataString("http://www.gstatic.com/generate_204");
            try {
                string url = string.Format("{0}/proxies/{1}/delay?timeout={2}&url={3}", baseUrl, escName, timeoutMs, testU);
                HttpWebRequest req = CoreApiHelper.CreateControllerRequest(url, "GET", timeoutMs + 1500);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) {
                    string json = r.ReadToEnd();
                    var m = System.Text.RegularExpressions.Regex.Match(json, "\"delay\"\\s*:\\s*(\\d+)");
                    if (m.Success) {
                        delay = int.Parse(m.Groups[1].Value);
                    }
                }
            } catch {
                delay = -1;
            }
            if (delay <= 0 || delay >= 5000) {
                try {
                    string gUrl = string.Format("{0}/group/{1}/delay?timeout={2}&url={3}", baseUrl, escName, timeoutMs, testU);
                    HttpWebRequest gReq = CoreApiHelper.CreateControllerRequest(gUrl, "GET", timeoutMs + 2000);
                    using (HttpWebResponse gResp = (HttpWebResponse)gReq.GetResponse())
                    using (StreamReader gr = new StreamReader(gResp.GetResponseStream(), Encoding.UTF8)) {
                        string gJson = gr.ReadToEnd();
                        if (!string.IsNullOrEmpty(gJson)) {
                            var jss = new System.Web.Script.Serialization.JavaScriptSerializer();
                            var rawMap = jss.Deserialize<Dictionary<string, object>>(gJson);
                            if (rawMap != null) {
                                int best = 0;
                                foreach (var kv in rawMap) {
                                    int d;
                                    if (kv.Value != null && int.TryParse(kv.Value.ToString(), out d) && d > 0 && d < 5000) {
                                        if (best == 0 || d < best) best = d;
                                    }
                                }
                                if (best > 0) delay = best;
                            }
                        }
                    }
                } catch {}
            }
            if (delay <= 0 || delay >= 5000) {
                var proxiesDict = FetchProxiesDict(baseUrl);
                if (!string.IsNullOrEmpty(groupName) && IsSingleGroupNodeStale(proxiesDict, groupName, nodeName)) {
                    nodeStale = true;
                } else {
                    int fallbackD = ResolveEffectiveDelayFromProxies(proxiesDict, nodeName, 0);
                    if (fallbackD > 0 && fallbackD < 5000) {
                        delay = fallbackD;
                    }
                }
            }
            if (card.IsHandleCreated && !card.IsDisposed) {
                try {
                    card.BeginInvoke((MethodInvoker)delegate {
                        ApplySingleDelayResult(card, delay, headerCard);
                        if (nodeStale && onStaleStructureDetected != null) {
                            try { onStaleStructureDetected(); } catch {}
                        }
                    });
                } catch {}
            }
        });
    }
    public static void ApplySingleDelayResult(ProxyNodeCard card, int ms, ProxyGroupHeaderCard headerCard) {
        if (card == null || card.IsDisposed) return;
        if (ms > 0 && ms < 5000) {
            card.DelayText = ms + " ms";
            if (ms < 120) {
                card.DelayTextColor = Color.FromArgb(25, 135, 84);
                card.DelayBgColor = Color.FromArgb(232, 247, 238);
            } else if (ms < 300) {
                card.DelayTextColor = Color.FromArgb(180, 115, 0);
                card.DelayBgColor = Color.FromArgb(255, 248, 225);
            } else {
                card.DelayTextColor = Color.FromArgb(220, 53, 69);
                card.DelayBgColor = Color.FromArgb(254, 237, 238);
            }
        } else {
            card.DelayText = "Timeout";
            card.DelayTextColor = Color.FromArgb(220, 53, 69);
            card.DelayBgColor = Color.FromArgb(254, 237, 238);
        }
        card.Invalidate();
        if (headerCard != null && !headerCard.IsDisposed && !string.IsNullOrEmpty(headerCard.ActiveNodeName)) {
            if (string.Equals(headerCard.ActiveNodeName, card.NodeName, StringComparison.OrdinalIgnoreCase)) {
                headerCard.DelayText = card.DelayText;
                headerCard.DelayTextColor = card.DelayTextColor;
                headerCard.DelayBgColor = card.DelayBgColor;
                headerCard.Invalidate();
            }
        }
    }
}
public class ProxyProviderDelayHelper {
    public static void StartProviderHealthCheck(string baseUrl, string providerName, Control gridContainer) {
        if (gridContainer != null && gridContainer.Controls != null) {
            foreach (Control c in gridContainer.Controls) {
                ProxyNodeCard card = c as ProxyNodeCard;
                if (card != null) {
                    card.DelayText = "...";
                    card.DelayTextColor = Color.FromArgb(85, 116, 137);
                    card.DelayBgColor = Color.FromArgb(235, 238, 244);
                    card.Invalidate();
                }
            }
        }
        ThreadPool.QueueUserWorkItem(_ => {
            try {
                string escP = Uri.EscapeDataString(providerName);
                string hcUrl = string.Format("{0}/providers/proxies/{1}/healthcheck", baseUrl, escP);
                HttpWebRequest req = CoreApiHelper.CreateControllerRequest(hcUrl, "GET", 25000);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) {}
            } catch {}
            Dictionary<string, int> delays = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try {
                string escP = Uri.EscapeDataString(providerName);
                string listUrl = string.Format("{0}/providers/proxies/{1}", baseUrl, escP);
                HttpWebRequest req2 = CoreApiHelper.CreateControllerRequest(listUrl, "GET", 5000);
                string raw = "";
                using (HttpWebResponse resp2 = (HttpWebResponse)req2.GetResponse())
                using (StreamReader r = new StreamReader(resp2.GetResponseStream(), Encoding.UTF8)) {
                    raw = r.ReadToEnd();
                }
                if (!string.IsNullOrEmpty(raw)) {
                    var jss = new System.Web.Script.Serialization.JavaScriptSerializer();
                    jss.MaxJsonLength = int.MaxValue;
                    var root = jss.Deserialize<Dictionary<string, object>>(raw);
                    if (root != null && root.ContainsKey("proxies")) {
                        var list = root["proxies"] as System.Collections.ArrayList;
                        if (list != null) {
                            foreach (Dictionary<string, object> item in list) {
                                if (item.ContainsKey("name")) {
                                    string name = item["name"] as string;
                                    int delay = 0;
                                    if (item.ContainsKey("history")) {
                                        var hist = item["history"] as System.Collections.ArrayList;
                                        if (hist != null && hist.Count > 0) {
                                            var last = hist[hist.Count - 1] as Dictionary<string, object>;
                                            if (last != null && last.ContainsKey("delay")) {
                                                delay = Convert.ToInt32(last["delay"]);
                                            }
                                        }
                                    }
                                    if (!string.IsNullOrEmpty(name)) delays[name] = delay;
                                }
                            }
                        }
                    }
                }
            } catch {}
            if (gridContainer != null && gridContainer.IsHandleCreated) {
                try {
                    gridContainer.BeginInvoke((MethodInvoker)delegate {
                        ApplyDelays(gridContainer, delays);
                    });
                } catch {}
            }
        });
    }
    private static void ApplyDelays(Control gridContainer, Dictionary<string, int> map) {
        if (gridContainer != null && gridContainer.Controls != null) {
            foreach (Control c in gridContainer.Controls) {
                ProxyNodeCard card = c as ProxyNodeCard;
                if (card != null) {
                    int ms;
                    if (map.TryGetValue(card.NodeName, out ms) && ms > 0 && ms < 3000) {
                        card.DelayText = ms + " ms";
                        if (ms < 120) {
                            card.DelayTextColor = Color.FromArgb(25, 135, 84);
                            card.DelayBgColor = Color.FromArgb(232, 247, 238);
                        } else if (ms < 300) {
                            card.DelayTextColor = Color.FromArgb(180, 115, 0);
                            card.DelayBgColor = Color.FromArgb(255, 248, 225);
                        } else {
                            card.DelayTextColor = Color.FromArgb(220, 53, 69);
                            card.DelayBgColor = Color.FromArgb(254, 237, 238);
                        }
                    } else {
                        card.DelayText = "--";
                        card.DelayTextColor = Color.FromArgb(130, 137, 145);
                        card.DelayBgColor = Color.FromArgb(242, 244, 246);
                    }
                    card.Invalidate();
                }
            }
        }
    }
    public static void TestSingleNodeDelay(string baseUrl, string nodeName, ProxyNodeCard card) {
        if (card == null) return;
        card.DelayText = "...";
        card.DelayTextColor = Color.FromArgb(85, 116, 137);
        card.DelayBgColor = Color.FromArgb(235, 238, 244);
        card.Invalidate();
        ThreadPool.QueueUserWorkItem(_ => {
            int delay = 0;
            try {
                string escN = Uri.EscapeDataString(nodeName);
                string testU = Uri.EscapeDataString("http://www.gstatic.com/generate_204");
                string url = string.Format("{0}/proxies/{1}/delay?timeout=2500&url={2}", baseUrl, escN, testU);
                HttpWebRequest req = CoreApiHelper.CreateControllerRequest(url, "GET", 3500);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) {
                    string res = r.ReadToEnd();
                    var match = System.Text.RegularExpressions.Regex.Match(res, "\"delay\"\\s*:\\s*(\\d+)");
                    if (match.Success) {
                        int.TryParse(match.Groups[1].Value, out delay);
                    }
                }
            } catch {}
            if (card.IsHandleCreated) {
                try {
                    card.BeginInvoke((MethodInvoker)delegate {
                        if (delay > 0 && delay < 3000) {
                            card.DelayText = delay + " ms";
                            if (delay < 120) {
                                card.DelayTextColor = Color.FromArgb(25, 135, 84);
                                card.DelayBgColor = Color.FromArgb(232, 247, 238);
                            } else if (delay < 300) {
                                card.DelayTextColor = Color.FromArgb(180, 115, 0);
                                card.DelayBgColor = Color.FromArgb(255, 248, 225);
                            } else {
                                card.DelayTextColor = Color.FromArgb(220, 53, 69);
                                card.DelayBgColor = Color.FromArgb(254, 237, 238);
                            }
                        } else {
                            card.DelayText = "--";
                            card.DelayTextColor = Color.FromArgb(130, 137, 145);
                            card.DelayBgColor = Color.FromArgb(242, 244, 246);
                        }
                        card.Invalidate();
                    });
                } catch {}
            }
        });
    }
}

public class SubInfoEntry {
    public long Upload;
    public long Download;
    public long Total;
    public long Expire;
}
public class ProxyProviderUpdateHelper {
    private static readonly object _subInfoLock = new object();
    private static readonly System.Collections.Generic.Dictionary<string, SubInfoEntry> _fallbackSubInfo = new System.Collections.Generic.Dictionary<string, SubInfoEntry>(StringComparer.OrdinalIgnoreCase);

    public static void SetFallbackSubInfo(string name, long upload, long download, long total, long expire) {
        if (string.IsNullOrEmpty(name)) return;
        lock (_subInfoLock) {
            var e = new SubInfoEntry();
            e.Upload = upload; e.Download = download; e.Total = total; e.Expire = expire;
            _fallbackSubInfo[name] = e;
        }
    }
    public static void ClearFallbackSubInfo(string name) {
        if (string.IsNullOrEmpty(name)) return;
        lock (_subInfoLock) {
            _fallbackSubInfo.Remove(name);
        }
    }
    public static SubInfoEntry GetFallbackSubInfo(string name) {
        if (string.IsNullOrEmpty(name)) return null;
        lock (_subInfoLock) {
            SubInfoEntry e;
            return _fallbackSubInfo.TryGetValue(name, out e) ? e : null;
        }
    }

    private static string ExtractJsonMessage(string body) {
        if (string.IsNullOrEmpty(body)) return "";
        var m = System.Text.RegularExpressions.Regex.Match(body, "\"message\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
        if (m.Success) {
            return m.Groups[1].Value
                .Replace("\\\"", "\"")
                .Replace("\\\\", "\\")
                .Replace("\\u0026", "&")
                .Replace("\\u003c", "<")
                .Replace("\\u003e", ">");
        }
        return body.Trim();
    }

    private static bool SendPutJson(string url, string json, int timeoutMs) {
        try {
            var req = CoreApiHelper.CreateControllerRequest(url, "PUT", timeoutMs);
            byte[] bytes = Encoding.UTF8.GetBytes(json ?? "");
            req.ContentType = "application/json";
            req.ContentLength = bytes.Length;
            using (var st = req.GetRequestStream()) {
                st.Write(bytes, 0, bytes.Length);
            }
            using (var resp = (HttpWebResponse)req.GetResponse()) {
                return ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300);
            }
        } catch {
            return false;
        }
    }

    private static string UnquoteYamlValue(string val) {
        if (string.IsNullOrEmpty(val)) return "";
        string s = val.Trim();
        if (s.StartsWith("\"") && s.EndsWith("\"") && s.Length >= 2) return s.Substring(1, s.Length - 2);
        if (s.StartsWith("'") && s.EndsWith("'") && s.Length >= 2) return s.Substring(1, s.Length - 2);
        int hashIdx = s.IndexOf(" #");
        if (hashIdx >= 0) s = s.Substring(0, hashIdx).Trim();
        return s;
    }

    private static bool TryReadProviderConfig(string configFilePath, string providerName, out string subUrl, out string subPath) {
        subUrl = "";
        subPath = "";
        if (string.IsNullOrEmpty(configFilePath) || string.IsNullOrEmpty(providerName) || !File.Exists(configFilePath)) return false;
        try {
            string[] lines = File.ReadAllLines(configFilePath, Encoding.UTF8);
            bool inProviders = false;
            bool inTarget = false;
            int targetIndent = -1;
            foreach (string rawLine in lines) {
                string trimmed = rawLine.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#")) continue;
                int indent = rawLine.Length - rawLine.TrimStart(' ', '\t').Length;
                if (!inProviders) {
                    if (indent == 0 && trimmed.StartsWith("proxy-providers:")) inProviders = true;
                    continue;
                }
                if (indent == 0) break;
                if (!inTarget) {
                    if (trimmed.StartsWith(providerName + ":")) {
                        inTarget = true;
                        targetIndent = indent;
                    }
                } else {
                    if (indent <= targetIndent) break;
                    if (trimmed.StartsWith("url:")) {
                        subUrl = UnquoteYamlValue(trimmed.Substring(4));
                    } else if (trimmed.StartsWith("path:")) {
                        subPath = UnquoteYamlValue(trimmed.Substring(5));
                    }
                }
            }
            return !string.IsNullOrEmpty(subUrl);
        } catch {
            return false;
        }
    }

    private static void ParseSubscriptionUserInfo(string headerVal, out long upload, out long download, out long total, out long expire) {
        upload = 0; download = 0; total = 0; expire = 0;
        if (string.IsNullOrEmpty(headerVal)) return;
        foreach (string part in headerVal.Split(';')) {
            string[] kv = part.Split('=');
            if (kv.Length != 2) continue;
            string k = kv[0].Trim().ToLowerInvariant();
            long v;
            if (!long.TryParse(kv[1].Trim(), out v)) continue;
            if (k == "upload") upload = v;
            else if (k == "download") download = v;
            else if (k == "total") total = v;
            else if (k == "expire") expire = v;
        }
    }

    private static string FormatToastError(string msg) {
        if (string.IsNullOrEmpty(msg)) return "更新失败 / Update failed";
        return Regex.Replace(msg, "(https?://[^/\\s\"?]+/[^\\s\"?]*)\\?[^\\s\"]+", m => m.Groups[1].Value + "?...");
    }

    internal static string ResolveSafeProviderDestPath(string configFilePath, string providerName, string subPath) {
        try {
            if (string.IsNullOrEmpty(configFilePath)) return null;
            string cfgDir = System.IO.Path.GetDirectoryName(configFilePath);
            if (string.IsNullOrEmpty(cfgDir)) return null;

            string fullCfgDir = System.IO.Path.GetFullPath(cfgDir)
                .TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            string cfgPrefix = fullCfgDir + System.IO.Path.DirectorySeparatorChar;
            string cleanSub = (subPath ?? "").Trim().Replace('/', System.IO.Path.DirectorySeparatorChar);

            if (!string.IsNullOrEmpty(cleanSub)) {
                if (System.IO.Path.IsPathRooted(cleanSub)) return null;
                string candidate = System.IO.Path.GetFullPath(System.IO.Path.Combine(fullCfgDir, cleanSub));
                if (!candidate.StartsWith(cfgPrefix, StringComparison.OrdinalIgnoreCase)) return null;
                string fullCfgFile = System.IO.Path.GetFullPath(configFilePath);
                if (string.Equals(candidate, fullCfgFile, StringComparison.OrdinalIgnoreCase)) return null;
                string relPath = candidate.Substring(cfgPrefix.Length);
                if (relPath.IndexOf(System.IO.Path.DirectorySeparatorChar) < 0 &&
                    relPath.IndexOf(System.IO.Path.AltDirectorySeparatorChar) < 0) {
                    if (string.Equals(relPath, "config.yaml", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(relPath, "original.yaml", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(relPath, "runtime.yaml", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(relPath, "default.yaml", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(relPath, "settings.xml", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(relPath, "uwp_added.txt", StringComparison.OrdinalIgnoreCase)) {
                        return null;
                    }
                }
                if (string.Equals(relPath, "overrides", StringComparison.OrdinalIgnoreCase) ||
                    relPath.StartsWith("overrides" + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) {
                    return null;
                }
                return candidate;
            }

            if (string.IsNullOrWhiteSpace(providerName)) return null;
            if (providerName.IndexOf('/') >= 0 ||
                providerName.IndexOf('\\') >= 0 ||
                providerName.IndexOf(':') >= 0 ||
                providerName.IndexOf("..", StringComparison.Ordinal) >= 0) {
                return null;
            }
            char[] invalidNameChars = System.IO.Path.GetInvalidFileNameChars();
            if (providerName.IndexOfAny(invalidNameChars) >= 0) return null;

            string proxiesDir = System.IO.Path.Combine(fullCfgDir, "proxies");
            string proxiesPrefix = proxiesDir + System.IO.Path.DirectorySeparatorChar;
            string fallbackCandidate = System.IO.Path.GetFullPath(System.IO.Path.Combine(proxiesDir, providerName + ".yaml"));
            if (!fallbackCandidate.StartsWith(proxiesPrefix, StringComparison.OrdinalIgnoreCase)) return null;
            return fallbackCandidate;
        } catch {
            return null;
        }
    }

    private static bool TrySChannelFallbackUpdate(string cleanBase, string providerName, string configFilePath, int localProxyPort) {
        string subUrl, subPath;
        if (!TryReadProviderConfig(configFilePath, providerName, out subUrl, out subPath)) return false;
        if (!subUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !subUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        try {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
        } catch {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch {}
        }

        string destPath = ResolveSafeProviderDestPath(configFilePath, providerName, subPath);
        if (string.IsNullOrEmpty(destPath)) {
            AppLogger.Error("ProxyUpdate(" + providerName + ")", "Blocked unsafe provider path: " + (subPath ?? ""));
            return false;
        }
        string destDir = System.IO.Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(destDir) && !System.IO.Directory.Exists(destDir)) System.IO.Directory.CreateDirectory(destDir);

        bool[] useProxies = localProxyPort > 0 ? new bool[] { true, false } : new bool[] { false };
        foreach (bool useProxy in useProxies) {
            try {
                var dlReq = (HttpWebRequest)WebRequest.Create(subUrl);
                dlReq.Proxy = useProxy ? new WebProxy("127.0.0.1", localProxyPort) : null;
                dlReq.Method = "GET";
                dlReq.Timeout = 12000;
                dlReq.ReadWriteTimeout = 12000;
                dlReq.UserAgent = "FlClash/v1.0.0 clash-verge clash-meta/alpha";
                dlReq.Accept = "*/*";
                using (var dlResp = (HttpWebResponse)dlReq.GetResponse()) {
                    if ((int)dlResp.StatusCode < 200 || (int)dlResp.StatusCode >= 300) continue;
                    string subHdr = dlResp.Headers["subscription-userinfo"] ?? "";
                    string content;
                    using (var rdr = new StreamReader(dlResp.GetResponseStream(), Encoding.UTF8)) {
                        content = rdr.ReadToEnd();
                    }
                    string trimmed = (content ?? "").TrimStart();
                    if (trimmed.Length < 20 || trimmed.StartsWith("<") || trimmed.StartsWith("{")) continue;
                    if (trimmed.IndexOf("proxies:", StringComparison.OrdinalIgnoreCase) < 0 && trimmed.IndexOf("- name:", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    File.WriteAllText(destPath, content, new UTF8Encoding(false));
                    if (!string.IsNullOrEmpty(subHdr)) {
                        long up, dn, tot, exp;
                        ParseSubscriptionUserInfo(subHdr, out up, out dn, out tot, out exp);
                        if (up > 0 || dn > 0 || tot > 0 || exp > 0) {
                            SetFallbackSubInfo(providerName, up, dn, tot, exp);
                        } else {
                            ClearFallbackSubInfo(providerName);
                        }
                    } else {
                        ClearFallbackSubInfo(providerName);
                    }
                    string escapedPath = configFilePath.Replace("\\", "\\\\").Replace("\"", "\\\"");
                    return SendPutJson(cleanBase + "/configs?force=false", "{\"path\":\"" + escapedPath + "\"}", 6000);
                }
            } catch (Exception ex) {
                AppLogger.Error("ProxyUpdate(" + providerName + ")", ex);
            }
        }
        return false;
    }

    public static void StartProviderUpdate(Form ownerForm, ProxyProviderCard card, string baseUrl, string providerName, Action onComplete) {
        StartProviderUpdate(ownerForm, card, baseUrl, providerName, "", 0, onComplete);
    }

    public static void StartProviderUpdate(Form ownerForm, ProxyProviderCard card, string baseUrl, string providerName, string configFilePath, int localProxyPort, Action onComplete) {
        if (card != null) {
            try {
                card.IsUpdating = true;
                card.Invalidate();
            } catch {}
        }
        ThreadPool.QueueUserWorkItem(_ => {
            string errorMsg = "";
            bool ok = false;
            string cleanBase = (baseUrl ?? "").TrimEnd('/');
            try {
                string url = cleanBase + "/providers/proxies/" + Uri.EscapeDataString(providerName ?? "");
                var req = CoreApiHelper.CreateControllerRequest(url, "PUT", 15000);
                req.ContentLength = 0;
                using (var resp = (HttpWebResponse)req.GetResponse()) {
                    ok = ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300);
                    if (ok) ClearFallbackSubInfo(providerName);
                }
            } catch (WebException wex) {
                if (wex.Response != null) {
                    try {
                        using (var resp = (HttpWebResponse)wex.Response)
                        using (var rdr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) {
                            errorMsg = ExtractJsonMessage(rdr.ReadToEnd());
                        }
                    } catch {
                        errorMsg = wex.Message;
                    }
                } else {
                    errorMsg = wex.Status == WebExceptionStatus.Timeout ? "请求超时 / Timeout" : wex.Message;
                }
            } catch (Exception ex) {
                errorMsg = ex.Message;
            }
            // 核心因服务端 TLS 重协商(EOF)或 DNS 错区导致 504/超时 时，自动使用支持 TLS 重协商的 Windows SChannel 兜底刷新
            if (!ok && !string.IsNullOrEmpty(configFilePath)) {
                bool isTransportErr = errorMsg.IndexOf("EOF", StringComparison.OrdinalIgnoreCase) >= 0
                    || errorMsg.IndexOf("504", StringComparison.OrdinalIgnoreCase) >= 0
                    || errorMsg.IndexOf("502", StringComparison.OrdinalIgnoreCase) >= 0
                    || errorMsg.IndexOf("TLS", StringComparison.OrdinalIgnoreCase) >= 0
                    || errorMsg.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0
                    || errorMsg.IndexOf("超时", StringComparison.OrdinalIgnoreCase) >= 0
                    || errorMsg.IndexOf("connection", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isTransportErr) {
                    if (TrySChannelFallbackUpdate(cleanBase, providerName, configFilePath, localProxyPort)) {
                        ok = true;
                        errorMsg = "";
                    }
                }
            }
            try {
                Control target = (ownerForm != null && !ownerForm.IsDisposed && ownerForm.IsHandleCreated) ? (Control)ownerForm : (card != null && !card.IsDisposed && card.IsHandleCreated ? (Control)card : null);
                if (target != null) {
                    target.BeginInvoke(new Action(() => {
                        try {
                            if (card != null && !card.IsDisposed) {
                                card.IsUpdating = false;
                                card.Invalidate();
                            }
                            if (ok) {
                                FloatingToastControl.ShowToast(ownerForm, "[" + providerName + "]", "订阅更新成功 / Updated successfully", "success");
                                if (onComplete != null) {
                                    try { onComplete(); } catch {}
                                }
                            } else {
                                FloatingToastControl.ShowToast(ownerForm, "/providers/proxies/" + providerName, FormatToastError(errorMsg), "error");
                            }
                        } catch {}
                    }));
                }
            } catch {}
        });
    }
}
}
