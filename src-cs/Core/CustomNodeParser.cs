using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace dekisugiwin.Core
{
    public enum CustomNodeRole
    {
        Direct = 0,
        RelayEntry = 1,
        RelayExit = 2
    }

    public sealed class CustomNodeEntry
    {
        public string Name { get; set; }
        public string Type { get; set; }
        public string Server { get; set; }
        public string Port { get; set; }
        public bool Enabled { get; set; }
        public CustomNodeRole Role { get; set; }
        public bool UseChainRelay
        {
            get { return Role == CustomNodeRole.RelayExit; }
            set
            {
                if (value) Role = CustomNodeRole.RelayExit;
                else if (Role == CustomNodeRole.RelayExit) Role = CustomNodeRole.Direct;
            }
        }
        public bool IsRelayEntry
        {
            get { return Role == CustomNodeRole.RelayEntry; }
        }
        public string DialerProxy { get; set; }
        public bool UdpEnabled { get; set; }
        public string RawYaml { get; set; }

        public CustomNodeEntry()
        {
            Name = "";
            Type = "";
            Server = "";
            Port = "";
            Enabled = true;
            Role = CustomNodeRole.Direct;
            DialerProxy = "";
            UdpEnabled = true;
            RawYaml = "";
        }

        public CustomNodeEntry Clone()
        {
            return new CustomNodeEntry
            {
                Name = this.Name,
                Type = this.Type,
                Server = this.Server,
                Port = this.Port,
                Enabled = this.Enabled,
                Role = this.Role,
                DialerProxy = this.DialerProxy,
                UdpEnabled = this.UdpEnabled,
                RawYaml = this.RawYaml
            };
        }
    }

    public static class CustomNodeParser
    {
        public const string ChainRelayGroupName = "Chain-Relay";
        public const string DisabledMetaKey = "x-dekisugi-disabled";
        public const string RelayEntryMetaKey = "x-dekisugi-relay-entry";

        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "🌐 Direct",
            "⛔️ Reject",
            "🌐 DNS_Hijack",
            "DIRECT",
            "REJECT",
            "REJECT-DROP",
            "PASS",
            "COMPATIBLE",
            "GLOBAL",
            "Main Proxy",
            ChainRelayGroupName
        };

        private static string DecodeUrlSafeBase64(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string s = input.Trim().Replace('-', '+').Replace('_', '/');
            int mod = s.Length % 4;
            if (mod == 2) s += "==";
            else if (mod == 3) s += "=";
            else if (mod == 1) return null;
            try
            {
                byte[] bytes = Convert.FromBase64String(s);
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return null;
            }
        }

        private static string UrlDecode(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try
            {
                return Uri.UnescapeDataString(s.Replace('+', ' '));
            }
            catch
            {
                return s;
            }
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query)) return dict;
            string q = query.StartsWith("?", StringComparison.Ordinal) ? query.Substring(1) : query;
            string[] pairs = q.Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                string pair = pairs[i];
                if (string.IsNullOrEmpty(pair)) continue;
                int eq = pair.IndexOf('=');
                if (eq < 0)
                {
                    string kOnly = UrlDecode(pair).Trim();
                    if (!string.IsNullOrEmpty(kOnly)) dict[kOnly] = "";
                }
                else
                {
                    string k = UrlDecode(pair.Substring(0, eq)).Trim();
                    string v = UrlDecode(pair.Substring(eq + 1));
                    if (!string.IsNullOrEmpty(k)) dict[k] = v;
                }
            }
            return dict;
        }

        private static string GetQuery(Dictionary<string, string> q, string key, string fallback = "")
        {
            string val;
            if (q != null && q.TryGetValue(key, out val) && val != null) return val;
            return fallback;
        }

        private static bool ParseBoolFlag(string raw, bool fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            string s = raw.Trim().ToLowerInvariant();
            if (s == "1" || s == "true" || s == "yes" || s == "on") return true;
            if (s == "0" || s == "false" || s == "no" || s == "off") return false;
            return fallback;
        }

        private static bool TryParsePort(string raw, out int port)
        {
            port = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (!Regex.IsMatch(s, @"^\d+$")) return false;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) && port >= 1 && port <= 65535;
        }

        private static bool TrySplitHostPort(string hostPort, out string host, out int port)
        {
            host = "";
            port = 0;
            if (string.IsNullOrWhiteSpace(hostPort)) return false;
            string s = hostPort.Trim();
            if (s.StartsWith("[", StringComparison.Ordinal))
            {
                int close = s.IndexOf(']');
                if (close <= 1 || close + 2 >= s.Length || s[close + 1] != ':') return false;
                host = s.Substring(1, close - 1);
                return TryParsePort(s.Substring(close + 2), out port);
            }
            int colon = s.LastIndexOf(':');
            if (colon <= 0 || colon + 1 >= s.Length) return false;
            host = s.Substring(0, colon);
            return TryParsePort(s.Substring(colon + 1), out port);
        }

        private static string GetScalarString(YamlMapNode map, string key)
        {
            if (map == null) return "";
            var sc = map.GetValue(key) as YamlScalarNode;
            if (sc == null || sc.IsExplicitNull) return "";
            return sc.Value ?? "";
        }

        private static void SetScalar(YamlMapNode map, string key, string value, bool forceDoubleQuote = false)
        {
            if (map == null) return;
            map.SetEntry(key, new YamlScalarNode(value ?? "", forceDoubleQuote ? YamlQuoteStyle.Double : YamlQuoteStyle.None, false));
        }

        private static void SetBool(YamlMapNode map, string key, bool value)
        {
            map.SetEntry(key, new YamlScalarNode(value ? "true" : "false", YamlQuoteStyle.None, false));
        }

        private static void SetInt(YamlMapNode map, string key, int value)
        {
            map.SetEntry(key, new YamlScalarNode(value.ToString(CultureInfo.InvariantCulture), YamlQuoteStyle.None, false));
        }

        private static void SetStringList(YamlMapNode map, string key, IEnumerable<string> items)
        {
            var seq = new YamlSeqNode();
            if (items != null)
            {
                foreach (string item in items)
                {
                    if (!string.IsNullOrWhiteSpace(item))
                    {
                        seq.Items.Add(new YamlScalarNode(item.Trim(), YamlQuoteStyle.None, false));
                    }
                }
            }
            if (seq.Items.Count > 0)
            {
                map.SetEntry(key, seq);
            }
        }

        private static void EnsureSafeStringScalars(YamlMapNode map)
        {
            if (map == null) return;
            var ro = map.GetValue("reality-opts") as YamlMapNode;
            if (ro == null) return;
            var sid = ro.GetValue("short-id") as YamlScalarNode;
            if (sid == null || sid.IsExplicitNull || string.IsNullOrEmpty(sid.Value)) return;
            if (sid.QuoteStyle == YamlQuoteStyle.None && Regex.IsMatch(sid.Value, @"^\d+(?:[eE][+-]?\d+)?$"))
            {
                SetScalar(ro, "short-id", sid.Value, true);
            }
        }

        private static CustomNodeEntry BuildEntryFromMap(YamlMapNode map)
        {
            EnsureSafeStringScalars(map);
            string disabledStr = GetScalarString(map, DisabledMetaKey);
            bool isEnabled = !ParseBoolFlag(disabledStr, false);
            string relayEntryStr = GetScalarString(map, RelayEntryMetaKey);
            bool markedRelayEntry = ParseBoolFlag(relayEntryStr, false);
            map.RemoveKey(DisabledMetaKey);
            map.RemoveKey(RelayEntryMetaKey);

            string rawBlock = YamlMergeEngine.SerializeNodeAsBlockYaml(map, "\n").TrimEnd('\r', '\n');
            string dialer = GetScalarString(map, "dialer-proxy").Trim();
            string udpStr = GetScalarString(map, "udp");
            bool udpVal = string.IsNullOrEmpty(udpStr) ? true : ParseBoolFlag(udpStr, true);

            CustomNodeRole role;
            if (string.Equals(dialer, ChainRelayGroupName, StringComparison.OrdinalIgnoreCase))
            {
                role = CustomNodeRole.RelayExit;
            }
            else if (!string.IsNullOrEmpty(dialer))
            {
                role = CustomNodeRole.Direct;
            }
            else if (markedRelayEntry)
            {
                role = CustomNodeRole.RelayEntry;
            }
            else
            {
                role = CustomNodeRole.Direct;
            }

            return new CustomNodeEntry
            {
                Name = GetScalarString(map, "name").Trim(),
                Type = GetScalarString(map, "type").Trim().ToLowerInvariant(),
                Server = GetScalarString(map, "server").Trim(),
                Port = GetScalarString(map, "port").Trim(),
                Enabled = isEnabled,
                Role = role,
                DialerProxy = dialer,
                UdpEnabled = udpVal,
                RawYaml = rawBlock
            };
        }

        public static void SyncFlagsToRawYaml(CustomNodeEntry entry)
        {
            if (entry == null) return;
            bool preservedEnabled = entry.Enabled;
            CustomNodeRole preservedRole = entry.Role;
            YamlMapNode map = YamlMergeEngine.ParseTopLevelMap(entry.RawYaml ?? "");
            EnsureSafeStringScalars(map);
            SetBool(map, "udp", entry.UdpEnabled);

            string existingDialer = GetScalarString(map, "dialer-proxy").Trim();
            if (preservedRole == CustomNodeRole.RelayExit)
            {
                SetScalar(map, "dialer-proxy", ChainRelayGroupName, false);
            }
            else if (preservedRole == CustomNodeRole.RelayEntry)
            {
                map.RemoveKey("dialer-proxy");
            }
            else if (string.Equals(existingDialer, ChainRelayGroupName, StringComparison.OrdinalIgnoreCase))
            {
                map.RemoveKey("dialer-proxy");
            }

            CustomNodeEntry refreshed = BuildEntryFromMap(map);
            entry.Name = refreshed.Name;
            entry.Type = refreshed.Type;
            entry.Server = refreshed.Server;
            entry.Port = refreshed.Port;
            entry.Enabled = preservedEnabled;
            entry.Role = preservedRole;
            entry.DialerProxy = refreshed.DialerProxy;
            entry.UdpEnabled = refreshed.UdpEnabled;
            entry.RawYaml = refreshed.RawYaml;
        }

        public static List<CustomNodeEntry> ParseNodesYamlFile(string nodesYaml)
        {
            var result = new List<CustomNodeEntry>();
            if (!YamlMergeEngine.HasEffectiveOverrideContent(nodesYaml)) return result;
            try
            {
                YamlMapNode root = YamlMergeEngine.ParseTopLevelMap(nodesYaml);
                var seq = root.GetValue("proxies") as YamlSeqNode;
                if (seq == null) return result;

                for (int i = 0; i < seq.Items.Count; i++)
                {
                    var map = seq.Items[i] as YamlMapNode;
                    if (map == null) continue;
                    CustomNodeEntry entry = BuildEntryFromMap(map);
                    if (!string.IsNullOrEmpty(entry.Name) && !string.IsNullOrEmpty(entry.Type))
                    {
                        result.Add(entry);
                    }
                }
            }
            catch { }
            return result;
        }

        public static string SerializeNodesYamlFile(IEnumerable<CustomNodeEntry> entries)
        {
            if (entries == null) return "";
            var seq = new YamlSeqNode();
            foreach (CustomNodeEntry entry in entries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.RawYaml)) continue;
                try
                {
                    YamlMapNode map = YamlMergeEngine.ParseTopLevelMap(entry.RawYaml);
                    if (string.IsNullOrWhiteSpace(GetScalarString(map, "name")) ||
                        string.IsNullOrWhiteSpace(GetScalarString(map, "type")))
                    {
                        continue;
                    }
                    EnsureSafeStringScalars(map);
                    map.RemoveKey(DisabledMetaKey);
                    map.RemoveKey(RelayEntryMetaKey);
                    if (!entry.Enabled)
                    {
                        SetBool(map, DisabledMetaKey, true);
                    }
                    if (entry.Role == CustomNodeRole.RelayExit)
                    {
                        SetScalar(map, "dialer-proxy", ChainRelayGroupName, false);
                    }
                    else if (entry.Role == CustomNodeRole.RelayEntry)
                    {
                        map.RemoveKey("dialer-proxy");
                        SetBool(map, RelayEntryMetaKey, true);
                    }
                    seq.Items.Add(map);
                }
                catch { }
            }
            if (seq.Items.Count == 0) return "";
            var root = new YamlMapNode();
            root.SetEntry("proxies", seq);
            return YamlMergeEngine.SerializeNodeAsBlockYaml(root, "\n");
        }

        private static int CountLeadingSpaces(string s)
        {
            int count = 0;
            while (count < s.Length && s[count] == ' ') count++;
            return count;
        }

        private static void TrimOuterBlankLines(List<string> lines)
        {
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0])) lines.RemoveAt(0);
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[lines.Count - 1])) lines.RemoveAt(lines.Count - 1);
        }

        private static string PreprocessYamlOrImportText(string raw)
        {
            string normalized = YamlMergeEngine.StripBom(raw ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
            var lines = new List<string>(normalized.Split('\n'));
            TrimOuterBlankLines(lines);
            if (lines.Count == 0) return "";

            if (lines.Count >= 2 &&
                Regex.IsMatch(lines[0], @"^\s*```[A-Za-z0-9_-]*\s*$") &&
                Regex.IsMatch(lines[lines.Count - 1], @"^\s*```\s*$"))
            {
                lines.RemoveAt(lines.Count - 1);
                lines.RemoveAt(0);
                TrimOuterBlankLines(lines);
                if (lines.Count == 0) return "";
            }

            // Convert leading tabs on each line to 2 spaces without touching interior text
            for (int i = 0; i < lines.Count; i++)
            {
                string ln = lines[i];
                if (string.IsNullOrWhiteSpace(ln))
                {
                    lines[i] = "";
                    continue;
                }
                int leadTabs = 0;
                int pos = 0;
                while (pos < ln.Length && (ln[pos] == ' ' || ln[pos] == '\t'))
                {
                    if (ln[pos] == '\t') leadTabs++;
                    pos++;
                }
                if (leadTabs > 0)
                {
                    lines[i] = ln.Substring(0, pos).Replace("\t", "  ") + ln.Substring(pos);
                }
            }

            // Strip common leading indentation across all non-empty lines
            int minIndent = int.MaxValue;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Length == 0) continue;
                int ind = CountLeadingSpaces(lines[i]);
                if (ind < minIndent) minIndent = ind;
            }
            if (minIndent > 0 && minIndent != int.MaxValue)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Length >= minIndent) lines[i] = lines[i].Substring(minIndent);
                }
            }

            // Handle drag-selected snippets missing leading spaces on line 1
            if (lines.Count >= 2 && lines[0].Length > 0 && CountLeadingSpaces(lines[0]) == 0)
            {
                if (lines[0].StartsWith("- ", StringComparison.Ordinal))
                {
                    int firstNext = -1;
                    for (int i = 1; i < lines.Count; i++)
                    {
                        if (lines[i].Length > 0) { firstNext = i; break; }
                    }
                    if (firstNext > 0)
                    {
                        int i1 = CountLeadingSpaces(lines[firstNext]);
                        string t1 = lines[firstNext].Substring(i1);
                        if (i1 >= 4 && !t1.StartsWith("- ", StringComparison.Ordinal))
                        {
                            int shift = i1 - 2;
                            int restMin = int.MaxValue;
                            bool hasSiblingDash = false;
                            bool dashAlignOk = true;
                            for (int i = 1; i < lines.Count; i++)
                            {
                                if (lines[i].Length == 0) continue;
                                int ind = CountLeadingSpaces(lines[i]);
                                if (ind < restMin) restMin = ind;
                                string tr = lines[i].Substring(ind);
                                if (tr.StartsWith("- ", StringComparison.Ordinal))
                                {
                                    hasSiblingDash = true;
                                    if (ind != shift) dashAlignOk = false;
                                }
                            }
                            if (restMin >= 2 && restMin >= shift && dashAlignOk && (hasSiblingDash || restMin == i1))
                            {
                                for (int i = 1; i < lines.Count; i++)
                                {
                                    if (lines[i].Length >= shift) lines[i] = lines[i].Substring(shift);
                                }
                            }
                        }
                    }
                }
                else if (Regex.IsMatch(lines[0], @"^[A-Za-z0-9_-]+\s*:\s*\S"))
                {
                    int subMin = int.MaxValue;
                    for (int i = 1; i < lines.Count; i++)
                    {
                        if (lines[i].Length == 0) continue;
                        int ind = CountLeadingSpaces(lines[i]);
                        if (ind < subMin) subMin = ind;
                    }
                    if (subMin >= 2 && subMin != int.MaxValue)
                    {
                        for (int i = 1; i < lines.Count; i++)
                        {
                            if (lines[i].Length >= subMin) lines[i] = lines[i].Substring(subMin);
                        }
                    }
                }
            }

            return string.Join("\n", lines.ToArray());
        }

        private static void NormalizeNodeTypeAlias(YamlMapNode map)
        {
            if (map == null) return;
            string rawType = GetScalarString(map, "type").Trim();
            if (string.IsNullOrEmpty(rawType)) return;
            string lower = rawType.ToLowerInvariant();
            string canonical = lower;
            if (lower == "shadowsocks") canonical = "ss";
            else if (lower == "shadowsocksr") canonical = "ssr";
            else if (lower == "hy2") canonical = "hysteria2";
            else if (lower == "hy" || lower == "hy1") canonical = "hysteria";
            else if (lower == "wg") canonical = "wireguard";
            else if (lower == "socks") canonical = "socks5";
            if (!string.Equals(rawType, canonical, StringComparison.Ordinal))
            {
                SetScalar(map, "type", canonical, false);
            }
        }

        public static bool ValidateSingleNodeYaml(string rawYaml, out CustomNodeEntry entry, out string error)
        {
            entry = null;
            error = "";
            string cleanYaml = PreprocessYamlOrImportText(rawYaml);
            if (!YamlMergeEngine.HasEffectiveOverrideContent(cleanYaml))
            {
                error = "节点 YAML 不能为空。\nNode YAML cannot be empty.";
                return false;
            }
            try
            {
                YamlNode parsed = YamlMergeEngine.ParseFragment(cleanYaml);
                YamlMapNode nodeMap = null;

                var asMap = parsed as YamlMapNode;
                var asSeq = parsed as YamlSeqNode;
                if (asMap != null)
                {
                    var nestedProxies = asMap.GetValue("proxies") as YamlSeqNode;
                    if (nestedProxies != null && asMap.Entries.Count == 1)
                    {
                        if (nestedProxies.Items.Count != 1)
                        {
                            error = "单节点编辑器仅允许包含 1 个节点。\nSingle node editor expects exactly 1 node.";
                            return false;
                        }
                        nodeMap = nestedProxies.Items[0] as YamlMapNode;
                    }
                    else
                    {
                        nodeMap = asMap;
                    }
                }
                else if (asSeq != null)
                {
                    if (asSeq.Items.Count != 1)
                    {
                        error = "单节点编辑器仅允许包含 1 个节点。\nSingle node editor expects exactly 1 node.";
                        return false;
                    }
                    nodeMap = asSeq.Items[0] as YamlMapNode;
                }

                if (nodeMap == null)
                {
                    error = "节点格式必须为 YAML 对象（mapping）。\nNode must be a YAML mapping.";
                    return false;
                }

                NormalizeNodeTypeAlias(nodeMap);
                string name = GetScalarString(nodeMap, "name").Trim();
                string type = GetScalarString(nodeMap, "type").Trim();
                if (string.IsNullOrEmpty(name))
                {
                    error = "节点缺少必填字段：name\nNode is missing required field: name";
                    return false;
                }
                if (string.IsNullOrEmpty(type))
                {
                    error = "节点缺少必填字段：type\nNode is missing required field: type";
                    return false;
                }
                if (ReservedNames.Contains(name))
                {
                    error = "节点名称 '" + name + "' 为系统保留名称，请更换其他名称。\nNode name '" + name + "' is reserved.";
                    return false;
                }

                entry = BuildEntryFromMap(nodeMap);
                return true;
            }
            catch (YamlParseException yex)
            {
                error = "YAML 语法错误：\nYAML syntax error:\n" + yex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string MakeUniqueName(string desired, HashSet<string> usedNames)
        {
            string baseName = string.IsNullOrWhiteSpace(desired) ? "Custom-Node" : desired.Trim();
            if (ReservedNames.Contains(baseName))
            {
                baseName = baseName + "-Custom";
            }
            string candidate = baseName;
            int idx = 2;
            while (usedNames.Contains(candidate))
            {
                candidate = baseName + "-" + idx.ToString(CultureInfo.InvariantCulture);
                idx++;
            }
            usedNames.Add(candidate);
            return candidate;
        }

        private static void ApplyDefaultsToParsedNode(YamlMapNode map, CustomNodeRole defaultRole, HashSet<string> usedNames, string fallbackName)
        {
            string rawName = GetScalarString(map, "name").Trim();
            string uniqueName = MakeUniqueName(string.IsNullOrEmpty(rawName) ? fallbackName : rawName, usedNames);
            SetScalar(map, "name", uniqueName, false);

            if (map.GetValue("udp") == null)
            {
                SetBool(map, "udp", true);
            }

            if (map.GetValue("dialer-proxy") == null && map.GetValue(RelayEntryMetaKey) == null)
            {
                if (defaultRole == CustomNodeRole.RelayExit)
                {
                    SetScalar(map, "dialer-proxy", ChainRelayGroupName, false);
                }
                else if (defaultRole == CustomNodeRole.RelayEntry)
                {
                    SetBool(map, RelayEntryMetaKey, true);
                }
            }
        }

        public static bool ParseImportText(
            string input,
            bool defaultChainRelay,
            IEnumerable<string> existingNames,
            out List<CustomNodeEntry> added,
            out string error)
        {
            return ParseImportTextWithRole(
                input,
                defaultChainRelay ? CustomNodeRole.RelayExit : CustomNodeRole.Direct,
                existingNames,
                out added,
                out error);
        }

        public static bool ParseImportTextWithRole(
            string input,
            CustomNodeRole defaultRole,
            IEnumerable<string> existingNames,
            out List<CustomNodeEntry> added,
            out string error)
        {
            added = new List<CustomNodeEntry>();
            error = "";
            string clean = PreprocessYamlOrImportText(input);
            if (string.IsNullOrWhiteSpace(clean))
            {
                error = "请先粘贴节点链接或 Clash YAML 配置。\nPlease paste node links or Clash YAML first.";
                return false;
            }

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingNames != null)
            {
                foreach (string n in existingNames)
                {
                    if (!string.IsNullOrWhiteSpace(n)) usedNames.Add(n.Trim());
                }
            }

            // Detect YAML block input
            bool looksLikeYaml =
                Regex.IsMatch(clean, @"(?m)^proxies\s*:") ||
                Regex.IsMatch(clean, @"(?m)^-\s+(?:[A-Za-z0-9_-]+\s*:|\{)") ||
                Regex.IsMatch(clean, @"(?m)^\{\s*[A-Za-z0-9_""'-]+\s*:") ||
                Regex.IsMatch(clean, @"(?m)^type\s*:\s*\S");

            if (looksLikeYaml)
            {
                try
                {
                    YamlNode parsed = YamlMergeEngine.ParseFragment(clean);
                    var maps = new List<YamlMapNode>();
                    var asMap = parsed as YamlMapNode;
                    var asSeq = parsed as YamlSeqNode;

                    if (asSeq != null)
                    {
                        for (int i = 0; i < asSeq.Items.Count; i++)
                        {
                            var m = asSeq.Items[i] as YamlMapNode;
                            if (m != null) maps.Add(m);
                        }
                    }
                    else if (asMap != null)
                    {
                        var px = asMap.GetValue("proxies") as YamlSeqNode;
                        if (px != null)
                        {
                            for (int i = 0; i < px.Items.Count; i++)
                            {
                                var m = px.Items[i] as YamlMapNode;
                                if (m != null) maps.Add(m);
                            }
                        }
                        else
                        {
                            maps.Add(asMap);
                        }
                    }

                    if (maps.Count == 0)
                    {
                        error = "未在 YAML 中识别到有效节点。\nNo valid nodes found in YAML.";
                        return false;
                    }

                    for (int i = 0; i < maps.Count; i++)
                    {
                        YamlMapNode m = maps[i];
                        NormalizeNodeTypeAlias(m);
                        string type = GetScalarString(m, "type").Trim();
                        if (string.IsNullOrEmpty(type))
                        {
                            error = "第 " + (i + 1) + " 个节点缺少必填字段 type。\nNode #" + (i + 1) + " is missing required field: type.";
                            added.Clear();
                            return false;
                        }
                        string srv = GetScalarString(m, "server").Trim();
                        string prt = GetScalarString(m, "port").Trim();
                        string fbName = !string.IsNullOrEmpty(srv)
                            ? (type.ToUpperInvariant() + "-" + srv + (string.IsNullOrEmpty(prt) ? "" : (":" + prt)))
                            : (type.ToUpperInvariant() + "-Node");
                        ApplyDefaultsToParsedNode(m, defaultRole, usedNames, fbName);
                        added.Add(BuildEntryFromMap(m));
                    }
                    return true;
                }
                catch (YamlParseException yex)
                {
                    error = "YAML 解析失败：\nYAML parse failed:\n" + yex.Message;
                    return false;
                }
            }

            // Line-by-line URI / residential proxy parsing
            string[] lines = clean.Split('\n');
            var errors = new List<string>();

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#", StringComparison.Ordinal)) continue;

                YamlMapNode nodeMap;
                string lineErr;
                string fallbackName;
                if (TryParseSingleUriLine(line, out nodeMap, out fallbackName, out lineErr))
                {
                    ApplyDefaultsToParsedNode(nodeMap, defaultRole, usedNames, fallbackName);
                    added.Add(BuildEntryFromMap(nodeMap));
                }
                else
                {
                    errors.Add("第 " + (i + 1) + " 行：" + lineErr);
                }
            }

            if (errors.Count > 0)
            {
                error = string.Join("\n", errors.ToArray());
                return false;
            }
            if (added.Count == 0)
            {
                error = "未识别到有效的节点链接。\nNo valid node links recognized.";
                return false;
            }
            return true;
        }

        private static bool TryParseSingleUriLine(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "Custom-Node";
            error = "";

            int schemeEnd = line.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd > 0)
            {
                string scheme = line.Substring(0, schemeEnd).Trim().ToLowerInvariant();
                if (scheme == "ss") return TryParseSs(line, out nodeMap, out fallbackName, out error);
                if (scheme == "ssr") return TryParseSsr(line, out nodeMap, out fallbackName, out error);
                if (scheme == "vmess") return TryParseVmess(line, out nodeMap, out fallbackName, out error);
                if (scheme == "vless") return TryParseVless(line, out nodeMap, out fallbackName, out error);
                if (scheme == "trojan") return TryParseTrojan(line, out nodeMap, out fallbackName, out error);
                if (scheme == "hysteria2" || scheme == "hy2") return TryParseHysteria2(line, out nodeMap, out fallbackName, out error);
                if (scheme == "hysteria") return TryParseHysteria1(line, out nodeMap, out fallbackName, out error);
                if (scheme == "tuic") return TryParseTuic(line, out nodeMap, out fallbackName, out error);
                if (scheme == "anytls") return TryParseAnyTls(line, out nodeMap, out fallbackName, out error);
                if (scheme == "socks5" || scheme == "socks" || scheme == "socks5h") return TryParseSocks(line, out nodeMap, out fallbackName, out error);
                if (scheme == "http" || scheme == "https") return TryParseHttp(line, scheme == "https", out nodeMap, out fallbackName, out error);
                if (scheme == "wireguard" || scheme == "wg") return TryParseWireGuard(line, out nodeMap, out fallbackName, out error);
                error = "不支持的协议 / Unsupported scheme: " + scheme + "://";
                return false;
            }

            // Residential SOCKS5 shorthand: host:port:user:pass[#name] or user:pass@host:port[#name]
            return TryParseRawSocksLine(line, out nodeMap, out fallbackName, out error);
        }

        private static void SplitUriBody(
            string line,
            out string userInfo,
            out string hostPort,
            out Dictionary<string, string> query,
            out string fragment)
        {
            userInfo = "";
            hostPort = "";
            query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            fragment = "";

            int schemeEnd = line.IndexOf("://", StringComparison.Ordinal);
            string rest = (schemeEnd >= 0) ? line.Substring(schemeEnd + 3) : line;

            int hashIdx = rest.IndexOf('#');
            if (hashIdx >= 0)
            {
                fragment = UrlDecode(rest.Substring(hashIdx + 1)).Trim();
                rest = rest.Substring(0, hashIdx);
            }

            int qIdx = rest.IndexOf('?');
            if (qIdx >= 0)
            {
                query = ParseQueryString(rest.Substring(qIdx + 1));
                rest = rest.Substring(0, qIdx);
            }

            int slashIdx = rest.IndexOf('/');
            if (slashIdx >= 0)
            {
                rest = rest.Substring(0, slashIdx);
            }

            int atIdx = rest.LastIndexOf('@');
            if (atIdx >= 0)
            {
                userInfo = rest.Substring(0, atIdx);
                hostPort = rest.Substring(atIdx + 1);
            }
            else
            {
                hostPort = rest;
            }
        }

        private static void ApplyTlsAndAlpn(YamlMapNode map, Dictionary<string, string> q, string sniFallback)
        {
            string sni = GetQuery(q, "sni", GetQuery(q, "peer", GetQuery(q, "servername", sniFallback)));
            if (!string.IsNullOrEmpty(sni)) SetScalar(map, "servername", sni);
            string fp = GetQuery(q, "fp", GetQuery(q, "client-fingerprint"));
            if (!string.IsNullOrEmpty(fp)) SetScalar(map, "client-fingerprint", fp);
            string alpn = GetQuery(q, "alpn");
            if (!string.IsNullOrEmpty(alpn)) SetStringList(map, "alpn", alpn.Split(','));
            if (ParseBoolFlag(GetQuery(q, "allowInsecure", GetQuery(q, "insecure", GetQuery(q, "allow_insecure"))), false))
            {
                SetBool(map, "skip-cert-verify", true);
            }
        }

        private static void ApplyTransportOpts(YamlMapNode map, Dictionary<string, string> q, string netType)
        {
            string nt = (netType ?? "").Trim().ToLowerInvariant();
            if (nt == "ws")
            {
                SetScalar(map, "network", "ws");
                var ws = new YamlMapNode();
                string path = GetQuery(q, "path");
                string host = GetQuery(q, "host");
                if (!string.IsNullOrEmpty(path)) SetScalar(ws, "path", path);
                if (!string.IsNullOrEmpty(host))
                {
                    var headers = new YamlMapNode();
                    SetScalar(headers, "Host", host);
                    ws.SetEntry("headers", headers);
                }
                if (ws.Entries.Count > 0) map.SetEntry("ws-opts", ws);
            }
            else if (nt == "grpc")
            {
                SetScalar(map, "network", "grpc");
                string svc = GetQuery(q, "serviceName", GetQuery(q, "grpc-service-name", GetQuery(q, "path")));
                if (!string.IsNullOrEmpty(svc))
                {
                    var grpc = new YamlMapNode();
                    SetScalar(grpc, "grpc-service-name", svc);
                    map.SetEntry("grpc-opts", grpc);
                }
            }
            else if (nt == "httpupgrade")
            {
                SetScalar(map, "network", "ws");
                var ws = new YamlMapNode();
                string path = GetQuery(q, "path");
                string host = GetQuery(q, "host");
                if (!string.IsNullOrEmpty(path)) SetScalar(ws, "path", path);
                if (!string.IsNullOrEmpty(host))
                {
                    var headers = new YamlMapNode();
                    SetScalar(headers, "Host", host);
                    ws.SetEntry("headers", headers);
                }
                SetBool(ws, "v2ray-http-upgrade", true);
                map.SetEntry("ws-opts", ws);
            }
            else if (nt == "h2" || nt == "http")
            {
                SetScalar(map, "network", nt);
            }
            else
            {
                SetScalar(map, "network", "tcp");
            }
        }

        private static bool TryParseSs(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "SS-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string method = "";
            string password = "";
            string server = "";
            int port = 0;

            if (!string.IsNullOrEmpty(userInfo))
            {
                string decodedUser = UrlDecode(userInfo);
                int colon = decodedUser.IndexOf(':');
                if (colon < 0)
                {
                    string b64 = DecodeUrlSafeBase64(decodedUser);
                    if (!string.IsNullOrEmpty(b64))
                    {
                        colon = b64.IndexOf(':');
                        decodedUser = b64;
                    }
                }
                if (colon <= 0)
                {
                    error = "SS 链接缺少有效的加密方式和密码 / Invalid SS credentials";
                    return false;
                }
                method = decodedUser.Substring(0, colon).Trim();
                password = decodedUser.Substring(colon + 1);
                if (!TrySplitHostPort(hostPort, out server, out port))
                {
                    error = "SS 链接地址或端口无效 / Invalid SS host:port";
                    return false;
                }
            }
            else
            {
                string decoded = DecodeUrlSafeBase64(hostPort);
                if (string.IsNullOrEmpty(decoded))
                {
                    error = "无法解码 SS Base64 链接 / Invalid Base64 SS URI";
                    return false;
                }
                int atIdx = decoded.LastIndexOf('@');
                if (atIdx <= 0)
                {
                    error = "SS 链接缺少 '@' 分隔符 / Malformed SS URI";
                    return false;
                }
                string cred = decoded.Substring(0, atIdx);
                string hp = decoded.Substring(atIdx + 1);
                int colon = cred.IndexOf(':');
                if (colon <= 0)
                {
                    error = "SS 链接加密字段无效 / Invalid SS method:password";
                    return false;
                }
                method = cred.Substring(0, colon).Trim();
                password = cred.Substring(colon + 1);
                if (!TrySplitHostPort(hp, out server, out port))
                {
                    error = "SS 链接地址或端口无效 / Invalid SS host:port";
                    return false;
                }
            }

            fallbackName = "SS-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "ss");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            SetScalar(nodeMap, "cipher", method);
            SetScalar(nodeMap, "password", password, true);
            SetBool(nodeMap, "udp", true);

            string pluginRaw = GetQuery(q, "plugin");
            if (!string.IsNullOrEmpty(pluginRaw))
            {
                string[] parts = pluginRaw.Split(';');
                if (parts.Length > 0 && !string.IsNullOrEmpty(parts[0]))
                {
                    string pName = parts[0].Trim();
                    if (string.Equals(pName, "obfs-local", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(pName, "simple-obfs", StringComparison.OrdinalIgnoreCase))
                    {
                        pName = "obfs";
                    }
                    SetScalar(nodeMap, "plugin", pName);
                    var opts = new YamlMapNode();
                    for (int i = 1; i < parts.Length; i++)
                    {
                        int eq = parts[i].IndexOf('=');
                        if (eq > 0)
                        {
                            string ok = parts[i].Substring(0, eq).Trim();
                            string ov = parts[i].Substring(eq + 1).Trim();
                            if (ok == "obfs") ok = "mode";
                            if (ok == "obfs-host") ok = "host";
                            SetScalar(opts, ok, ov);
                        }
                    }
                    if (opts.Entries.Count > 0) nodeMap.SetEntry("plugin-opts", opts);
                }
            }
            return true;
        }

        private static bool TryParseSsr(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "SSR-Node";
            error = "";
            string decoded = DecodeUrlSafeBase64(line.Substring(6));
            if (string.IsNullOrEmpty(decoded))
            {
                error = "无法解码 SSR 链接 / Invalid Base64 SSR URI";
                return false;
            }
            string mainPart = decoded;
            var q = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int qIdx = decoded.IndexOf("/?", StringComparison.Ordinal);
            if (qIdx >= 0)
            {
                mainPart = decoded.Substring(0, qIdx);
                q = ParseQueryString(decoded.Substring(qIdx + 2));
            }
            string[] segs = mainPart.Split(':');
            if (segs.Length < 6)
            {
                error = "SSR 链接字段不完整 / Incomplete SSR URI";
                return false;
            }
            string server = segs[0].Trim();
            int port;
            if (!TryParsePort(segs[1], out port))
            {
                error = "SSR 端口无效 / Invalid SSR port";
                return false;
            }
            string protocol = segs[2].Trim();
            string cipher = segs[3].Trim();
            string obfs = segs[4].Trim();
            string password = DecodeUrlSafeBase64(segs[5]) ?? segs[5];
            string remarks = DecodeUrlSafeBase64(GetQuery(q, "remarks")) ?? "";
            string obfsParam = DecodeUrlSafeBase64(GetQuery(q, "obfsparam")) ?? "";
            string protoParam = DecodeUrlSafeBase64(GetQuery(q, "protoparam")) ?? "";

            fallbackName = "SSR-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(remarks) ? fallbackName : remarks.Trim());
            SetScalar(nodeMap, "type", "ssr");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            SetScalar(nodeMap, "cipher", cipher);
            SetScalar(nodeMap, "password", password, true);
            SetScalar(nodeMap, "protocol", protocol);
            SetScalar(nodeMap, "obfs", obfs);
            if (!string.IsNullOrEmpty(obfsParam)) SetScalar(nodeMap, "obfs-param", obfsParam);
            if (!string.IsNullOrEmpty(protoParam)) SetScalar(nodeMap, "protocol-param", protoParam);
            SetBool(nodeMap, "udp", true);
            return true;
        }

        private static string DictStr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return d[key].ToString().Trim();
        }

        private static bool TryParseVmess(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "VMess-Node";
            error = "";
            string jsonText = DecodeUrlSafeBase64(line.Substring(8));
            if (string.IsNullOrEmpty(jsonText))
            {
                error = "无法解码 VMess Base64 JSON / Invalid VMess URI";
                return false;
            }
            Dictionary<string, object> d;
            try
            {
                var jss = new JavaScriptSerializer();
                d = jss.Deserialize<Dictionary<string, object>>(jsonText);
            }
            catch
            {
                error = "VMess JSON 格式无效 / Invalid VMess JSON";
                return false;
            }
            if (d == null)
            {
                error = "VMess 内容为空 / Empty VMess payload";
                return false;
            }
            string server = DictStr(d, "add");
            int port;
            if (string.IsNullOrEmpty(server) || !TryParsePort(DictStr(d, "port"), out port))
            {
                error = "VMess 地址或端口无效 / Invalid VMess server/port";
                return false;
            }
            string uuid = DictStr(d, "id");
            if (string.IsNullOrEmpty(uuid))
            {
                error = "VMess 缺少 UUID / Missing VMess id";
                return false;
            }
            int alterId = 0;
            int.TryParse(DictStr(d, "aid"), out alterId);
            string cipher = DictStr(d, "scy");
            if (string.IsNullOrEmpty(cipher)) cipher = "auto";
            string ps = DictStr(d, "ps");
            string net = DictStr(d, "net");
            string tls = DictStr(d, "tls");
            string sni = DictStr(d, "sni");
            string host = DictStr(d, "host");
            string path = DictStr(d, "path");
            string fp = DictStr(d, "fp");
            string alpn = DictStr(d, "alpn");

            fallbackName = "VMess-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(ps) ? fallbackName : ps);
            SetScalar(nodeMap, "type", "vmess");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            SetScalar(nodeMap, "uuid", uuid);
            SetInt(nodeMap, "alterId", alterId);
            SetScalar(nodeMap, "cipher", cipher);
            SetBool(nodeMap, "udp", true);

            if (string.Equals(tls, "tls", StringComparison.OrdinalIgnoreCase))
            {
                SetBool(nodeMap, "tls", true);
                if (!string.IsNullOrEmpty(sni)) SetScalar(nodeMap, "servername", sni);
                else if (!string.IsNullOrEmpty(host)) SetScalar(nodeMap, "servername", host);
                if (!string.IsNullOrEmpty(fp)) SetScalar(nodeMap, "client-fingerprint", fp);
                if (!string.IsNullOrEmpty(alpn)) SetStringList(nodeMap, "alpn", alpn.Split(','));
            }

            var qSim = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(host)) qSim["host"] = host;
            if (!string.IsNullOrEmpty(path)) qSim["path"] = path;
            if (string.Equals(net, "grpc", StringComparison.OrdinalIgnoreCase)) qSim["serviceName"] = path;
            ApplyTransportOpts(nodeMap, qSim, net);
            return true;
        }

        private static bool TryParseVless(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "VLESS-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string server;
            int port;
            if (string.IsNullOrEmpty(userInfo) || !TrySplitHostPort(hostPort, out server, out port))
            {
                error = "VLESS 链接格式无效 / Invalid VLESS URI";
                return false;
            }
            string uuid = UrlDecode(userInfo).Trim();
            string security = GetQuery(q, "security", "none").ToLowerInvariant();
            string flow = GetQuery(q, "flow");
            string netType = GetQuery(q, "type", "tcp");

            fallbackName = "VLESS-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "vless");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            SetScalar(nodeMap, "uuid", uuid);
            SetBool(nodeMap, "udp", true);

            ApplyTransportOpts(nodeMap, q, netType);

            if (security == "reality")
            {
                SetBool(nodeMap, "tls", true);
                if (!string.IsNullOrEmpty(flow)) SetScalar(nodeMap, "flow", flow);
                SetScalar(nodeMap, "packet-encoding", GetQuery(q, "packetEncoding", "xudp"));
                ApplyTlsAndAlpn(nodeMap, q, "");
                if (nodeMap.GetValue("client-fingerprint") == null)
                {
                    SetScalar(nodeMap, "client-fingerprint", "chrome");
                }
                string pbk = GetQuery(q, "pbk");
                string sid = GetQuery(q, "sid");
                if (!string.IsNullOrEmpty(pbk))
                {
                    var ro = new YamlMapNode();
                    SetScalar(ro, "public-key", pbk);
                    if (!string.IsNullOrEmpty(sid)) SetScalar(ro, "short-id", sid, true);
                    nodeMap.SetEntry("reality-opts", ro);
                }
            }
            else if (security == "tls")
            {
                SetBool(nodeMap, "tls", true);
                if (!string.IsNullOrEmpty(flow)) SetScalar(nodeMap, "flow", flow);
                string pe = GetQuery(q, "packetEncoding");
                if (!string.IsNullOrEmpty(pe)) SetScalar(nodeMap, "packet-encoding", pe);
                ApplyTlsAndAlpn(nodeMap, q, "");
            }
            else
            {
                SetBool(nodeMap, "tls", false);
            }
            return true;
        }

        private static bool TryParseTrojan(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "Trojan-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string server;
            int port;
            if (string.IsNullOrEmpty(userInfo) || !TrySplitHostPort(hostPort, out server, out port))
            {
                error = "Trojan 链接格式无效 / Invalid Trojan URI";
                return false;
            }
            fallbackName = "Trojan-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "trojan");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            SetScalar(nodeMap, "password", UrlDecode(userInfo), true);
            SetBool(nodeMap, "udp", true);

            string sni = GetQuery(q, "sni", GetQuery(q, "peer"));
            if (!string.IsNullOrEmpty(sni)) SetScalar(nodeMap, "sni", sni);
            string fp = GetQuery(q, "fp", GetQuery(q, "client-fingerprint"));
            if (!string.IsNullOrEmpty(fp)) SetScalar(nodeMap, "client-fingerprint", fp);
            string alpn = GetQuery(q, "alpn");
            if (!string.IsNullOrEmpty(alpn)) SetStringList(nodeMap, "alpn", alpn.Split(','));
            if (ParseBoolFlag(GetQuery(q, "allowInsecure", GetQuery(q, "insecure")), false))
            {
                SetBool(nodeMap, "skip-cert-verify", true);
            }
            string netType = GetQuery(q, "type");
            if (!string.IsNullOrEmpty(netType) && !string.Equals(netType, "tcp", StringComparison.OrdinalIgnoreCase))
            {
                ApplyTransportOpts(nodeMap, q, netType);
            }
            return true;
        }

        private static bool TryParseHysteria2(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "Hy2-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string server;
            int port;
            if (string.IsNullOrEmpty(userInfo) || !TrySplitHostPort(hostPort, out server, out port))
            {
                error = "Hysteria2 链接格式无效 / Invalid Hysteria2 URI";
                return false;
            }
            fallbackName = "Hy2-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "hysteria2");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            SetScalar(nodeMap, "password", UrlDecode(userInfo), true);
            SetBool(nodeMap, "udp", true);

            string mport = GetQuery(q, "mport");
            if (!string.IsNullOrEmpty(mport)) SetScalar(nodeMap, "ports", mport);
            string sni = GetQuery(q, "sni", GetQuery(q, "peer"));
            if (!string.IsNullOrEmpty(sni)) SetScalar(nodeMap, "sni", sni);
            if (ParseBoolFlag(GetQuery(q, "insecure", GetQuery(q, "allowInsecure")), false))
            {
                SetBool(nodeMap, "skip-cert-verify", true);
            }
            string obfs = GetQuery(q, "obfs");
            if (!string.IsNullOrEmpty(obfs) && !string.Equals(obfs, "none", StringComparison.OrdinalIgnoreCase))
            {
                SetScalar(nodeMap, "obfs", obfs);
                string obfsPwd = GetQuery(q, "obfs-password");
                if (!string.IsNullOrEmpty(obfsPwd)) SetScalar(nodeMap, "obfs-password", obfsPwd, true);
            }
            string pin = GetQuery(q, "pinSHA256");
            if (!string.IsNullOrEmpty(pin)) SetScalar(nodeMap, "fingerprint", pin);
            string alpn = GetQuery(q, "alpn");
            if (!string.IsNullOrEmpty(alpn)) SetStringList(nodeMap, "alpn", alpn.Split(','));
            return true;
        }

        private static bool TryParseHysteria1(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "Hysteria-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string server;
            int port;
            if (!TrySplitHostPort(hostPort, out server, out port))
            {
                error = "Hysteria 链接格式无效 / Invalid Hysteria URI";
                return false;
            }
            fallbackName = "Hysteria-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "hysteria");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);

            string auth = GetQuery(q, "auth", UrlDecode(userInfo));
            if (!string.IsNullOrEmpty(auth)) SetScalar(nodeMap, "auth-str", auth, true);
            string obfs = GetQuery(q, "obfsParam", GetQuery(q, "obfs"));
            if (!string.IsNullOrEmpty(obfs)) SetScalar(nodeMap, "obfs", obfs);
            string protocol = GetQuery(q, "protocol");
            if (!string.IsNullOrEmpty(protocol)) SetScalar(nodeMap, "protocol", protocol);
            string up = GetQuery(q, "upmbps");
            if (!string.IsNullOrEmpty(up)) SetScalar(nodeMap, "up", up.EndsWith("Mbps", StringComparison.OrdinalIgnoreCase) ? up : (up + " Mbps"));
            string down = GetQuery(q, "downmbps");
            if (!string.IsNullOrEmpty(down)) SetScalar(nodeMap, "down", down.EndsWith("Mbps", StringComparison.OrdinalIgnoreCase) ? down : (down + " Mbps"));
            string sni = GetQuery(q, "peer", GetQuery(q, "sni"));
            if (!string.IsNullOrEmpty(sni)) SetScalar(nodeMap, "sni", sni);
            if (ParseBoolFlag(GetQuery(q, "insecure"), false)) SetBool(nodeMap, "skip-cert-verify", true);
            string alpn = GetQuery(q, "alpn");
            if (!string.IsNullOrEmpty(alpn)) SetStringList(nodeMap, "alpn", alpn.Split(','));
            SetBool(nodeMap, "udp", true);
            return true;
        }

        private static bool TryParseTuic(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "TUIC-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string server;
            int port;
            if (string.IsNullOrEmpty(userInfo) || !TrySplitHostPort(hostPort, out server, out port))
            {
                error = "TUIC 链接格式无效 / Invalid TUIC URI";
                return false;
            }
            string decoded = UrlDecode(userInfo);
            int colon = decoded.IndexOf(':');
            if (colon <= 0)
            {
                error = "TUIC 链接缺少 uuid:password / Missing TUIC uuid:password";
                return false;
            }
            string uuid = decoded.Substring(0, colon).Trim();
            string pwd = decoded.Substring(colon + 1);

            fallbackName = "TUIC-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "tuic");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            SetScalar(nodeMap, "uuid", uuid);
            SetScalar(nodeMap, "password", pwd, true);
            SetBool(nodeMap, "udp", true);

            string sni = GetQuery(q, "sni");
            if (!string.IsNullOrEmpty(sni)) SetScalar(nodeMap, "sni", sni);
            string alpn = GetQuery(q, "alpn");
            if (!string.IsNullOrEmpty(alpn)) SetStringList(nodeMap, "alpn", alpn.Split(','));
            string cc = GetQuery(q, "congestion_control", GetQuery(q, "congestion-controller"));
            if (!string.IsNullOrEmpty(cc)) SetScalar(nodeMap, "congestion-controller", cc);
            string urm = GetQuery(q, "udp_relay_mode", GetQuery(q, "udp-relay-mode"));
            if (!string.IsNullOrEmpty(urm)) SetScalar(nodeMap, "udp-relay-mode", urm);
            if (ParseBoolFlag(GetQuery(q, "allow_insecure", GetQuery(q, "insecure")), false))
            {
                SetBool(nodeMap, "skip-cert-verify", true);
            }
            if (ParseBoolFlag(GetQuery(q, "disable_sni"), false))
            {
                SetBool(nodeMap, "disable-sni", true);
            }
            return true;
        }

        private static bool TryParseAnyTls(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "AnyTLS-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string server;
            int port;
            if (string.IsNullOrEmpty(userInfo) || !TrySplitHostPort(hostPort, out server, out port))
            {
                error = "AnyTLS 链接格式无效 / Invalid AnyTLS URI";
                return false;
            }
            fallbackName = "AnyTLS-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "anytls");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            SetScalar(nodeMap, "password", UrlDecode(userInfo), true);
            SetBool(nodeMap, "udp", true);

            string sni = GetQuery(q, "sni", GetQuery(q, "peer"));
            if (!string.IsNullOrEmpty(sni)) SetScalar(nodeMap, "sni", sni);
            string fp = GetQuery(q, "fp", GetQuery(q, "client-fingerprint"));
            if (!string.IsNullOrEmpty(fp)) SetScalar(nodeMap, "client-fingerprint", fp);
            string alpn = GetQuery(q, "alpn");
            if (!string.IsNullOrEmpty(alpn)) SetStringList(nodeMap, "alpn", alpn.Split(','));
            if (ParseBoolFlag(GetQuery(q, "insecure", GetQuery(q, "allowInsecure")), false))
            {
                SetBool(nodeMap, "skip-cert-verify", true);
            }
            return true;
        }

        private static bool TryParseSocks(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "SOCKS5-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string server;
            int port;
            if (!TrySplitHostPort(hostPort, out server, out port))
            {
                error = "SOCKS5 链接地址或端口无效 / Invalid SOCKS5 host:port";
                return false;
            }

            string user = "";
            string pass = "";
            if (!string.IsNullOrEmpty(userInfo))
            {
                string decodedUser = UrlDecode(userInfo);
                int colon = decodedUser.IndexOf(':');
                if (colon < 0)
                {
                    string b64 = DecodeUrlSafeBase64(decodedUser);
                    if (!string.IsNullOrEmpty(b64) && b64.IndexOf(':') >= 0)
                    {
                        decodedUser = b64;
                        colon = decodedUser.IndexOf(':');
                    }
                }
                if (colon >= 0)
                {
                    user = decodedUser.Substring(0, colon);
                    pass = decodedUser.Substring(colon + 1);
                }
                else
                {
                    user = decodedUser;
                }
            }

            fallbackName = "SOCKS5-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "socks5");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            if (!string.IsNullOrEmpty(user)) SetScalar(nodeMap, "username", user, true);
            if (!string.IsNullOrEmpty(pass)) SetScalar(nodeMap, "password", pass, true);
            if (ParseBoolFlag(GetQuery(q, "tls"), false)) SetBool(nodeMap, "tls", true);
            if (ParseBoolFlag(GetQuery(q, "skip-cert-verify", GetQuery(q, "insecure")), false)) SetBool(nodeMap, "skip-cert-verify", true);
            SetBool(nodeMap, "udp", true);
            return true;
        }

        private static bool TryParseHttp(string line, bool isHttps, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = isHttps ? "HTTPS-Node" : "HTTP-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string server;
            int port;
            if (!TrySplitHostPort(hostPort, out server, out port))
            {
                error = "HTTP 链接地址或端口无效 / Invalid HTTP host:port";
                return false;
            }

            string user = "";
            string pass = "";
            if (!string.IsNullOrEmpty(userInfo))
            {
                string decodedUser = UrlDecode(userInfo);
                int colon = decodedUser.IndexOf(':');
                if (colon >= 0)
                {
                    user = decodedUser.Substring(0, colon);
                    pass = decodedUser.Substring(colon + 1);
                }
                else
                {
                    user = decodedUser;
                }
            }

            fallbackName = (isHttps ? "HTTPS-" : "HTTP-") + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "http");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            if (!string.IsNullOrEmpty(user)) SetScalar(nodeMap, "username", user, true);
            if (!string.IsNullOrEmpty(pass)) SetScalar(nodeMap, "password", pass, true);
            if (isHttps || ParseBoolFlag(GetQuery(q, "tls"), false)) SetBool(nodeMap, "tls", true);
            if (ParseBoolFlag(GetQuery(q, "skip-cert-verify", GetQuery(q, "insecure")), false)) SetBool(nodeMap, "skip-cert-verify", true);
            SetBool(nodeMap, "udp", false);
            return true;
        }

        private static bool TryParseWireGuard(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "WG-Node";
            error = "";

            string userInfo, hostPort, fragment;
            Dictionary<string, string> q;
            SplitUriBody(line, out userInfo, out hostPort, out q, out fragment);

            string server;
            int port;
            if (string.IsNullOrEmpty(userInfo) || !TrySplitHostPort(hostPort, out server, out port))
            {
                error = "WireGuard 链接格式无效 / Invalid WireGuard URI";
                return false;
            }
            fallbackName = "WG-" + server + ":" + port;
            nodeMap = new YamlMapNode();
            SetScalar(nodeMap, "name", string.IsNullOrEmpty(fragment) ? fallbackName : fragment);
            SetScalar(nodeMap, "type", "wireguard");
            SetScalar(nodeMap, "server", server);
            SetInt(nodeMap, "port", port);
            SetScalar(nodeMap, "private-key", UrlDecode(userInfo));

            string pubKey = GetQuery(q, "publickey", GetQuery(q, "public-key"));
            if (!string.IsNullOrEmpty(pubKey)) SetScalar(nodeMap, "public-key", pubKey);

            string addrRaw = GetQuery(q, "address", GetQuery(q, "ip"));
            if (!string.IsNullOrEmpty(addrRaw))
            {
                string[] addrs = addrRaw.Split(',');
                for (int i = 0; i < addrs.Length; i++)
                {
                    string a = addrs[i].Trim();
                    int slash = a.IndexOf('/');
                    if (slash > 0) a = a.Substring(0, slash);
                    if (a.Contains(":")) SetScalar(nodeMap, "ipv6", a);
                    else if (!string.IsNullOrEmpty(a)) SetScalar(nodeMap, "ip", a);
                }
            }
            int mtu;
            if (int.TryParse(GetQuery(q, "mtu"), out mtu) && mtu >= 576) SetInt(nodeMap, "mtu", mtu);
            string reserved = GetQuery(q, "reserved");
            if (!string.IsNullOrEmpty(reserved))
            {
                string[] rParts = reserved.Split(',');
                var rSeq = new YamlSeqNode();
                for (int i = 0; i < rParts.Length; i++)
                {
                    int rv;
                    if (int.TryParse(rParts[i].Trim(), out rv))
                    {
                        rSeq.Items.Add(new YamlScalarNode(rv.ToString(CultureInfo.InvariantCulture), YamlQuoteStyle.None, false));
                    }
                }
                if (rSeq.Items.Count > 0) nodeMap.SetEntry("reserved", rSeq);
            }
            SetBool(nodeMap, "udp", true);
            return true;
        }

        private static bool TryParseRawSocksLine(string line, out YamlMapNode nodeMap, out string fallbackName, out string error)
        {
            nodeMap = null;
            fallbackName = "SOCKS5-Node";
            error = "无法识别的节点格式 / Unrecognized node format";

            string body = line;
            string name = "";
            int hash = body.IndexOf('#');
            if (hash >= 0)
            {
                name = UrlDecode(body.Substring(hash + 1)).Trim();
                body = body.Substring(0, hash).Trim();
            }

            // Format: user:pass@host:port
            int at = body.LastIndexOf('@');
            if (at > 0)
            {
                string cred = body.Substring(0, at);
                string hp = body.Substring(at + 1);
                string server;
                int port;
                if (TrySplitHostPort(hp, out server, out port))
                {
                    int colon = cred.IndexOf(':');
                    string user = (colon >= 0) ? cred.Substring(0, colon) : cred;
                    string pass = (colon >= 0) ? cred.Substring(colon + 1) : "";
                    fallbackName = "SOCKS5-" + server + ":" + port;
                    nodeMap = new YamlMapNode();
                    SetScalar(nodeMap, "name", string.IsNullOrEmpty(name) ? fallbackName : name);
                    SetScalar(nodeMap, "type", "socks5");
                    SetScalar(nodeMap, "server", server);
                    SetInt(nodeMap, "port", port);
                    if (!string.IsNullOrEmpty(user)) SetScalar(nodeMap, "username", user, true);
                    if (!string.IsNullOrEmpty(pass)) SetScalar(nodeMap, "password", pass, true);
                    SetBool(nodeMap, "udp", true);
                    error = "";
                    return true;
                }
            }

            // Format: host:port:user:pass
            string[] parts = body.Split(':');
            if (parts.Length >= 4)
            {
                string server = parts[0].Trim();
                int port;
                if (!string.IsNullOrEmpty(server) && TryParsePort(parts[1], out port))
                {
                    string user = parts[2];
                    string pass = string.Join(":", parts, 3, parts.Length - 3);
                    fallbackName = "SOCKS5-" + server + ":" + port;
                    nodeMap = new YamlMapNode();
                    SetScalar(nodeMap, "name", string.IsNullOrEmpty(name) ? fallbackName : name);
                    SetScalar(nodeMap, "type", "socks5");
                    SetScalar(nodeMap, "server", server);
                    SetInt(nodeMap, "port", port);
                    if (!string.IsNullOrEmpty(user)) SetScalar(nodeMap, "username", user, true);
                    if (!string.IsNullOrEmpty(pass)) SetScalar(nodeMap, "password", pass, true);
                    SetBool(nodeMap, "udp", true);
                    error = "";
                    return true;
                }
            }
            return false;
        }
    }
}
