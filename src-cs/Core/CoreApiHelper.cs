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
// Mihomo controller HTTP API client and proxy/group state preloader.
public class CoreApiHelper {
        private static bool IsLoopbackUrl(string url) {
            try {
                Uri u = new Uri(url);
                return u.IsLoopback;
            } catch {
                return false;
            }
        }
        private static string ResolveLocalSecret(string url, string explicitSecret) {
            if (!string.IsNullOrEmpty(explicitSecret)) return explicitSecret;
            if (!IsLoopbackUrl(url)) return "";
            return CoreLifecycleEngine.GetConfiguredSecret();
        }
        public static HttpWebRequest CreateControllerRequest(string url, string method, int timeoutMs, string secret = "") {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            string effSecret = ResolveLocalSecret(url, secret);
            if (!string.IsNullOrEmpty(effSecret)) {
                req.Headers["Authorization"] = "Bearer " + effSecret;
            }
            return req;
        }
        private static HttpWebRequest CreateLocalRequest(string url, string method, int timeoutMs, string secret = "") {
            return CreateControllerRequest(url, method, timeoutMs, secret);
        }
        private static bool HttpSendJson(string url, string method, string json, int timeout = 3000, string secret = "") {
            try {
                var req = CreateLocalRequest(url, method, timeout, secret);
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                req.ContentType = "application/json";
                req.ContentLength = bytes.Length;
                using (var st = req.GetRequestStream()) {
                    st.Write(bytes, 0, bytes.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse()) {
                    return ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300);
                }
            } catch { return false; }
        }
        public static void CloseAllConnections(string controllerPort = "9090", int timeoutMs = 3000) {
            try {
                string p = string.IsNullOrEmpty(controllerPort) ? "9090" : controllerPort;
                var req = CreateLocalRequest("http://127.0.0.1:" + p + "/connections", "DELETE", timeoutMs);
                using (var resp = req.GetResponse()) {}
            } catch {}
        }
        /// <summary>
        /// Selects connection IDs belonging to the switched proxy group that are not already routed through targetNode.
        /// </summary>
        public static List<string> SelectConnectionIdsForGroupSwitch(string connectionsJson, string groupName, string targetNode) {
            var result = new List<string>();
            if (string.IsNullOrEmpty(connectionsJson) || string.IsNullOrEmpty(groupName)) return result;
            try {
                var jss = new System.Web.Script.Serialization.JavaScriptSerializer();
                jss.MaxJsonLength = int.MaxValue;
                var root = jss.Deserialize<Dictionary<string, object>>(connectionsJson);
                if (root == null || !root.ContainsKey("connections")) return result;
                var conns = root["connections"] as System.Collections.ArrayList;
                if (conns == null) return result;
                foreach (object item in conns) {
                    var conn = item as Dictionary<string, object>;
                    if (conn == null) continue;
                    string id = (conn.ContainsKey("id") && conn["id"] != null) ? conn["id"].ToString() : "";
                    if (string.IsNullOrEmpty(id)) continue;
                    var chains = conn.ContainsKey("chains") ? conn["chains"] as System.Collections.ArrayList : null;
                    if (chains == null || chains.Count == 0) continue;
                    bool hasGroup = false;
                    bool hasTarget = false;
                    foreach (object c in chains) {
                        if (c == null) continue;
                        string chainName = c.ToString();
                        if (string.Equals(chainName, groupName, StringComparison.Ordinal)) hasGroup = true;
                        if (!string.IsNullOrEmpty(targetNode) && string.Equals(chainName, targetNode, StringComparison.Ordinal)) hasTarget = true;
                    }
                    if (hasGroup && !hasTarget) result.Add(id);
                }
            } catch {}
            return result;
        }
        /// <summary>
        /// Closes stale connections in the switched proxy group within the specified count and time budget.
        /// </summary>
        public static int CloseGroupConnections(string baseUrl, string groupName, string targetNode, int timeoutMs = 1500, int maxCount = 200, int totalBudgetMs = 3000) {
            string cleanBase = (baseUrl ?? "").TrimEnd('/');
            if (string.IsNullOrEmpty(cleanBase) || string.IsNullOrEmpty(groupName)) return 0;
            string json = HttpGet(cleanBase + "/connections", timeoutMs);
            List<string> ids = SelectConnectionIdsForGroupSwitch(json, groupName, targetNode);
            if (ids.Count == 0) return 0;
            Stopwatch sw = Stopwatch.StartNew();
            int closed = 0;
            foreach (string id in ids) {
                if (closed >= maxCount || sw.ElapsedMilliseconds >= totalBudgetMs) break;
                string delUrl = cleanBase + "/connections/" + Uri.EscapeDataString(id);
                try {
                    var req = CreateControllerRequest(delUrl, "DELETE", timeoutMs);
                    using (var resp = (HttpWebResponse)req.GetResponse()) {
                        if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300) closed++;
                    }
                } catch {}
            }
            return closed;
        }
        public static bool ReloadConfig(string path, out string errorMsg, string controllerPort = "9090") {
            return ReloadConfig(path, out errorMsg, controllerPort, false);
        }
        public static bool ReloadConfig(string path, out string errorMsg, string controllerPort, bool force) {
            errorMsg = "";
            try {
                string p = string.IsNullOrEmpty(controllerPort) ? "9090" : controllerPort;
                string json = string.IsNullOrEmpty(path) ? "{\"path\":\"\"}" : "{\"path\":\"" + path.Replace("\\", "\\\\") + "\"}";
                string endpoint = "http://127.0.0.1:" + p + "/configs" + (force ? "?force=true" : "");
                var req = CreateLocalRequest(endpoint, "PUT", 30000);
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                req.ContentType = "application/json";
                req.ContentLength = bytes.Length;
                using (var st = req.GetRequestStream()) {
                    st.Write(bytes, 0, bytes.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse()) {
                    if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300) {
                        CloseAllConnections(p);
                        return true;
                    }
                }
            } catch (WebException wex) {
                try {
                    if (wex.Response != null) {
                        using (WebResponse errResp = wex.Response)
                        using (var stream = errResp.GetResponseStream())
                        using (var reader = new StreamReader(stream)) {
                            errorMsg = reader.ReadToEnd();
                        }
                    }
                } catch {}
                if (string.IsNullOrEmpty(errorMsg)) {
                    errorMsg = wex.Message;
                }
            } catch (Exception ex) {
                errorMsg = ex.Message;
            }
            return false;
        }
        public static bool TryPatchTun(bool enable, string controllerPort = "9090", int timeoutMs = 3000) {
            string p = string.IsNullOrEmpty(controllerPort) ? "9090" : controllerPort;
            string json = "{\"tun\":{\"enable\":" + (enable ? "true" : "false") + "}}";
            return HttpSendJson("http://127.0.0.1:" + p + "/configs", "PATCH", json, timeoutMs);
        }
        public static void PatchTun(bool enable, string controllerPort = "9090", int timeoutMs = 3000) {
            TryPatchTun(enable, controllerPort, timeoutMs);
        }
        public static bool PatchMode(string mode, string controllerPort = "9090") {
            if (string.IsNullOrEmpty(mode)) return false;
            string p = string.IsNullOrEmpty(controllerPort) ? "9090" : controllerPort;
            string json = "{\"mode\":\"" + mode.ToLowerInvariant() + "\"}";
            return HttpSendJson("http://127.0.0.1:" + p + "/configs", "PATCH", json, 3000);
        }
        public static string ParseModeFromConfigsJson(string json) {
            if (string.IsNullOrEmpty(json)) return "";
            try {
                Match m = Regex.Match(json, @"(?i)""mode""\s*:\s*""([^""]+)""");
                if (m.Success) return m.Groups[1].Value;
            } catch {}
            return "";
        }
        public static string GetCurrentMode(string controllerPort = "9090") {
            try {
                string p = string.IsNullOrEmpty(controllerPort) ? "9090" : controllerPort;
                string json = HttpGet("http://127.0.0.1:" + p + "/configs", 3000);
                return ParseModeFromConfigsJson(json);
            } catch {}
            return "";
        }
        public static void AsyncGetCurrentMode(string controllerPort, Action<string> callback) {
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    string mode = GetCurrentMode(controllerPort);
                    if (callback != null && !string.IsNullOrEmpty(mode)) {
                        callback(mode);
                    }
                } catch {}
            });
        }
        public static void AsyncGetCurrentModeUi(System.Windows.Forms.Control invoker, string controllerPort, Action<string> callback) {
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    string mode = GetCurrentMode(controllerPort);
                    if (!string.IsNullOrEmpty(mode) && invoker != null && !invoker.IsDisposed && invoker.IsHandleCreated && callback != null) {
                        string captured = mode;
                        invoker.BeginInvoke(new Action(() => {
                            try { callback(captured); } catch {}
                        }));
                    }
                } catch {}
            });
        }
        public static string HttpGet(string url, int timeout = 3000, string secret = "") {
            try {
                var req = CreateLocalRequest(url, "GET", timeout, secret);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8)) {
                    return reader.ReadToEnd();
                }
            } catch { return ""; }
        }
        public static string HttpGetWithStatus(string url, int timeout, out int statusCode, out string errorMsg, string secret = "") {
            statusCode = 0;
            errorMsg = "";
            try {
                var req = CreateLocalRequest(url, "GET", timeout, secret);
                using (var resp = (HttpWebResponse)req.GetResponse()) {
                    statusCode = (int)resp.StatusCode;
                    using (var stream = resp.GetResponseStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8)) {
                        return reader.ReadToEnd();
                    }
                }
            } catch (WebException wex) {
                if (wex.Response != null) {
                    try {
                        using (var resp = (HttpWebResponse)wex.Response) {
                            statusCode = (int)resp.StatusCode;
                            using (var stream = resp.GetResponseStream())
                            using (var rdr = new StreamReader(stream, Encoding.UTF8)) {
                                errorMsg = ExtractJsonMessage(rdr.ReadToEnd());
                            }
                        }
                    } catch {
                        errorMsg = wex.Message;
                    }
                } else {
                    errorMsg = wex.Status == WebExceptionStatus.Timeout ? "Timeout" : wex.Message;
                }
                return "";
            } catch (Exception ex) {
                errorMsg = ex.Message;
                return "";
            }
        }
        public static bool HttpPutJson(string url, string json, int timeout = 3000, string secret = "") {
            return HttpSendJson(url, "PUT", json, timeout, secret);
        }
        public static string ExtractJsonMessage(string body) {
            if (string.IsNullOrEmpty(body)) return "";
            var m = Regex.Match(body, "\"message\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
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
        public static bool HttpPutJsonWithDetail(string url, string json, int timeout, string secret, out string errorMsg) {
            errorMsg = "";
            try {
                var req = CreateControllerRequest(url, "PUT", timeout, secret);
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json ?? "");
                req.ContentType = "application/json";
                req.ContentLength = bytes.Length;
                using (var st = req.GetRequestStream()) {
                    st.Write(bytes, 0, bytes.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse()) {
                    return ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300);
                }
            } catch (WebException wex) {
                if (wex.Response != null) {
                    try {
                        using (var resp = (HttpWebResponse)wex.Response)
                        using (var rdr = new StreamReader(resp.GetResponseStream(), System.Text.Encoding.UTF8)) {
                            errorMsg = ExtractJsonMessage(rdr.ReadToEnd());
                        }
                    } catch {
                        errorMsg = wex.Message;
                    }
                } else {
                    errorMsg = wex.Status == WebExceptionStatus.Timeout ? "请求超时 / Timeout" : wex.Message;
                }
                return false;
            } catch (Exception ex) {
                errorMsg = ex.Message;
                return false;
            }
        }
        public static void HttpGetAsync(string url, int timeout = 10000) {
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    HttpGet(url, timeout);
                } catch {}
            });
        }
        public static void HttpGetAsyncUi(System.Windows.Forms.Control invoker, string url, int timeout, Action<string> onResult) {
            ThreadPool.QueueUserWorkItem(_ => {
                string res = "";
                try {
                    res = HttpGet(url, timeout, "");
                } catch {}
                if (invoker != null && !invoker.IsDisposed && invoker.IsHandleCreated && onResult != null) {
                    try {
                        string captured = res;
                        invoker.BeginInvoke(new Action(() => {
                            try { onResult(captured); } catch {}
                        }));
                    } catch {}
                }
            });
        }
    }
    public class ProxyPreloadHelper {
        public sealed class PreloadSnapshot {
            public readonly string ProxiesJson;
            public readonly string ProvidersJson;
            public readonly int ProvidersCount;
            public readonly bool ProvidersFetchCompleted;
            public readonly long Version;

            public PreloadSnapshot(string proxiesJson, string providersJson, int providersCount, bool providersFetchCompleted, long version) {
                ProxiesJson = proxiesJson;
                ProvidersJson = providersJson;
                ProvidersCount = providersCount;
                ProvidersFetchCompleted = providersFetchCompleted;
                Version = version;
            }
        }

        private static readonly object _cacheLock = new object();
        private static string _cachedProxiesJson = null;
        private static string _cachedProvidersJson = null;
        private static int _cachedProvidersCount = 0;
        private static bool _providersFetchCompleted = false;
        private static long _preloadVersion = 0;
        private static PreloadSnapshot _snapshot = new PreloadSnapshot(null, null, 0, false, 0);
        private static int _preloadingProxies = 0;
        private static int _preloadingProviders = 0;

        private static void RebuildSnapshotLocked() {
            _snapshot = new PreloadSnapshot(_cachedProxiesJson, _cachedProvidersJson, _cachedProvidersCount, _providersFetchCompleted, _preloadVersion);
        }

        public static string CachedProxiesJson {
            get { lock (_cacheLock) { return _cachedProxiesJson; } }
            set { lock (_cacheLock) { _cachedProxiesJson = value; RebuildSnapshotLocked(); } }
        }

        public static string CachedProvidersJson {
            get { lock (_cacheLock) { return _cachedProvidersJson; } }
            set { lock (_cacheLock) { _cachedProvidersJson = value; RebuildSnapshotLocked(); } }
        }

        public static int CachedProvidersCount {
            get { lock (_cacheLock) { return _cachedProvidersCount; } }
            set { lock (_cacheLock) { _cachedProvidersCount = value; RebuildSnapshotLocked(); } }
        }

        public static bool ProvidersFetchCompleted {
            get { lock (_cacheLock) { return _providersFetchCompleted; } }
            set { lock (_cacheLock) { _providersFetchCompleted = value; RebuildSnapshotLocked(); } }
        }

        public static PreloadSnapshot GetSnapshot() {
            lock (_cacheLock) { return _snapshot; }
        }

        public static long GetPreloadVersion() {
            lock (_cacheLock) { return _preloadVersion; }
        }

        private static void BumpVersion() {
            lock (_cacheLock) {
                _preloadVersion++;
                RebuildSnapshotLocked();
            }
        }

        public static bool HasRealProxies(string json) {
            if (string.IsNullOrEmpty(json)) return false;
            return Regex.IsMatch(json, "\"type\"\\s*:\\s*\"(?!Selector|URLTest|Fallback|LoadBalance|Compatible|Direct|Reject|Pass)[^\"]+\"", RegexOptions.IgnoreCase);
        }

        public static bool HasLoadedExternalProviders(string json) {
            if (string.IsNullOrEmpty(json)) return false;
            // Compatible 组固定返回 0001-01-01，只有真实外置 HTTP/File 订阅加载成功后才会出现真实年份 updatedAt
            return Regex.IsMatch(json, "\"updatedAt\"\\s*:\\s*\"(?!0001-)\\d{4}-");
        }

        public static void StartPreload(string baseUrl) {
            string cleanBase = (baseUrl ?? "").TrimEnd('/');
            if (string.IsNullOrEmpty(cleanBase)) return;

            if (Interlocked.CompareExchange(ref _preloadingProxies, 1, 0) == 0) {
                ThreadPool.QueueUserWorkItem(_ => {
                    try {
                        int stableTicks = 0;
                        bool hasAnyReal = false;
                        for (int retry = 0; retry < 60; retry++) {
                            string pJson = CoreApiHelper.HttpGet(cleanBase + "/proxies", 3000, "");
                            if (!string.IsNullOrEmpty(pJson) && HasRealProxies(pJson)) {
                                hasAnyReal = true;
                                bool updated = false;
                                lock (_cacheLock) {
                                    if (!string.Equals(_cachedProxiesJson, pJson, StringComparison.Ordinal)) {
                                        _cachedProxiesJson = pJson;
                                        _preloadVersion++;
                                        RebuildSnapshotLocked();
                                        updated = true;
                                    }
                                }
                                if (updated) {
                                    stableTicks = 0;
                                } else {
                                    stableTicks++;
                                }
                                if (ProvidersFetchCompleted && stableTicks >= 3) {
                                    break;
                                }
                            } else if (hasAnyReal && ProvidersFetchCompleted) {
                                break;
                            }
                            Thread.Sleep(250);
                        }
                    } catch {}
                    finally {
                        Interlocked.Exchange(ref _preloadingProxies, 0);
                    }
                });
            }

            if (Interlocked.CompareExchange(ref _preloadingProviders, 1, 0) == 0) {
                ProvidersFetchCompleted = false;
                ThreadPool.QueueUserWorkItem(_ => {
                    try {
                        int stableLoadedTicks = 0;
                        int lastJsonLen = -1;
                        int lastLoadedCount = 0;
                        for (int retry = 0; retry < 60; retry++) {
                            string provJson = CoreApiHelper.HttpGet(cleanBase + "/providers/proxies", 4000, "");
                            if (!string.IsNullOrEmpty(provJson)) {
                                var extMatches = Regex.Matches(provJson, "\"vehicleType\"\\s*:\\s*\"(?!Compatible)[^\"]+\"");
                                int extTotal = extMatches.Count;
                                int extLoaded = Regex.Matches(provJson, "\"updatedAt\"\\s*:\\s*\"(?!0001-)\\d{4}-").Count;
                                lock (_cacheLock) {
                                    if (extTotal > 0) {
                                        _cachedProvidersCount = extTotal;
                                    }
                                    bool changed = !string.Equals(_cachedProvidersJson, provJson, StringComparison.Ordinal);
                                    _cachedProvidersJson = provJson;
                                    if (changed || extLoaded > lastLoadedCount) {
                                        _preloadVersion++;
                                    }
                                    RebuildSnapshotLocked();
                                }
                                if (extLoaded > lastLoadedCount) {
                                    lastLoadedCount = extLoaded;
                                    // 外置 provider 新加载后，立刻联动拉一次 /proxies 以补全区域组（如 Main / JP）
                                    try {
                                        string latestProxies = CoreApiHelper.HttpGet(cleanBase + "/proxies", 3000, "");
                                        if (!string.IsNullOrEmpty(latestProxies)) {
                                            lock (_cacheLock) {
                                                if (!string.Equals(_cachedProxiesJson, latestProxies, StringComparison.Ordinal)) {
                                                    _cachedProxiesJson = latestProxies;
                                                    _preloadVersion++;
                                                    RebuildSnapshotLocked();
                                                }
                                            }
                                        }
                                    } catch {}
                                }
                                if (extTotal > 0 && extLoaded >= extTotal) {
                                    if (provJson.Length == lastJsonLen) {
                                        stableLoadedTicks++;
                                        if (stableLoadedTicks >= 2) break;
                                    } else {
                                        stableLoadedTicks = 0;
                                    }
                                    lastJsonLen = provJson.Length;
                                }
                            }
                            Thread.Sleep(250);
                        }
                    } catch {}
                    finally {
                        ProvidersFetchCompleted = true;
                        try {
                            string finalProxies = CoreApiHelper.HttpGet(cleanBase + "/proxies", 3000, "");
                            if (!string.IsNullOrEmpty(finalProxies) && HasRealProxies(finalProxies)) {
                                lock (_cacheLock) {
                                    if (!string.Equals(_cachedProxiesJson, finalProxies, StringComparison.Ordinal)) {
                                        _cachedProxiesJson = finalProxies;
                                        _preloadVersion++;
                                        RebuildSnapshotLocked();
                                    }
                                }
                            }
                        } catch {}
                        Interlocked.Exchange(ref _preloadingProviders, 0);
                    }
                });
            }
        }
        public static void ResetProvidersCache() {
            lock (_cacheLock) {
                _cachedProvidersJson = null;
                _providersFetchCompleted = false;
                _preloadVersion++;
                RebuildSnapshotLocked();
            }
        }
        public static void ResetAllCache() {
            lock (_cacheLock) {
                _cachedProxiesJson = null;
                _cachedProvidersJson = null;
                _cachedProvidersCount = 0;
                _providersFetchCompleted = false;
                _preloadVersion++;
                RebuildSnapshotLocked();
            }
        }
    }
}
