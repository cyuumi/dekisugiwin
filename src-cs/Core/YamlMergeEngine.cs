using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace dekisugiwin.Core
{
    public class YamlParseException : Exception
    {
        public int LineNumber { get; private set; }

        public YamlParseException(int lineNumber, string message)
            : base(lineNumber > 0 ? ("Line " + lineNumber + ": " + message) : message)
        {
            LineNumber = lineNumber;
        }
    }

    public sealed class OverridePortsModel
    {
        public string MixedPort { get; set; }
        public string RedirPort { get; set; }
        public string TProxyPort { get; set; }
        public string ExternalController { get; set; }
        public bool HasSecretOverride { get; set; }
        public string Secret { get; set; }

        public OverridePortsModel()
        {
            MixedPort = "";
            RedirPort = "";
            TProxyPort = "";
            ExternalController = "";
            HasSecretOverride = false;
            Secret = "";
        }
    }

    public enum YamlQuoteStyle
    {
        None = 0,
        Single = 1,
        Double = 2
    }

    public abstract class YamlNode
    {
        public abstract YamlNode Clone();
    }

    public sealed class YamlScalarNode : YamlNode
    {
        public string Value { get; set; }
        public YamlQuoteStyle QuoteStyle { get; set; }
        public bool IsExplicitNull { get; set; }

        public YamlScalarNode(string value, YamlQuoteStyle quoteStyle = YamlQuoteStyle.None, bool isExplicitNull = false)
        {
            Value = value ?? "";
            QuoteStyle = quoteStyle;
            IsExplicitNull = isExplicitNull;
        }

        public override YamlNode Clone()
        {
            return new YamlScalarNode(Value, QuoteStyle, IsExplicitNull);
        }
    }

    public sealed class YamlMapEntry
    {
        public string Key { get; set; }
        public bool KeyWasQuoted { get; set; }
        public YamlQuoteStyle KeyQuoteStyle { get; set; }
        public YamlNode Value { get; set; }

        public YamlMapEntry(string key, YamlNode value, bool keyWasQuoted = false, YamlQuoteStyle keyQuoteStyle = YamlQuoteStyle.None)
        {
            Key = key ?? "";
            Value = value;
            KeyWasQuoted = keyWasQuoted;
            KeyQuoteStyle = keyQuoteStyle;
        }

        public YamlMapEntry Clone()
        {
            return new YamlMapEntry(Key, Value != null ? Value.Clone() : null, KeyWasQuoted, KeyQuoteStyle);
        }
    }

    public sealed class YamlMapNode : YamlNode
    {
        public List<YamlMapEntry> Entries { get; private set; }

        public YamlMapNode()
        {
            Entries = new List<YamlMapEntry>();
        }

        public int IndexOfKey(string key)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].Key, key, StringComparison.Ordinal))
                {
                    return i;
                }
            }
            return -1;
        }

        public YamlNode GetValue(string key)
        {
            int idx = IndexOfKey(key);
            return idx >= 0 ? Entries[idx].Value : null;
        }

        public void SetEntry(string key, YamlNode value, bool keyWasQuoted = false, YamlQuoteStyle keyQuoteStyle = YamlQuoteStyle.None)
        {
            int idx = IndexOfKey(key);
            if (idx >= 0)
            {
                Entries[idx].Value = value;
                if (keyWasQuoted)
                {
                    Entries[idx].KeyWasQuoted = true;
                    Entries[idx].KeyQuoteStyle = keyQuoteStyle;
                }
            }
            else
            {
                Entries.Add(new YamlMapEntry(key, value, keyWasQuoted, keyQuoteStyle));
            }
        }

        public bool RemoveKey(string key)
        {
            int idx = IndexOfKey(key);
            if (idx >= 0)
            {
                Entries.RemoveAt(idx);
                return true;
            }
            return false;
        }

        public override YamlNode Clone()
        {
            var copy = new YamlMapNode();
            for (int i = 0; i < Entries.Count; i++)
            {
                copy.Entries.Add(Entries[i].Clone());
            }
            return copy;
        }
    }

    public sealed class YamlSeqNode : YamlNode
    {
        public List<YamlNode> Items { get; private set; }

        public YamlSeqNode()
        {
            Items = new List<YamlNode>();
        }

        public override YamlNode Clone()
        {
            var copy = new YamlSeqNode();
            for (int i = 0; i < Items.Count; i++)
            {
                copy.Items.Add(Items[i] != null ? Items[i].Clone() : null);
            }
            return copy;
        }
    }

    public sealed class YamlTopLevelBlock
    {
        public string Key { get; set; }
        public bool KeyWasQuoted { get; set; }
        public YamlQuoteStyle KeyQuoteStyle { get; set; }
        public string RawText { get; set; }
        public int StartLine { get; set; }
        public bool IsTriviaOnly { get; set; }

        public YamlTopLevelBlock()
        {
            Key = "";
            RawText = "";
        }
    }

    public static class YamlMergeEngine
    {
        private enum OverrideOp
        {
            DefaultMerge = 0,
            Replace = 1,
            Prepend = 2,
            Append = 3
        }

        private sealed class LineInfo
        {
            public int Number;
            public string Raw;
            public int Indent;
            public string Trimmed;
            public bool IsBlankOrComment;
        }

        private static readonly string[] PortKeys = new string[]
        {
            "mixed-port", "redir-port", "tproxy-port", "external-controller", "secret"
        };

        public static string StripBom(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text[0] == '\uFEFF') return text.Substring(1);
            return text;
        }

        public static string DetectLineEnding(string text)
        {
            if (string.IsNullOrEmpty(text)) return "\n";
            return text.Contains("\r\n") ? "\r\n" : "\n";
        }

        private static string NormalizeToLf(string text)
        {
            return StripBom(text).Replace("\r\n", "\n").Replace("\r", "\n");
        }

        private static void CheckNoTabIndent(string rawLine, int lineNumber)
        {
            for (int i = 0; i < rawLine.Length; i++)
            {
                char c = rawLine[i];
                if (c == ' ') continue;
                if (c == '\t')
                {
                    throw new YamlParseException(lineNumber, "Tab character is not allowed for YAML indentation (use spaces).");
                }
                break;
            }
        }

        private static int CountLeadingSpaces(string rawLine)
        {
            int n = 0;
            while (n < rawLine.Length && rawLine[n] == ' ') n++;
            return n;
        }

        private static bool IsBlankOrCommentLine(string rawLine)
        {
            int i = 0;
            while (i < rawLine.Length && (rawLine[i] == ' ' || rawLine[i] == '\t')) i++;
            return i >= rawLine.Length || rawLine[i] == '#';
        }

        private static void ParseKeyModifier(string key, bool keyWasQuoted, out string baseKey, out OverrideOp op)
        {
            baseKey = key ?? "";
            op = OverrideOp.DefaultMerge;
            if (keyWasQuoted || baseKey.Length <= 1) return;

            if (baseKey.EndsWith("!", StringComparison.Ordinal))
            {
                baseKey = baseKey.Substring(0, baseKey.Length - 1);
                op = OverrideOp.Replace;
            }
            else if (baseKey.StartsWith("+", StringComparison.Ordinal))
            {
                baseKey = baseKey.Substring(1);
                op = OverrideOp.Prepend;
            }
            else if (baseKey.EndsWith("+", StringComparison.Ordinal))
            {
                baseKey = baseKey.Substring(0, baseKey.Length - 1);
                op = OverrideOp.Append;
            }
        }

        public static List<YamlTopLevelBlock> SplitTopLevelBlocks(string yaml)
        {
            var blocks = new List<YamlTopLevelBlock>();
            if (string.IsNullOrEmpty(yaml)) return blocks;

            string text = StripBom(yaml);
            var rawLines = new List<string>();
            int pos = 0;
            while (pos < text.Length)
            {
                int nlIdx = text.IndexOf('\n', pos);
                if (nlIdx < 0)
                {
                    rawLines.Add(text.Substring(pos));
                    break;
                }
                rawLines.Add(text.Substring(pos, nlIdx - pos + 1));
                pos = nlIdx + 1;
            }

            YamlTopLevelBlock current = null;
            StringBuilder currentBuf = null;

            for (int i = 0; i < rawLines.Count; i++)
            {
                string line = rawLines[i];
                string noNl = line.TrimEnd('\r', '\n');
                int lineNo = i + 1;

                bool isBlankOrComment = IsBlankOrCommentLine(noNl);
                bool startsTopKey = false;
                string key = "";
                bool keyQuoted = false;
                YamlQuoteStyle keyQuoteStyle = YamlQuoteStyle.None;

                if (!isBlankOrComment && noNl.Length > 0 && noNl[0] != ' ' && noNl[0] != '\t' && noNl[0] != '-')
                {
                    string rest;
                    if (TrySplitMappingLine(noNl, lineNo, out key, out keyQuoted, out keyQuoteStyle, out rest))
                    {
                        startsTopKey = true;
                    }
                    else if (noNl == "---" || noNl == "...")
                    {
                        startsTopKey = false;
                    }
                }

                if (startsTopKey)
                {
                    if (current != null)
                    {
                        current.RawText = currentBuf.ToString();
                        blocks.Add(current);
                    }
                    current = new YamlTopLevelBlock
                    {
                        Key = key,
                        KeyWasQuoted = keyQuoted,
                        KeyQuoteStyle = keyQuoteStyle,
                        StartLine = lineNo,
                        IsTriviaOnly = false
                    };
                    currentBuf = new StringBuilder();
                    currentBuf.Append(line);
                }
                else
                {
                    if (current == null)
                    {
                        current = new YamlTopLevelBlock
                        {
                            Key = "",
                            StartLine = lineNo,
                            IsTriviaOnly = true
                        };
                        currentBuf = new StringBuilder();
                    }
                    currentBuf.Append(line);
                }
            }

            if (current != null)
            {
                current.RawText = currentBuf.ToString();
                blocks.Add(current);
            }

            return blocks;
        }

        private static string StripInlineComment(string s, int lineNumber)
        {
            if (string.IsNullOrEmpty(s)) return "";
            bool inSingle = false;
            bool inDouble = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (inSingle)
                {
                    if (c == '\'')
                    {
                        if (i + 1 < s.Length && s[i + 1] == '\'') i++;
                        else inSingle = false;
                    }
                }
                else if (inDouble)
                {
                    if (c == '\\' && i + 1 < s.Length) i++;
                    else if (c == '"') inDouble = false;
                }
                else
                {
                    if (c == '\'') inSingle = true;
                    else if (c == '"') inDouble = true;
                    else if (c == '#' && (i == 0 || s[i - 1] == ' ' || s[i - 1] == '\t'))
                    {
                        return s.Substring(0, i).TrimEnd();
                    }
                }
            }
            if (inSingle) throw new YamlParseException(lineNumber, "Unclosed single-quoted string.");
            if (inDouble) throw new YamlParseException(lineNumber, "Unclosed double-quoted string.");
            return s.TrimEnd();
        }

        private static string ParseQuotedString(string s, int startIdx, int lineNumber, out int endIdx, out YamlQuoteStyle style)
        {
            char quote = s[startIdx];
            style = (quote == '"') ? YamlQuoteStyle.Double : YamlQuoteStyle.Single;
            var sb = new StringBuilder();
            bool closed = false;
            int i = startIdx + 1;
            while (i < s.Length)
            {
                char c = s[i];
                if (quote == '"')
                {
                    if (c == '\\' && i + 1 < s.Length)
                    {
                        char next = s[i + 1];
                        if (next == 'n') sb.Append('\n');
                        else if (next == 'r') sb.Append('\r');
                        else if (next == 't') sb.Append('\t');
                        else if (next == '0') sb.Append('\0');
                        else if (next == 'u' && i + 5 < s.Length)
                        {
                            string hex = s.Substring(i + 2, 4);
                            int code;
                            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            {
                                sb.Append((char)code);
                                i += 4;
                            }
                            else
                            {
                                sb.Append('u');
                            }
                        }
                        else sb.Append(next);
                        i += 2;
                        continue;
                    }
                    if (c == '"')
                    {
                        closed = true;
                        i++;
                        break;
                    }
                    sb.Append(c);
                    i++;
                }
                else
                {
                    if (c == '\'')
                    {
                        if (i + 1 < s.Length && s[i + 1] == '\'')
                        {
                            sb.Append('\'');
                            i += 2;
                            continue;
                        }
                        closed = true;
                        i++;
                        break;
                    }
                    sb.Append(c);
                    i++;
                }
            }
            if (!closed)
            {
                throw new YamlParseException(lineNumber, quote == '"' ? "Unclosed double-quoted string." : "Unclosed single-quoted string.");
            }
            endIdx = i;
            return sb.ToString();
        }

        private static bool TrySplitMappingLine(
            string trimmed,
            int lineNumber,
            out string key,
            out bool keyWasQuoted,
            out YamlQuoteStyle keyQuoteStyle,
            out string valuePart)
        {
            key = "";
            keyWasQuoted = false;
            keyQuoteStyle = YamlQuoteStyle.None;
            valuePart = "";

            if (string.IsNullOrEmpty(trimmed) || trimmed[0] == '#') return false;
            if (trimmed[0] == '[' || trimmed[0] == '{') return false;

            if (trimmed[0] == '"' || trimmed[0] == '\'')
            {
                int afterQuote;
                string parsedKey = ParseQuotedString(trimmed, 0, lineNumber, out afterQuote, out keyQuoteStyle);
                int j = afterQuote;
                while (j < trimmed.Length && (trimmed[j] == ' ' || trimmed[j] == '\t')) j++;
                if (j >= trimmed.Length || trimmed[j] != ':') return false;
                if (j + 1 < trimmed.Length && trimmed[j + 1] != ' ' && trimmed[j + 1] != '\t' && trimmed[j + 1] != '#')
                {
                    return false;
                }
                key = parsedKey;
                keyWasQuoted = true;
                valuePart = (j + 1 < trimmed.Length) ? trimmed.Substring(j + 1).Trim() : "";
                return true;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed == "-") return false;

            bool inSingle = false;
            bool inDouble = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (inSingle)
                {
                    if (c == '\'')
                    {
                        if (i + 1 < trimmed.Length && trimmed[i + 1] == '\'') i++;
                        else inSingle = false;
                    }
                }
                else if (inDouble)
                {
                    if (c == '\\' && i + 1 < trimmed.Length) i++;
                    else if (c == '"') inDouble = false;
                }
                else
                {
                    if (c == '\'') inSingle = true;
                    else if (c == '"') inDouble = true;
                    else if (c == '#' && (i == 0 || trimmed[i - 1] == ' ' || trimmed[i - 1] == '\t')) return false;
                    else if (c == ':' && (i + 1 == trimmed.Length || trimmed[i + 1] == ' ' || trimmed[i + 1] == '\t' || trimmed[i + 1] == '#'))
                    {
                        if (i == 0) return false;
                        key = trimmed.Substring(0, i).TrimEnd();
                        keyWasQuoted = false;
                        keyQuoteStyle = YamlQuoteStyle.None;
                        valuePart = (i + 1 < trimmed.Length) ? trimmed.Substring(i + 1).Trim() : "";
                        return true;
                    }
                }
            }
            return false;
        }

        private static List<LineInfo> TokenizeLines(string yaml)
        {
            string normalized = NormalizeToLf(yaml);
            var list = new List<LineInfo>();
            if (string.IsNullOrEmpty(normalized)) return list;

            string[] parts = normalized.Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                string raw = parts[i];
                int lineNo = i + 1;
                if (IsBlankOrCommentLine(raw))
                {
                    list.Add(new LineInfo { Number = lineNo, Raw = raw, Indent = 0, Trimmed = "", IsBlankOrComment = true });
                    continue;
                }
                CheckNoTabIndent(raw, lineNo);
                int indent = CountLeadingSpaces(raw);
                string trimmed = raw.Substring(indent).TrimEnd();
                if (indent == 0 && (trimmed == "---" || trimmed == "..."))
                {
                    list.Add(new LineInfo { Number = lineNo, Raw = raw, Indent = 0, Trimmed = "", IsBlankOrComment = true });
                    continue;
                }
                list.Add(new LineInfo { Number = lineNo, Raw = raw, Indent = indent, Trimmed = trimmed, IsBlankOrComment = false });
            }
            return list;
        }

        public static bool HasEffectiveOverrideContent(string overrideYaml)
        {
            if (string.IsNullOrEmpty(overrideYaml)) return false;
            string normalized = NormalizeToLf(overrideYaml);
            string[] lines = normalized.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (!IsBlankOrCommentLine(lines[i])) return true;
            }
            return false;
        }

        public static YamlNode ParseFragment(string yaml)
        {
            List<LineInfo> lines = TokenizeLines(yaml);
            int idx = 0;
            SkipTrivia(lines, ref idx);
            if (idx >= lines.Count) return new YamlMapNode();
            YamlNode node = ParseNodeAt(lines, ref idx, lines[idx].Indent);
            SkipTrivia(lines, ref idx);
            if (idx < lines.Count)
            {
                throw new YamlParseException(lines[idx].Number, "Unexpected indentation or trailing content: " + lines[idx].Trimmed);
            }
            return node;
        }

        public static YamlMapNode ParseTopLevelMap(string yaml)
        {
            if (!HasEffectiveOverrideContent(yaml)) return new YamlMapNode();
            YamlNode node = ParseFragment(yaml);
            var map = node as YamlMapNode;
            if (map == null)
            {
                throw new YamlParseException(1, "Top-level YAML must be a mapping (key: value).");
            }
            return map;
        }

        private static void SkipTrivia(List<LineInfo> lines, ref int idx)
        {
            while (idx < lines.Count && lines[idx].IsBlankOrComment) idx++;
        }

        private static YamlNode ParseNodeAt(List<LineInfo> lines, ref int idx, int expectedIndent)
        {
            SkipTrivia(lines, ref idx);
            if (idx >= lines.Count) return new YamlScalarNode("", YamlQuoteStyle.None, true);

            LineInfo cur = lines[idx];
            if (cur.Trimmed == "-" || cur.Trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                return ParseSequence(lines, ref idx, cur.Indent);
            }

            string k, v;
            bool kq;
            YamlQuoteStyle kqs;
            if (TrySplitMappingLine(cur.Trimmed, cur.Number, out k, out kq, out kqs, out v))
            {
                return ParseMapping(lines, ref idx, cur.Indent);
            }

            idx++;
            return ParseInlineValue(vOrRaw: cur.Trimmed, lineNumber: cur.Number);
        }

        private static YamlMapNode ParseMapping(List<LineInfo> lines, ref int idx, int baseIndent)
        {
            var map = new YamlMapNode();
            while (idx < lines.Count)
            {
                SkipTrivia(lines, ref idx);
                if (idx >= lines.Count) break;
                LineInfo line = lines[idx];
                if (line.Indent < baseIndent) break;
                if (line.Indent > baseIndent)
                {
                    throw new YamlParseException(line.Number, "Unexpected indentation.");
                }

                string key, rest;
                bool keyQuoted;
                YamlQuoteStyle keyQuoteStyle;
                if (!TrySplitMappingLine(line.Trimmed, line.Number, out key, out keyQuoted, out keyQuoteStyle, out rest))
                {
                    throw new YamlParseException(line.Number, "Expected mapping entry 'key: value', got: " + line.Trimmed);
                }

                idx++;
                string stripped = StripInlineComment(rest, line.Number).Trim();
                YamlNode valNode;

                if (stripped == "|" || stripped == ">" || stripped == "|-" || stripped == ">-" || stripped == "|+" || stripped == ">+")
                {
                    valNode = ParseBlockScalar(lines, ref idx, baseIndent, stripped[0] == '|', stripped.EndsWith("-"));
                }
                else if (string.IsNullOrEmpty(stripped))
                {
                    int peek = idx;
                    SkipTrivia(lines, ref peek);
                    if (peek < lines.Count && (lines[peek].Indent > baseIndent ||
                        (lines[peek].Indent == baseIndent && (lines[peek].Trimmed == "-" || lines[peek].Trimmed.StartsWith("- ", StringComparison.Ordinal)))))
                    {
                        idx = peek;
                        valNode = ParseNodeAt(lines, ref idx, lines[peek].Indent);
                    }
                    else
                    {
                        valNode = new YamlScalarNode("", YamlQuoteStyle.None, true);
                    }
                }
                else
                {
                    if ((stripped.StartsWith("[", StringComparison.Ordinal) || stripped.StartsWith("{", StringComparison.Ordinal)) &&
                        !IsBalancedFlowCollection(stripped))
                    {
                        string combined = stripped;
                        int startLine = line.Number;
                        while (!IsBalancedFlowCollection(combined))
                        {
                            if (idx >= lines.Count)
                            {
                                throw new YamlParseException(startLine, "Unclosed flow collection.");
                            }
                            LineInfo nextLine = lines[idx++];
                            if (!nextLine.IsBlankOrComment)
                            {
                                combined += " " + StripInlineComment(nextLine.Trimmed, nextLine.Number).Trim();
                            }
                        }
                        valNode = ParseInlineValue(combined, startLine);
                    }
                    else
                    {
                        valNode = ParseInlineValue(stripped, line.Number);
                    }
                }

                map.Entries.Add(new YamlMapEntry(key, valNode, keyQuoted, keyQuoteStyle));
            }
            return map;
        }

        private static YamlSeqNode ParseSequence(List<LineInfo> lines, ref int idx, int baseIndent)
        {
            var seq = new YamlSeqNode();
            while (idx < lines.Count)
            {
                SkipTrivia(lines, ref idx);
                if (idx >= lines.Count) break;
                LineInfo line = lines[idx];
                if (line.Indent < baseIndent) break;
                if (line.Indent > baseIndent)
                {
                    throw new YamlParseException(line.Number, "Unexpected indentation inside sequence.");
                }
                if (line.Trimmed != "-" && !line.Trimmed.StartsWith("- ", StringComparison.Ordinal))
                {
                    break;
                }

                string itemPart = (line.Trimmed.Length > 1) ? line.Trimmed.Substring(1).TrimStart(' ') : "";
                int itemContentIndent = line.Indent + 2;
                idx++;

                string stripped = StripInlineComment(itemPart, line.Number).Trim();
                if (string.IsNullOrEmpty(stripped))
                {
                    int peek = idx;
                    SkipTrivia(lines, ref peek);
                    if (peek < lines.Count && lines[peek].Indent > baseIndent)
                    {
                        idx = peek;
                        seq.Items.Add(ParseNodeAt(lines, ref idx, lines[peek].Indent));
                    }
                    else
                    {
                        seq.Items.Add(new YamlScalarNode("", YamlQuoteStyle.None, true));
                    }
                    continue;
                }

                string mKey, mRest;
                bool mKeyQuoted;
                YamlQuoteStyle mKeyQuoteStyle;
                if (TrySplitMappingLine(stripped, line.Number, out mKey, out mKeyQuoted, out mKeyQuoteStyle, out mRest))
                {
                    var itemMap = new YamlMapNode();
                    string mStripped = StripInlineComment(mRest, line.Number).Trim();
                    YamlNode firstVal;
                    if (string.IsNullOrEmpty(mStripped))
                    {
                        int peek = idx;
                        SkipTrivia(lines, ref peek);
                        if (peek < lines.Count && lines[peek].Indent > itemContentIndent)
                        {
                            idx = peek;
                            firstVal = ParseNodeAt(lines, ref idx, lines[peek].Indent);
                        }
                        else
                        {
                            firstVal = new YamlScalarNode("", YamlQuoteStyle.None, true);
                        }
                    }
                    else
                    {
                        firstVal = ParseInlineValue(mStripped, line.Number);
                    }
                    itemMap.Entries.Add(new YamlMapEntry(mKey, firstVal, mKeyQuoted, mKeyQuoteStyle));

                    int nextPeek = idx;
                    SkipTrivia(lines, ref nextPeek);
                    if (nextPeek < lines.Count && lines[nextPeek].Indent >= itemContentIndent)
                    {
                        int subIndent = lines[nextPeek].Indent;
                        if (subIndent == itemContentIndent)
                        {
                            idx = nextPeek;
                            YamlMapNode extra = ParseMapping(lines, ref idx, subIndent);
                            for (int ei = 0; ei < extra.Entries.Count; ei++)
                            {
                                itemMap.Entries.Add(extra.Entries[ei]);
                            }
                        }
                    }
                    seq.Items.Add(itemMap);
                }
                else
                {
                    seq.Items.Add(ParseInlineValue(stripped, line.Number));
                }
            }
            return seq;
        }

        private static YamlScalarNode ParseBlockScalar(List<LineInfo> lines, ref int idx, int parentIndent, bool literal, bool stripChomp)
        {
            int contentIndent = -1;
            var collected = new List<string>();
            while (idx < lines.Count)
            {
                LineInfo line = lines[idx];
                if (line.IsBlankOrComment && string.IsNullOrEmpty(line.Raw.Trim()))
                {
                    collected.Add("");
                    idx++;
                    continue;
                }
                if (line.Indent <= parentIndent && !string.IsNullOrEmpty(line.Raw.Trim()))
                {
                    break;
                }
                if (contentIndent < 0) contentIndent = line.Indent;
                string piece = (line.Raw.Length >= contentIndent) ? line.Raw.Substring(contentIndent) : line.Raw.TrimStart(' ');
                collected.Add(piece);
                idx++;
            }
            while (stripChomp && collected.Count > 0 && collected[collected.Count - 1] == "")
            {
                collected.RemoveAt(collected.Count - 1);
            }
            string joined = string.Join(literal ? "\n" : " ", collected.ToArray());
            return new YamlScalarNode(joined, YamlQuoteStyle.Double, false);
        }

        private static bool IsBalancedFlowCollection(string text)
        {
            int depth = 0;
            bool inSingle = false;
            bool inDouble = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inSingle)
                {
                    if (c == '\'')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\'') i++;
                        else inSingle = false;
                    }
                }
                else if (inDouble)
                {
                    if (c == '\\' && i + 1 < text.Length) i++;
                    else if (c == '"') inDouble = false;
                }
                else
                {
                    if (c == '\'') inSingle = true;
                    else if (c == '"') inDouble = true;
                    else if (c == '[' || c == '{') depth++;
                    else if (c == ']' || c == '}')
                    {
                        depth--;
                        if (depth < 0) return false;
                    }
                }
            }
            return !inSingle && !inDouble && depth == 0;
        }

        private static YamlNode ParseInlineValue(string vOrRaw, int lineNumber)
        {
            string s = (vOrRaw ?? "").Trim();
            if (s.Length == 0) return new YamlScalarNode("", YamlQuoteStyle.None, true);
            if (s == "~" || string.Equals(s, "null", StringComparison.OrdinalIgnoreCase))
            {
                return new YamlScalarNode(s, YamlQuoteStyle.None, true);
            }
            if (s[0] == '[')
            {
                return ParseFlowSequence(s, lineNumber);
            }
            if (s[0] == '{')
            {
                return ParseFlowMapping(s, lineNumber);
            }
            if (s[0] == '"' || s[0] == '\'')
            {
                int endIdx;
                YamlQuoteStyle style;
                string val = ParseQuotedString(s, 0, lineNumber, out endIdx, out style);
                string tail = StripInlineComment(s.Substring(endIdx), lineNumber).Trim();
                if (!string.IsNullOrEmpty(tail))
                {
                    throw new YamlParseException(lineNumber, "Unexpected trailing characters after quoted scalar: " + tail);
                }
                return new YamlScalarNode(val, style, false);
            }
            return new YamlScalarNode(s, YamlQuoteStyle.None, false);
        }

        private static List<string> SplitFlowElements(string inner, int lineNumber)
        {
            var items = new List<string>();
            if (string.IsNullOrWhiteSpace(inner)) return items;

            int depth = 0;
            bool inSingle = false;
            bool inDouble = false;
            int start = 0;

            for (int i = 0; i < inner.Length; i++)
            {
                char c = inner[i];
                if (inSingle)
                {
                    if (c == '\'')
                    {
                        if (i + 1 < inner.Length && inner[i + 1] == '\'') i++;
                        else inSingle = false;
                    }
                }
                else if (inDouble)
                {
                    if (c == '\\' && i + 1 < inner.Length) i++;
                    else if (c == '"') inDouble = false;
                }
                else
                {
                    if (c == '\'') inSingle = true;
                    else if (c == '"') inDouble = true;
                    else if (c == '[' || c == '{') depth++;
                    else if (c == ']' || c == '}')
                    {
                        depth--;
                        if (depth < 0) throw new YamlParseException(lineNumber, "Mismatched closing bracket in flow collection.");
                    }
                    else if (c == ',' && depth == 0)
                    {
                        string part = inner.Substring(start, i - start).Trim();
                        if (!string.IsNullOrEmpty(part)) items.Add(part);
                        start = i + 1;
                    }
                }
            }
            if (inSingle) throw new YamlParseException(lineNumber, "Unclosed single-quoted string in flow collection.");
            if (inDouble) throw new YamlParseException(lineNumber, "Unclosed double-quoted string in flow collection.");
            if (depth != 0) throw new YamlParseException(lineNumber, "Unclosed flow collection.");

            string last = inner.Substring(start).Trim();
            if (!string.IsNullOrEmpty(last)) items.Add(last);
            return items;
        }

        private static YamlSeqNode ParseFlowSequence(string s, int lineNumber)
        {
            if (s.Length < 2 || s[s.Length - 1] != ']')
            {
                throw new YamlParseException(lineNumber, "Unclosed flow sequence '['.");
            }
            string inner = s.Substring(1, s.Length - 2);
            List<string> parts = SplitFlowElements(inner, lineNumber);
            var seq = new YamlSeqNode();
            for (int i = 0; i < parts.Count; i++)
            {
                seq.Items.Add(ParseInlineValue(parts[i], lineNumber));
            }
            return seq;
        }

        private static YamlMapNode ParseFlowMapping(string s, int lineNumber)
        {
            if (s.Length < 2 || s[s.Length - 1] != '}')
            {
                throw new YamlParseException(lineNumber, "Unclosed flow mapping '{'.");
            }
            string inner = s.Substring(1, s.Length - 2);
            List<string> parts = SplitFlowElements(inner, lineNumber);
            var map = new YamlMapNode();
            for (int i = 0; i < parts.Count; i++)
            {
                string key, rest;
                bool keyQuoted;
                YamlQuoteStyle keyQuoteStyle;
                if (!TrySplitMappingLine(parts[i], lineNumber, out key, out keyQuoted, out keyQuoteStyle, out rest))
                {
                    throw new YamlParseException(lineNumber, "Invalid flow mapping entry: " + parts[i]);
                }
                map.Entries.Add(new YamlMapEntry(key, ParseInlineValue(rest, lineNumber), keyQuoted, keyQuoteStyle));
            }
            return map;
        }

        private static string EscapeDoubleQuoted(string val)
        {
            return (val ?? "")
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }

        private static bool NeedsQuotingForScalar(string val)
        {
            if (val.Length == 0) return true;
            if (val[0] == ' ' || val[0] == '\t' || val[val.Length - 1] == ' ' || val[val.Length - 1] == '\t') return true;
            if (val.IndexOf('\n') >= 0 || val.IndexOf('\r') >= 0) return true;
            char first = val[0];
            if (first == '!' || first == '&' || first == '*' || first == '?' || first == '[' || first == ']' ||
                first == '{' || first == '}' || first == ',' || first == '#' || first == '|' || first == '>' ||
                first == '\'' || first == '"' || first == '%' || first == '@' || first == '`')
            {
                return true;
            }
            if ((first == '-' || first == '+' || first == ':') && (val.Length == 1 || val[1] == ' ' || val[1] == '\t' || val[1] == '.'))
            {
                return true;
            }
            if (val.Contains(": ") || val.EndsWith(":", StringComparison.Ordinal)) return true;
            if (val.Contains(" #") || val.Contains("\t#")) return true;
            return false;
        }

        private static bool NeedsQuotingForKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return true;
            if (key.IndexOf(',') >= 0 || key.IndexOf(':') >= 0) return true;
            char first = key[0];
            if (first == '+' || first == '!' || first == '*' || first == '&' || first == '@' ||
                first == '#' || first == '?' || first == '-' || first == '[' || first == ']' ||
                first == '{' || first == '}' || first == '\'' || first == '"' || first == '%' ||
                first == '|' || first == '>')
            {
                return true;
            }
            if (key.EndsWith("!", StringComparison.Ordinal) || key.EndsWith("+", StringComparison.Ordinal)) return true;
            return key.Contains(" ") || key.Contains("\t");
        }

        private static string FormatScalar(YamlScalarNode node)
        {
            if (node == null) return "null";
            if (node.IsExplicitNull) return string.IsNullOrEmpty(node.Value) ? "" : node.Value;
            if (node.QuoteStyle == YamlQuoteStyle.Double)
            {
                return "\"" + EscapeDoubleQuoted(node.Value) + "\"";
            }
            if (node.QuoteStyle == YamlQuoteStyle.Single)
            {
                if (node.Value.IndexOf('\n') < 0 && node.Value.IndexOf('\r') < 0)
                {
                    return "'" + node.Value.Replace("'", "''") + "'";
                }
                return "\"" + EscapeDoubleQuoted(node.Value) + "\"";
            }
            if (NeedsQuotingForScalar(node.Value))
            {
                return "\"" + EscapeDoubleQuoted(node.Value) + "\"";
            }
            return node.Value;
        }

        private static string FormatKey(string key, bool keyWasQuoted, YamlQuoteStyle style)
        {
            if (keyWasQuoted || NeedsQuotingForKey(key))
            {
                if (style == YamlQuoteStyle.Single && key.IndexOf('\n') < 0 && key.IndexOf('\r') < 0)
                {
                    return "'" + key.Replace("'", "''") + "'";
                }
                return "\"" + EscapeDoubleQuoted(key) + "\"";
            }
            return key;
        }

        public static string SerializeNode(YamlNode node, string newline = "\n")
        {
            var sb = new StringBuilder();
            WriteNode(sb, node, 0, newline);
            return sb.ToString();
        }

        public static string SerializeNodeAsBlockYaml(YamlNode node, string newline = "\n")
        {
            return SerializeNode(node, newline);
        }

        public static string SerializeEntry(string key, bool keyWasQuoted, YamlQuoteStyle keyQuoteStyle, YamlNode value, string newline = "\n")
        {
            var sb = new StringBuilder();
            WriteMapEntry(sb, key, keyWasQuoted, keyQuoteStyle, value, 0, newline);
            return sb.ToString();
        }

        private static void WriteIndent(StringBuilder sb, int spaces)
        {
            for (int i = 0; i < spaces; i++) sb.Append(' ');
        }

        private static void WriteNode(StringBuilder sb, YamlNode node, int indent, string nl)
        {
            var scalar = node as YamlScalarNode;
            if (scalar != null)
            {
                WriteIndent(sb, indent);
                sb.Append(FormatScalar(scalar));
                sb.Append(nl);
                return;
            }
            var map = node as YamlMapNode;
            if (map != null)
            {
                if (map.Entries.Count == 0)
                {
                    WriteIndent(sb, indent);
                    sb.Append("{}");
                    sb.Append(nl);
                    return;
                }
                for (int i = 0; i < map.Entries.Count; i++)
                {
                    YamlMapEntry e = map.Entries[i];
                    WriteMapEntry(sb, e.Key, e.KeyWasQuoted, e.KeyQuoteStyle, e.Value, indent, nl);
                }
                return;
            }
            var seq = node as YamlSeqNode;
            if (seq != null)
            {
                if (seq.Items.Count == 0)
                {
                    WriteIndent(sb, indent);
                    sb.Append("[]");
                    sb.Append(nl);
                    return;
                }
                for (int i = 0; i < seq.Items.Count; i++)
                {
                    WriteSeqItem(sb, seq.Items[i], indent, nl);
                }
            }
        }

        private static void WriteMapEntry(StringBuilder sb, string key, bool keyWasQuoted, YamlQuoteStyle keyQuoteStyle, YamlNode value, int indent, string nl)
        {
            WriteIndent(sb, indent);
            sb.Append(FormatKey(key, keyWasQuoted, keyQuoteStyle));
            sb.Append(':');

            var scalar = value as YamlScalarNode;
            if (scalar != null)
            {
                string f = FormatScalar(scalar);
                if (!string.IsNullOrEmpty(f))
                {
                    sb.Append(' ');
                    sb.Append(f);
                }
                sb.Append(nl);
                return;
            }
            var map = value as YamlMapNode;
            if (map != null)
            {
                if (map.Entries.Count == 0)
                {
                    sb.Append(" {}");
                    sb.Append(nl);
                }
                else
                {
                    sb.Append(nl);
                    WriteNode(sb, map, indent + 2, nl);
                }
                return;
            }
            var seq = value as YamlSeqNode;
            if (seq != null)
            {
                if (seq.Items.Count == 0)
                {
                    sb.Append(" []");
                    sb.Append(nl);
                }
                else
                {
                    sb.Append(nl);
                    WriteNode(sb, seq, indent + 2, nl);
                }
                return;
            }
            sb.Append(nl);
        }

        private static void WriteSeqItem(StringBuilder sb, YamlNode item, int indent, string nl)
        {
            WriteIndent(sb, indent);
            var scalar = item as YamlScalarNode;
            if (scalar != null)
            {
                string f = FormatScalar(scalar);
                sb.Append(string.IsNullOrEmpty(f) ? "-" : ("- " + f));
                sb.Append(nl);
                return;
            }
            var map = item as YamlMapNode;
            if (map != null && map.Entries.Count > 0)
            {
                YamlMapEntry first = map.Entries[0];
                sb.Append("- ");
                var firstBuf = new StringBuilder();
                WriteMapEntry(firstBuf, first.Key, first.KeyWasQuoted, first.KeyQuoteStyle, first.Value, 0, nl);
                string firstText = firstBuf.ToString();
                string[] lines = firstText.Split(new string[] { nl }, StringSplitOptions.None);
                sb.Append(lines[0]);
                sb.Append(nl);
                for (int li = 1; li < lines.Length; li++)
                {
                    if (li == lines.Length - 1 && lines[li].Length == 0) continue;
                    WriteIndent(sb, indent + 2);
                    sb.Append(lines[li]);
                    sb.Append(nl);
                }
                for (int ei = 1; ei < map.Entries.Count; ei++)
                {
                    YamlMapEntry e = map.Entries[ei];
                    WriteMapEntry(sb, e.Key, e.KeyWasQuoted, e.KeyQuoteStyle, e.Value, indent + 2, nl);
                }
                return;
            }
            sb.Append("-");
            sb.Append(nl);
            WriteNode(sb, item, indent + 2, nl);
        }

        private static YamlNode ApplyOverrideOperation(YamlNode existing, YamlNode incoming, OverrideOp op)
        {
            if (incoming == null) return existing;

            if (op == OverrideOp.Replace)
            {
                return incoming.Clone();
            }

            if (op == OverrideOp.Prepend)
            {
                var incSeq = incoming as YamlSeqNode;
                if (incSeq == null) return incoming.Clone();
                var result = new YamlSeqNode();
                for (int i = 0; i < incSeq.Items.Count; i++)
                {
                    result.Items.Add(incSeq.Items[i].Clone());
                }
                var exSeq = existing as YamlSeqNode;
                if (exSeq != null)
                {
                    for (int i = 0; i < exSeq.Items.Count; i++)
                    {
                        result.Items.Add(exSeq.Items[i].Clone());
                    }
                }
                return result;
            }

            if (op == OverrideOp.Append)
            {
                var incSeq = incoming as YamlSeqNode;
                if (incSeq == null) return incoming.Clone();
                var result = new YamlSeqNode();
                var exSeq = existing as YamlSeqNode;
                if (exSeq != null)
                {
                    for (int i = 0; i < exSeq.Items.Count; i++)
                    {
                        result.Items.Add(exSeq.Items[i].Clone());
                    }
                }
                for (int i = 0; i < incSeq.Items.Count; i++)
                {
                    result.Items.Add(incSeq.Items[i].Clone());
                }
                return result;
            }

            var exMap = existing as YamlMapNode;
            var incMap = incoming as YamlMapNode;
            if (exMap != null && incMap != null)
            {
                return MergeMapNodes(exMap, incMap);
            }
            return incoming.Clone();
        }

        private static YamlMapNode MergeMapNodes(YamlMapNode baseMap, YamlMapNode overrideMap)
        {
            var result = (YamlMapNode)baseMap.Clone();
            for (int i = 0; i < overrideMap.Entries.Count; i++)
            {
                YamlMapEntry ovEntry = overrideMap.Entries[i];
                string baseKey;
                OverrideOp op;
                ParseKeyModifier(ovEntry.Key, ovEntry.KeyWasQuoted, out baseKey, out op);

                int existingIdx = result.IndexOfKey(baseKey);
                YamlNode existingVal = existingIdx >= 0 ? result.Entries[existingIdx].Value : null;
                YamlNode merged = ApplyOverrideOperation(existingVal, ovEntry.Value, op);
                if (existingIdx >= 0)
                {
                    result.Entries[existingIdx].Value = merged;
                    if (ovEntry.KeyWasQuoted)
                    {
                        result.Entries[existingIdx].KeyWasQuoted = true;
                        result.Entries[existingIdx].KeyQuoteStyle = ovEntry.KeyQuoteStyle;
                    }
                }
                else
                {
                    result.Entries.Add(new YamlMapEntry(baseKey, merged, ovEntry.KeyWasQuoted, ovEntry.KeyQuoteStyle));
                }
            }
            return result;
        }

        private static bool IsMatchRuleNode(YamlNode node)
        {
            var scalar = node as YamlScalarNode;
            if (scalar == null || string.IsNullOrEmpty(scalar.Value)) return false;
            string s = scalar.Value.Trim();
            return s.StartsWith("MATCH,", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "MATCH", StringComparison.OrdinalIgnoreCase);
        }

        private static YamlSeqNode ApplyRulesAppendBeforeMatch(YamlSeqNode existing, YamlSeqNode incoming)
        {
            var result = new YamlSeqNode();
            int matchIdx = -1;
            if (existing != null)
            {
                for (int i = existing.Items.Count - 1; i >= 0; i--)
                {
                    if (IsMatchRuleNode(existing.Items[i]))
                    {
                        matchIdx = i;
                        break;
                    }
                }
            }

            if (existing == null || matchIdx < 0)
            {
                if (existing != null)
                {
                    for (int i = 0; i < existing.Items.Count; i++)
                    {
                        result.Items.Add(existing.Items[i].Clone());
                    }
                }
                for (int i = 0; i < incoming.Items.Count; i++)
                {
                    result.Items.Add(incoming.Items[i].Clone());
                }
                return result;
            }

            for (int i = 0; i < matchIdx; i++)
            {
                result.Items.Add(existing.Items[i].Clone());
            }
            for (int i = 0; i < incoming.Items.Count; i++)
            {
                result.Items.Add(incoming.Items[i].Clone());
            }
            for (int i = matchIdx; i < existing.Items.Count; i++)
            {
                result.Items.Add(existing.Items[i].Clone());
            }
            return result;
        }

        private static YamlNode ApplyRulesOverrideOperation(YamlNode existing, YamlNode incoming, OverrideOp op)
        {
            if (incoming == null) return existing;
            if (op == OverrideOp.Append)
            {
                var incSeq = incoming as YamlSeqNode;
                if (incSeq != null)
                {
                    return ApplyRulesAppendBeforeMatch(existing as YamlSeqNode, incSeq);
                }
            }
            return ApplyOverrideOperation(existing, incoming, op);
        }

        public static string ExtractTopLevelBlockRaw(string baseYaml, string keyName)
        {
            if (string.IsNullOrEmpty(baseYaml) || string.IsNullOrEmpty(keyName)) return "";
            List<YamlTopLevelBlock> blocks = SplitTopLevelBlocks(baseYaml);
            for (int i = 0; i < blocks.Count; i++)
            {
                YamlTopLevelBlock b = blocks[i];
                if (!b.IsTriviaOnly && !b.KeyWasQuoted && string.Equals(b.Key, keyName, StringComparison.Ordinal))
                {
                    return b.RawText.TrimEnd('\r', '\n');
                }
            }
            return "";
        }

        public static bool AreYamlBlocksEquivalent(string a, string b)
        {
            string na = NormalizeToLf(a ?? "").Trim('\n');
            string nb = NormalizeToLf(b ?? "").Trim('\n');
            return string.Equals(na, nb, StringComparison.Ordinal);
        }

        public static void ValidateOverridePart(string partName, string content)
        {
            string part = (partName ?? "").Trim().ToLowerInvariant();
            if (!HasEffectiveOverrideContent(content)) return;

            YamlMapNode map = ParseTopLevelMap(content);
            if (part == "ports")
            {
                var portSet = new HashSet<string>(PortKeys, StringComparer.Ordinal);
                for (int i = 0; i < map.Entries.Count; i++)
                {
                    YamlMapEntry e = map.Entries[i];
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(e.Key, e.KeyWasQuoted, out baseKey, out op);
                    if (e.KeyWasQuoted || !portSet.Contains(baseKey))
                    {
                        throw new YamlParseException(
                            1,
                            "ports.yaml 仅允许端口与控制接口字段（mixed-port / redir-port / tproxy-port / external-controller / secret）。\n" +
                            "Only port and controller keys are allowed in ports.yaml.");
                    }
                }
                return;
            }

            if (part == "dns" || part == "sniffer" || part == "hosts")
            {
                for (int i = 0; i < map.Entries.Count; i++)
                {
                    YamlMapEntry e = map.Entries[i];
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(e.Key, e.KeyWasQuoted, out baseKey, out op);
                    if (e.KeyWasQuoted || !string.Equals(baseKey, part, StringComparison.Ordinal))
                    {
                        throw new YamlParseException(
                            1,
                            "此编辑器仅允许整块覆写 '" + part + ":'。\n" +
                            "Only the '" + part + ":' block is allowed in this editor.");
                    }
                    if (op == OverrideOp.Prepend || op == OverrideOp.Append)
                    {
                        throw new YamlParseException(
                            1,
                            "'" + part + "' 块采用整块直接覆盖，不支持 +" + part + " 或 " + part + "+ 修饰符。\n" +
                            "The '" + part + "' block uses whole-block replacement and does not accept '+' modifiers.");
                    }
                }
                return;
            }

            if (part == "rules")
            {
                for (int i = 0; i < map.Entries.Count; i++)
                {
                    YamlMapEntry e = map.Entries[i];
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(e.Key, e.KeyWasQuoted, out baseKey, out op);
                    if (e.KeyWasQuoted || !string.Equals(baseKey, "rules", StringComparison.Ordinal))
                    {
                        throw new YamlParseException(
                            1,
                            "此编辑器仅允许修改 'rules'（支持 +rules:、rules+:、rules:）。\n" +
                            "Only 'rules' entries (+rules:, rules+:, rules:) are allowed in this editor.");
                    }
                }
                return;
            }

            if (part == "nodes")
            {
                for (int i = 0; i < map.Entries.Count; i++)
                {
                    YamlMapEntry e = map.Entries[i];
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(e.Key, e.KeyWasQuoted, out baseKey, out op);
                    if (e.KeyWasQuoted || !string.Equals(baseKey, "proxies", StringComparison.Ordinal))
                    {
                        throw new YamlParseException(
                            1,
                            "nodes.yaml 仅允许包含 'proxies:' 节点列表。\n" +
                            "Only 'proxies:' sequence is allowed in nodes.yaml.");
                    }
                    var seq = e.Value as YamlSeqNode;
                    if (seq == null)
                    {
                        throw new YamlParseException(1, "'proxies:' must be a YAML sequence.");
                    }
                    for (int j = 0; j < seq.Items.Count; j++)
                    {
                        var nodeMap = seq.Items[j] as YamlMapNode;
                        if (nodeMap == null)
                        {
                            throw new YamlParseException(1, "Each item in 'proxies:' must be a YAML mapping.");
                        }
                        var nSc = nodeMap.GetValue("name") as YamlScalarNode;
                        var tSc = nodeMap.GetValue("type") as YamlScalarNode;
                        if (nSc == null || string.IsNullOrWhiteSpace(nSc.Value) || tSc == null || string.IsNullOrWhiteSpace(tSc.Value))
                        {
                            throw new YamlParseException(1, "Every custom node must define non-empty 'name' and 'type'.");
                        }
                    }
                }
                return;
            }

            throw new ArgumentException("Unknown override part: " + partName, "partName");
        }

        private static string StripTopLevelBangFromBlock(string rawBlock, string keyName, string nl)
        {
            string normalized = NormalizeToLf(rawBlock ?? "").TrimEnd('\n');
            string[] lines = normalized.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (IsBlankOrCommentLine(lines[i])) continue;
                string pattern = "^" + Regex.Escape(keyName) + @"!([ \t]*:.*)$";
                Match m = Regex.Match(lines[i], pattern);
                if (m.Success)
                {
                    lines[i] = keyName + m.Groups[1].Value;
                }
                break;
            }
            return string.Join(nl, lines) + nl;
        }

        private static string GetMapScalarValue(YamlMapNode map, string key)
        {
            if (map == null) return "";
            var sc = map.GetValue(key) as YamlScalarNode;
            if (sc == null || sc.IsExplicitNull) return "";
            return (sc.Value ?? "").Trim();
        }

        private static string FormatSequenceItemName(string name)
        {
            var sc = new YamlScalarNode(name ?? "", YamlQuoteStyle.None, false);
            return FormatScalar(sc);
        }

        private static string InjectNodesIntoProxyGroupsAnchorBlock(string rawBlock, List<string> nodeNames, string nl)
        {
            if (string.IsNullOrEmpty(rawBlock) || nodeNames == null || nodeNames.Count == 0) return rawBlock;
            string normalized = NormalizeToLf(rawBlock);
            bool trailingNl = normalized.EndsWith("\n", StringComparison.Ordinal);
            if (trailingNl) normalized = normalized.Substring(0, normalized.Length - 1);
            var lines = new List<string>(normalized.Split('\n'));

            int proxiesLineIdx = -1;
            int proxiesIndent = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = lines[i].TrimStart(' ');
                int indent = lines[i].Length - trimmed.Length;
                if (trimmed.StartsWith("proxies:", StringComparison.Ordinal) && indent > 0)
                {
                    proxiesLineIdx = i;
                    proxiesIndent = indent;
                    break;
                }
            }
            if (proxiesLineIdx < 0) return rawBlock;

            int listEnd = proxiesLineIdx + 1;
            int itemIndent = proxiesIndent + 2;
            var existingItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int insertIdx = -1;

            for (int i = proxiesLineIdx + 1; i < lines.Count; i++)
            {
                string raw = lines[i];
                if (IsBlankOrCommentLine(raw))
                {
                    listEnd = i + 1;
                    continue;
                }
                int indent = CountLeadingSpaces(raw);
                string trimmed = raw.Substring(indent).Trim();
                if (indent <= proxiesIndent) break;
                if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                {
                    itemIndent = indent;
                    string itemName = trimmed.Substring(2).Trim().Trim('"', '\'');
                    existingItems.Add(itemName);
                    if (string.Equals(itemName, "Main Proxy", StringComparison.OrdinalIgnoreCase))
                    {
                        insertIdx = i + 1;
                    }
                    listEnd = i + 1;
                }
                else
                {
                    break;
                }
            }

            if (insertIdx < 0) insertIdx = listEnd;
            string pad = new string(' ', itemIndent);
            int addedOffset = 0;
            for (int i = 0; i < nodeNames.Count; i++)
            {
                string nm = nodeNames[i];
                if (existingItems.Contains(nm)) continue;
                lines.Insert(insertIdx + addedOffset, pad + "- " + FormatSequenceItemName(nm));
                existingItems.Add(nm);
                addedOffset++;
            }

            string res = string.Join(nl, lines.ToArray());
            return trailingNl ? (res + nl) : res;
        }

        private static string InjectNodesAndRelayIntoProxyGroupsBlock(string rawBlock, List<string> nodeNames, List<string> directNodeNames, bool needChainRelay, string nl)
        {
            if (string.IsNullOrEmpty(rawBlock)) return rawBlock;
            string normalized = NormalizeToLf(rawBlock);
            bool trailingNl = normalized.EndsWith("\n", StringComparison.Ordinal);
            if (trailingNl) normalized = normalized.Substring(0, normalized.Length - 1);
            var lines = new List<string>(normalized.Split('\n'));

            // Scan top-level groups to detect Main Proxy, existing Chain-Relay, and visible groups
            var visibleGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasChainRelay = false;
            int chainRelayStart = -1;
            int chainRelayEnd = -1;
            int groupIndent = 2;
            int mainGroupStart = -1;
            int mainGroupEnd = -1;
            string curGroupName = "";
            bool curHidden = false;
            int curStart = -1;

            for (int i = 1; i < lines.Count; i++)
            {
                string raw = lines[i];
                if (IsBlankOrCommentLine(raw)) continue;
                int indent = CountLeadingSpaces(raw);
                string trimmed = raw.Substring(indent).Trim();

                if (Regex.IsMatch(trimmed, @"^-\s*name\s*:"))
                {
                    if (!string.IsNullOrEmpty(curGroupName))
                    {
                        if (!curHidden) visibleGroups.Add(curGroupName);
                        if (string.Equals(curGroupName, "Main Proxy", StringComparison.OrdinalIgnoreCase))
                        {
                            mainGroupStart = curStart;
                            mainGroupEnd = i;
                        }
                        if (string.Equals(curGroupName, "Chain-Relay", StringComparison.OrdinalIgnoreCase))
                        {
                            chainRelayStart = curStart;
                            chainRelayEnd = i;
                        }
                    }
                    groupIndent = indent;
                    curStart = i;
                    curHidden = false;
                    Match m = Regex.Match(trimmed, @"^-\s*name\s*:\s*(.+)$");
                    curGroupName = m.Success ? m.Groups[1].Value.Trim().Trim('"', '\'') : "";
                    if (string.Equals(curGroupName, "Chain-Relay", StringComparison.OrdinalIgnoreCase))
                    {
                        hasChainRelay = true;
                    }
                }
                else if (!string.IsNullOrEmpty(curGroupName) && indent > groupIndent)
                {
                    if (Regex.IsMatch(trimmed, @"^hidden\s*:\s*true\b", RegexOptions.IgnoreCase))
                    {
                        curHidden = true;
                    }
                }
            }
            if (!string.IsNullOrEmpty(curGroupName))
            {
                if (!curHidden) visibleGroups.Add(curGroupName);
                if (string.Equals(curGroupName, "Main Proxy", StringComparison.OrdinalIgnoreCase))
                {
                    mainGroupStart = curStart;
                    mainGroupEnd = lines.Count;
                }
                if (string.Equals(curGroupName, "Chain-Relay", StringComparison.OrdinalIgnoreCase))
                {
                    chainRelayStart = curStart;
                    chainRelayEnd = lines.Count;
                }
            }

            // 1. Insert custom node names into Main Proxy group's proxies: list (before 🌐 Direct)
            int insertedIntoMain = 0;
            if (mainGroupStart >= 0 && nodeNames != null && nodeNames.Count > 0)
            {
                int pxHeaderIdx = -1;
                int pxIndent = -1;
                for (int i = mainGroupStart + 1; i < mainGroupEnd; i++)
                {
                    string raw = lines[i];
                    if (IsBlankOrCommentLine(raw)) continue;
                    int indent = CountLeadingSpaces(raw);
                    string trimmed = raw.Substring(indent).Trim();
                    if (indent > groupIndent && trimmed.StartsWith("proxies:", StringComparison.Ordinal))
                    {
                        pxHeaderIdx = i;
                        pxIndent = indent;
                        break;
                    }
                }

                if (pxHeaderIdx >= 0)
                {
                    int itemIndent = pxIndent + 2;
                    int directIdx = -1;
                    int listEnd = pxHeaderIdx + 1;
                    var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    for (int i = pxHeaderIdx + 1; i < mainGroupEnd; i++)
                    {
                        string raw = lines[i];
                        if (IsBlankOrCommentLine(raw))
                        {
                            listEnd = i + 1;
                            continue;
                        }
                        int indent = CountLeadingSpaces(raw);
                        string trimmed = raw.Substring(indent).Trim();
                        if (indent < pxIndent || (indent == pxIndent && !trimmed.StartsWith("- ", StringComparison.Ordinal))) break;
                        if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                        {
                            itemIndent = indent;
                            string itemVal = trimmed.Substring(2).Trim().Trim('"', '\'');
                            existing.Add(itemVal);
                            if (string.Equals(itemVal, "🌐 Direct", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(itemVal, "DIRECT", StringComparison.OrdinalIgnoreCase))
                            {
                                directIdx = i;
                            }
                            listEnd = i + 1;
                        }
                        else if (trimmed.StartsWith("#", StringComparison.Ordinal))
                        {
                            listEnd = i + 1;
                        }
                        else
                        {
                            break;
                        }
                    }

                    int insertAt = (directIdx >= 0) ? directIdx : listEnd;
                    string pad = new string(' ', itemIndent);
                    for (int i = 0; i < nodeNames.Count; i++)
                    {
                        string nm = nodeNames[i];
                        if (existing.Contains(nm)) continue;
                        lines.Insert(insertAt + insertedIntoMain, pad + "- " + FormatSequenceItemName(nm));
                        existing.Add(nm);
                        insertedIntoMain++;
                    }
                }
            }

            // 2. Dynamically insert, sync entries, or remove Chain-Relay group strictly based on needChainRelay
            if (!needChainRelay && hasChainRelay && chainRelayStart >= 0 && chainRelayEnd > chainRelayStart)
            {
                int removeStart = chainRelayStart;
                if (mainGroupStart >= 0 && chainRelayStart > mainGroupStart)
                {
                    removeStart += insertedIntoMain;
                }
                int removeCount = chainRelayEnd - chainRelayStart;
                if (removeStart >= 0 && removeStart + removeCount <= lines.Count)
                {
                    lines.RemoveRange(removeStart, removeCount);
                }
            }
            else if (needChainRelay && hasChainRelay && chainRelayStart >= 0 && chainRelayEnd > chainRelayStart && directNodeNames != null && directNodeNames.Count > 0)
            {
                int crShift = (mainGroupStart >= 0 && chainRelayStart > mainGroupStart) ? insertedIntoMain : 0;
                int crStart = chainRelayStart + crShift;
                int crEnd = chainRelayEnd + crShift;
                int crPxIdx = -1;
                int crPxIndent = -1;
                for (int i = crStart + 1; i < crEnd && i < lines.Count; i++)
                {
                    string raw = lines[i];
                    if (IsBlankOrCommentLine(raw)) continue;
                    int indent = CountLeadingSpaces(raw);
                    string trimmed = raw.Substring(indent).Trim();
                    if (indent > groupIndent && trimmed.StartsWith("proxies:", StringComparison.Ordinal))
                    {
                        crPxIdx = i;
                        crPxIndent = indent;
                        break;
                    }
                }
                if (crPxIdx >= 0)
                {
                    int relayItemIndent = crPxIndent + 2;
                    int relayDirectIdx = -1;
                    int relayListEnd = crPxIdx + 1;
                    var existingRelay = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    for (int i = crPxIdx + 1; i < crEnd && i < lines.Count; i++)
                    {
                        string raw = lines[i];
                        if (IsBlankOrCommentLine(raw))
                        {
                            relayListEnd = i + 1;
                            continue;
                        }
                        int indent = CountLeadingSpaces(raw);
                        string trimmed = raw.Substring(indent).Trim();
                        if (indent < crPxIndent || (indent == crPxIndent && !trimmed.StartsWith("- ", StringComparison.Ordinal))) break;
                        if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                        {
                            relayItemIndent = indent;
                            string itemVal = trimmed.Substring(2).Trim().Trim('"', '\'');
                            existingRelay.Add(itemVal);
                            if (string.Equals(itemVal, "🌐 Direct", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(itemVal, "DIRECT", StringComparison.OrdinalIgnoreCase))
                            {
                                relayDirectIdx = i;
                            }
                            relayListEnd = i + 1;
                        }
                        else if (trimmed.StartsWith("#", StringComparison.Ordinal))
                        {
                            relayListEnd = i + 1;
                        }
                        else
                        {
                            break;
                        }
                    }

                    int relayInsertAt = (relayDirectIdx >= 0) ? relayDirectIdx : relayListEnd;
                    int insertedIntoRelay = 0;
                    string relayPad = new string(' ', relayItemIndent);
                    for (int i = 0; i < directNodeNames.Count; i++)
                    {
                        string dn = directNodeNames[i];
                        if (string.IsNullOrWhiteSpace(dn) || existingRelay.Contains(dn)) continue;
                        lines.Insert(relayInsertAt + insertedIntoRelay, relayPad + "- " + FormatSequenceItemName(dn));
                        existingRelay.Add(dn);
                        insertedIntoRelay++;
                    }
                }
            }
            else if (needChainRelay && !hasChainRelay)
            {
                string[] candidates = new string[]
                {
                    "Main-HK", "Back-HK", "Extra-HK",
                    "Main-JP", "Back-JP", "Extra-JP",
                    "Main-SG", "Back-SG", "Extra-SG",
                    "Main-US", "Back-US", "Extra-US",
                    "Main-TW", "Back-TW", "Extra-TW",
                    "Main-KR", "Back-KR", "Extra-KR",
                    "Main-Others", "Back-Others", "Extra-Others",
                    "Auto", "HK", "JP", "SG", "US", "TW", "KR", "Others"
                };
                var relayProxies = new List<string>();
                var relaySeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (visibleGroups.Contains(candidates[i]) && relaySeen.Add(candidates[i]))
                    {
                        relayProxies.Add(candidates[i]);
                    }
                }
                if (directNodeNames != null)
                {
                    for (int i = 0; i < directNodeNames.Count; i++)
                    {
                        string dn = directNodeNames[i];
                        if (!string.IsNullOrWhiteSpace(dn) && relaySeen.Add(dn))
                        {
                            relayProxies.Add(dn);
                        }
                    }
                }
                string fallbackDirect = visibleGroups.Contains("🌐 Direct") ? "🌐 Direct" : "DIRECT";
                if (relaySeen.Add(fallbackDirect))
                {
                    relayProxies.Add(fallbackDirect);
                }

                string gPad = new string(' ', groupIndent);
                string fPad = new string(' ', groupIndent + 2);
                string iPad = new string(' ', groupIndent + 4);
                var relayLines = new List<string>();
                relayLines.Add(gPad + "- name: Chain-Relay");
                relayLines.Add(fPad + "icon: \"https://api.iconify.design/mdi/transit-connection-variant.svg?color=%2310B981\"");
                relayLines.Add(fPad + "type: select");
                relayLines.Add(fPad + "proxies:");
                for (int i = 0; i < relayProxies.Count; i++)
                {
                    relayLines.Add(iPad + "- " + FormatSequenceItemName(relayProxies[i]));
                }

                int insertGroupAt = (mainGroupEnd >= 0) ? (mainGroupEnd + insertedIntoMain) : lines.Count;
                for (int i = 0; i < relayLines.Count; i++)
                {
                    lines.Insert(insertGroupAt + i, relayLines[i]);
                }
            }

            string result = string.Join(nl, lines.ToArray());
            return trailingNl ? (result + nl) : result;
        }

        public static string AssembleRuntimeYaml(
            string baseYaml,
            string portsYaml,
            string dnsYaml,
            string snifferYaml,
            string hostsYaml,
            string rulesYaml)
        {
            return AssembleRuntimeYaml(baseYaml, portsYaml, dnsYaml, snifferYaml, hostsYaml, rulesYaml, "");
        }

        public static bool ContainsUnsupportedYamlAnchorOrAlias(string yamlBlock, out string detectedToken)
        {
            detectedToken = "";
            if (string.IsNullOrEmpty(yamlBlock)) return false;

            string[] lines = yamlBlock.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            bool inBlockScalar = false;
            int blockScalarBaseIndent = 0;

            for (int li = 0; li < lines.Length; li++)
            {
                string line = lines[li];
                int indent = 0;
                while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t')) indent++;
                string trimmed = (indent < line.Length) ? line.Substring(indent) : "";

                if (inBlockScalar)
                {
                    if (trimmed.Length == 0 || indent > blockScalarBaseIndent)
                    {
                        continue;
                    }
                    inBlockScalar = false;
                }

                if (trimmed.Length == 0 || trimmed[0] == '#') continue;

                // Strip unquoted trailing comment and ignore quoted string contents
                bool inSingle = false;
                bool inDouble = false;
                bool escaped = false;
                var unquotedSb = new StringBuilder(trimmed.Length);
                for (int ci = 0; ci < trimmed.Length; ci++)
                {
                    char ch = trimmed[ci];
                    if (inSingle)
                    {
                        if (ch == '\'')
                        {
                            if (ci + 1 < trimmed.Length && trimmed[ci + 1] == '\'')
                            {
                                ci++;
                            }
                            else
                            {
                                inSingle = false;
                            }
                        }
                        continue;
                    }
                    if (inDouble)
                    {
                        if (escaped) { escaped = false; continue; }
                        if (ch == '\\') { escaped = true; continue; }
                        if (ch == '"') { inDouble = false; }
                        continue;
                    }
                    if (ch == '\'') { inSingle = true; unquotedSb.Append(' '); continue; }
                    if (ch == '"') { inDouble = true; unquotedSb.Append(' '); continue; }
                    if (ch == '#' && (ci == 0 || char.IsWhiteSpace(trimmed[ci - 1])))
                    {
                        break;
                    }
                    unquotedSb.Append(ch);
                }

                string u = unquotedSb.ToString().TrimEnd();
                if (u.Length == 0) continue;

                // Check merge key `<<:`
                if (Regex.IsMatch(u, @"(?:^|-\s+|,\s*|\{\s*)<<\s*:"))
                {
                    detectedToken = "<<:";
                    return true;
                }

                // Check anchor (&name) or alias (*name) only after YAML structural delimiters
                Match mAnchor = Regex.Match(u, @"(?:^|[\s:\[{,\-])([&*][A-Za-z0-9_\-]+)(?=$|[\s:\]},])");
                if (mAnchor.Success)
                {
                    detectedToken = mAnchor.Groups[1].Value;
                    return true;
                }

                // Detect start of literal/folded block scalar so its body lines are skipped
                if (Regex.IsMatch(u, @":\s*[|>][+\-0-9]*\s*$"))
                {
                    inBlockScalar = true;
                    blockScalarBaseIndent = indent;
                }
            }

            return false;
        }

        private static void AssertNoAnchorsInRewriteTarget(string partLabel, string yamlText)
        {
            string token;
            if (ContainsUnsupportedYamlAnchorOrAlias(yamlText, out token))
            {
                throw new InvalidOperationException(
                    "检测到待重写区块 (" + partLabel + ") 包含 YAML 锚点/别名 (" + token + ")，为防止覆写引发静默语义漂移已中止合并。请先移除该区块内的锚点/别名，或关闭对应覆写。\n" +
                    "Detected YAML anchor/alias (" + token + ") inside rewrite target (" + partLabel + "). Merge aborted (fail-closed) to prevent silent semantic drift. Remove anchors/aliases in that block or disable this override.");
            }
        }

        public static string AssembleRuntimeYaml(
            string baseYaml,
            string portsYaml,
            string dnsYaml,
            string snifferYaml,
            string hostsYaml,
            string rulesYaml,
            string nodesYaml)
        {
            if (baseYaml == null) baseYaml = "";
            bool hasPorts = HasEffectiveOverrideContent(portsYaml);
            bool hasDns = HasEffectiveOverrideContent(dnsYaml);
            bool hasSniffer = HasEffectiveOverrideContent(snifferYaml);
            bool hasHosts = HasEffectiveOverrideContent(hostsYaml);
            bool hasRules = HasEffectiveOverrideContent(rulesYaml);
            bool hasNodes = HasEffectiveOverrideContent(nodesYaml);

            if (!hasPorts && !hasDns && !hasSniffer && !hasHosts && !hasRules && !hasNodes &&
                baseYaml.IndexOf("Chain-Relay", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return StripBom(baseYaml);
            }

            if (hasPorts) ValidateOverridePart("ports", portsYaml);
            if (hasDns) ValidateOverridePart("dns", dnsYaml);
            if (hasSniffer) ValidateOverridePart("sniffer", snifferYaml);
            if (hasHosts) ValidateOverridePart("hosts", hostsYaml);
            if (hasRules) ValidateOverridePart("rules", rulesYaml);
            if (hasNodes) ValidateOverridePart("nodes", nodesYaml);

            string nl = DetectLineEnding(baseYaml);
            List<YamlTopLevelBlock> baseBlocks = SplitTopLevelBlocks(baseYaml);

            var blockIndexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < baseBlocks.Count; i++)
            {
                if (!baseBlocks[i].IsTriviaOnly && !blockIndexByKey.ContainsKey(baseBlocks[i].Key))
                {
                    blockIndexByKey[baseBlocks[i].Key] = i;
                }
            }

            var rawReplacements = new Dictionary<string, string>(StringComparer.Ordinal);
            var appendedRawKeys = new List<string>();

            if (hasPorts)
            {
                AssertNoAnchorsInRewriteTarget("ports.yaml", portsYaml);
                YamlMapNode portsMap = ParseTopLevelMap(portsYaml);
                for (int i = 0; i < portsMap.Entries.Count; i++)
                {
                    YamlMapEntry e = portsMap.Entries[i];
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(e.Key, e.KeyWasQuoted, out baseKey, out op);
                    string serialized = SerializeEntry(baseKey, false, YamlQuoteStyle.None, e.Value, nl);
                    if (blockIndexByKey.ContainsKey(baseKey))
                    {
                        rawReplacements[baseKey] = serialized;
                    }
                    else
                    {
                        if (!rawReplacements.ContainsKey(baseKey)) appendedRawKeys.Add(baseKey);
                        rawReplacements[baseKey] = serialized;
                    }
                }
            }

            var sectionPairs = new KeyValuePair<string, string>[]
            {
                new KeyValuePair<string, string>("dns", hasDns ? dnsYaml : ""),
                new KeyValuePair<string, string>("sniffer", hasSniffer ? snifferYaml : ""),
                new KeyValuePair<string, string>("hosts", hasHosts ? hostsYaml : "")
            };
            for (int i = 0; i < sectionPairs.Length; i++)
            {
                string secKey = sectionPairs[i].Key;
                string secContent = sectionPairs[i].Value;
                if (string.IsNullOrEmpty(secContent)) continue;

                string cleanedBlock = StripTopLevelBangFromBlock(secContent, secKey, nl);
                if (!blockIndexByKey.ContainsKey(secKey) && !rawReplacements.ContainsKey(secKey))
                {
                    appendedRawKeys.Add(secKey);
                }
                rawReplacements[secKey] = cleanedBlock;
            }

            if (hasRules)
            {
                AssertNoAnchorsInRewriteTarget("rules.yaml", rulesYaml);
                YamlMapNode rulesOvMap = ParseTopLevelMap(rulesYaml);
                YamlNode currentRules = null;
                if (blockIndexByKey.ContainsKey("rules"))
                {
                    string baseRulesRaw = baseBlocks[blockIndexByKey["rules"]].RawText;
                    AssertNoAnchorsInRewriteTarget("base rules:", baseRulesRaw);
                    YamlMapNode parsedBaseRules = ParseTopLevelMap(baseRulesRaw);
                    currentRules = parsedBaseRules.GetValue("rules");
                }
                for (int i = 0; i < rulesOvMap.Entries.Count; i++)
                {
                    YamlMapEntry e = rulesOvMap.Entries[i];
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(e.Key, e.KeyWasQuoted, out baseKey, out op);
                    currentRules = ApplyRulesOverrideOperation(currentRules, e.Value, op);
                }
                string serializedRules = SerializeEntry("rules", false, YamlQuoteStyle.None, currentRules, nl);
                if (!blockIndexByKey.ContainsKey("rules") && !rawReplacements.ContainsKey("rules"))
                {
                    appendedRawKeys.Add("rules");
                }
                rawReplacements["rules"] = serializedRules;
            }

            if (hasNodes)
            {
                AssertNoAnchorsInRewriteTarget("nodes.yaml", nodesYaml);
                if (blockIndexByKey.ContainsKey("proxies"))
                {
                    AssertNoAnchorsInRewriteTarget("base proxies:", baseBlocks[blockIndexByKey["proxies"]].RawText);
                }
                YamlMapNode nodesOvMap = ParseTopLevelMap(nodesYaml);
                var incSeq = nodesOvMap.GetValue("proxies") as YamlSeqNode;
                var incNodes = new List<YamlMapNode>();
                var incNames = new List<string>();
                var incNameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var relayEntryNodeNames = new List<string>();
                var relayEntryNameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool needChainRelay = false;

                if (incSeq != null && incSeq.Items.Count > 0)
                {
                    for (int i = 0; i < incSeq.Items.Count; i++)
                    {
                        var m = incSeq.Items[i] as YamlMapNode;
                        if (m == null) continue;
                        string disabledVal = GetMapScalarValue(m, "x-dekisugi-disabled").ToLowerInvariant();
                        if (disabledVal == "true" || disabledVal == "1" || disabledVal == "yes" || disabledVal == "on")
                        {
                            continue;
                        }
                        string entryVal = GetMapScalarValue(m, "x-dekisugi-relay-entry").ToLowerInvariant();
                        bool isRelayEntry = (entryVal == "true" || entryVal == "1" || entryVal == "yes" || entryVal == "on");

                        string nm = GetMapScalarValue(m, "name");
                        if (string.IsNullOrEmpty(nm)) continue;

                        YamlMapNode cleanNode = (YamlMapNode)m.Clone();
                        cleanNode.RemoveKey("x-dekisugi-disabled");
                        cleanNode.RemoveKey("x-dekisugi-relay-entry");
                        incNodes.Add(cleanNode);
                        if (incNameSet.Add(nm)) incNames.Add(nm);
                        string dialer = GetMapScalarValue(cleanNode, "dialer-proxy");
                        if (string.IsNullOrEmpty(dialer))
                        {
                            if (isRelayEntry && relayEntryNameSet.Add(nm))
                            {
                                relayEntryNodeNames.Add(nm);
                            }
                        }
                        else if (string.Equals(dialer, "Chain-Relay", StringComparison.OrdinalIgnoreCase))
                        {
                            needChainRelay = true;
                        }
                    }
                }

                // Check whether any non-overridden base proxy still requires Chain-Relay
                bool baseNeedsChainRelay = false;
                var baseSeqCheck = (YamlSeqNode)null;
                if (blockIndexByKey.ContainsKey("proxies"))
                {
                    YamlMapNode parsedBaseProxiesCheck = ParseTopLevelMap(baseBlocks[blockIndexByKey["proxies"]].RawText);
                    baseSeqCheck = parsedBaseProxiesCheck.GetValue("proxies") as YamlSeqNode;
                    if (baseSeqCheck != null)
                    {
                        for (int i = 0; i < baseSeqCheck.Items.Count; i++)
                        {
                            var baseMap = baseSeqCheck.Items[i] as YamlMapNode;
                            if (baseMap == null) continue;
                            string bName = GetMapScalarValue(baseMap, "name");
                            if (!string.IsNullOrEmpty(bName) && incNameSet.Contains(bName)) continue;
                            string bDialer = GetMapScalarValue(baseMap, "dialer-proxy");
                            if (string.Equals(bDialer, "Chain-Relay", StringComparison.OrdinalIgnoreCase))
                            {
                                baseNeedsChainRelay = true;
                                break;
                            }
                        }
                    }
                }
                bool finalNeedChainRelay = needChainRelay || baseNeedsChainRelay;

                if (incNodes.Count > 0)
                {
                    // 1. Merge enabled custom nodes into proxies:
                    var mergedProxies = new YamlSeqNode();
                    if (baseSeqCheck != null)
                    {
                        for (int i = 0; i < baseSeqCheck.Items.Count; i++)
                        {
                            var baseMap = baseSeqCheck.Items[i] as YamlMapNode;
                            if (baseMap != null)
                            {
                                string bName = GetMapScalarValue(baseMap, "name");
                                if (!string.IsNullOrEmpty(bName) && incNameSet.Contains(bName)) continue;
                            }
                            mergedProxies.Items.Add(baseSeqCheck.Items[i].Clone());
                        }
                    }
                    for (int i = 0; i < incNodes.Count; i++)
                    {
                        mergedProxies.Items.Add(incNodes[i].Clone());
                    }
                    string serializedProxies = SerializeEntry("proxies", false, YamlQuoteStyle.None, mergedProxies, nl);
                    if (!blockIndexByKey.ContainsKey("proxies") && !rawReplacements.ContainsKey("proxies"))
                    {
                        appendedRawKeys.Add("proxies");
                    }
                    rawReplacements["proxies"] = serializedProxies;

                    // 2. Inject node names into &proxy_groups anchor block if present
                    if (blockIndexByKey.ContainsKey("proxy_groups"))
                    {
                        string baseAnchorRaw = baseBlocks[blockIndexByKey["proxy_groups"]].RawText;
                        rawReplacements["proxy_groups"] = InjectNodesIntoProxyGroupsAnchorBlock(baseAnchorRaw, incNames, nl);
                    }

                    // 3. Inject node names into Main Proxy & dynamically add/remove Chain-Relay group
                    if (blockIndexByKey.ContainsKey("proxy-groups"))
                    {
                        string baseGroupsRaw = baseBlocks[blockIndexByKey["proxy-groups"]].RawText;
                        rawReplacements["proxy-groups"] = InjectNodesAndRelayIntoProxyGroupsBlock(baseGroupsRaw, incNames, relayEntryNodeNames, finalNeedChainRelay, nl);
                    }
                }
                else if (blockIndexByKey.ContainsKey("proxy-groups") && !finalNeedChainRelay)
                {
                    string baseGroupsRaw = baseBlocks[blockIndexByKey["proxy-groups"]].RawText;
                    rawReplacements["proxy-groups"] = InjectNodesAndRelayIntoProxyGroupsBlock(baseGroupsRaw, new List<string>(), new List<string>(), false, nl);
                }
            }
            else if (blockIndexByKey.ContainsKey("proxy-groups"))
            {
                // Even when nodes.yaml is empty/deleted, strip orphan Chain-Relay if no base proxy uses it
                bool baseNeedsChainRelay = false;
                if (blockIndexByKey.ContainsKey("proxies"))
                {
                    YamlMapNode parsedBaseProxiesCheck = ParseTopLevelMap(baseBlocks[blockIndexByKey["proxies"]].RawText);
                    var baseSeqCheck = parsedBaseProxiesCheck.GetValue("proxies") as YamlSeqNode;
                    if (baseSeqCheck != null)
                    {
                        for (int i = 0; i < baseSeqCheck.Items.Count; i++)
                        {
                            var baseMap = baseSeqCheck.Items[i] as YamlMapNode;
                            if (baseMap == null) continue;
                            if (string.Equals(GetMapScalarValue(baseMap, "dialer-proxy"), "Chain-Relay", StringComparison.OrdinalIgnoreCase))
                            {
                                baseNeedsChainRelay = true;
                                break;
                            }
                        }
                    }
                }
                if (!baseNeedsChainRelay)
                {
                    string baseGroupsRaw = baseBlocks[blockIndexByKey["proxy-groups"]].RawText;
                    if (baseGroupsRaw.IndexOf("Chain-Relay", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        rawReplacements["proxy-groups"] = InjectNodesAndRelayIntoProxyGroupsBlock(baseGroupsRaw, new List<string>(), new List<string>(), false, nl);
                    }
                }
            }

            var output = new StringBuilder();
            for (int i = 0; i < baseBlocks.Count; i++)
            {
                YamlTopLevelBlock b = baseBlocks[i];
                if (!b.IsTriviaOnly && !b.KeyWasQuoted && rawReplacements.ContainsKey(b.Key))
                {
                    output.Append(rawReplacements[b.Key]);
                }
                else
                {
                    output.Append(b.RawText);
                }
            }

            for (int i = 0; i < appendedRawKeys.Count; i++)
            {
                string key = appendedRawKeys[i];
                if (output.Length > 0 && output[output.Length - 1] != '\n')
                {
                    output.Append(nl);
                }
                output.Append(rawReplacements[key]);
            }

            return output.ToString();
        }

        public static string MergeYaml(string baseYaml, string overrideYaml)
        {
            if (baseYaml == null) baseYaml = "";
            if (!HasEffectiveOverrideContent(overrideYaml))
            {
                return StripBom(baseYaml);
            }

            string nl = DetectLineEnding(baseYaml);
            List<YamlTopLevelBlock> baseBlocks = SplitTopLevelBlocks(baseYaml);
            YamlMapNode ovMap = ParseTopLevelMap(overrideYaml);
            if (ovMap.Entries.Count == 0)
            {
                return StripBom(baseYaml);
            }

            var blockIndexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < baseBlocks.Count; i++)
            {
                if (!baseBlocks[i].IsTriviaOnly && !blockIndexByKey.ContainsKey(baseBlocks[i].Key))
                {
                    blockIndexByKey[baseBlocks[i].Key] = i;
                }
            }

            var workingNodes = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
            var workingQuoted = new Dictionary<string, bool>(StringComparer.Ordinal);
            var workingQuoteStyle = new Dictionary<string, YamlQuoteStyle>(StringComparer.Ordinal);
            var appendedKeys = new List<string>();
            var touchedBaseKeys = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < ovMap.Entries.Count; i++)
            {
                YamlMapEntry ovEntry = ovMap.Entries[i];
                string targetKey;
                OverrideOp op;
                ParseKeyModifier(ovEntry.Key, ovEntry.KeyWasQuoted, out targetKey, out op);

                YamlNode currentNode = null;
                if (workingNodes.ContainsKey(targetKey))
                {
                    currentNode = workingNodes[targetKey];
                }
                else if (blockIndexByKey.ContainsKey(targetKey))
                {
                    YamlTopLevelBlock b = baseBlocks[blockIndexByKey[targetKey]];
                    workingQuoted[targetKey] = b.KeyWasQuoted;
                    workingQuoteStyle[targetKey] = b.KeyQuoteStyle;
                    if (op != OverrideOp.Replace)
                    {
                        YamlMapNode parsedBlock = ParseTopLevelMap(b.RawText);
                        currentNode = parsedBlock.GetValue(targetKey);
                    }
                    touchedBaseKeys.Add(targetKey);
                }
                else
                {
                    appendedKeys.Add(targetKey);
                    workingQuoted[targetKey] = ovEntry.KeyWasQuoted;
                    workingQuoteStyle[targetKey] = ovEntry.KeyQuoteStyle;
                }

                YamlNode nextNode = string.Equals(targetKey, "rules", StringComparison.Ordinal)
                    ? ApplyRulesOverrideOperation(currentNode, ovEntry.Value, op)
                    : ApplyOverrideOperation(currentNode, ovEntry.Value, op);
                workingNodes[targetKey] = nextNode;
                if (ovEntry.KeyWasQuoted)
                {
                    workingQuoted[targetKey] = true;
                    workingQuoteStyle[targetKey] = ovEntry.KeyQuoteStyle;
                }
            }

            var output = new StringBuilder();
            for (int i = 0; i < baseBlocks.Count; i++)
            {
                YamlTopLevelBlock b = baseBlocks[i];
                if (!b.IsTriviaOnly && touchedBaseKeys.Contains(b.Key))
                {
                    bool kq = workingQuoted.ContainsKey(b.Key) ? workingQuoted[b.Key] : b.KeyWasQuoted;
                    YamlQuoteStyle kqs = workingQuoteStyle.ContainsKey(b.Key) ? workingQuoteStyle[b.Key] : b.KeyQuoteStyle;
                    output.Append(SerializeEntry(b.Key, kq, kqs, workingNodes[b.Key], nl));
                }
                else
                {
                    output.Append(b.RawText);
                }
            }

            for (int i = 0; i < appendedKeys.Count; i++)
            {
                string key = appendedKeys[i];
                if (output.Length > 0 && output[output.Length - 1] != '\n')
                {
                    output.Append(nl);
                }
                bool kq = workingQuoted.ContainsKey(key) && workingQuoted[key];
                YamlQuoteStyle kqs = workingQuoteStyle.ContainsKey(key) ? workingQuoteStyle[key] : YamlQuoteStyle.None;
                output.Append(SerializeEntry(key, kq, kqs, workingNodes[key], nl));
            }

            return output.ToString();
        }

        public static bool TryNormalizePortInput(string raw, out string normalized, out string error)
        {
            normalized = "";
            error = "";
            string s = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(s)) return true;

            int port;
            if (!Regex.IsMatch(s, @"^\d+$") || !int.TryParse(s, out port) || port < 1 || port > 65535)
            {
                error = "端口必须为 1–65535 之间的整数。\nPort must be an integer between 1 and 65535.";
                return false;
            }
            normalized = port.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        public static bool TryNormalizeControllerInput(string raw, out string normalized, out string error)
        {
            normalized = "";
            error = "";
            string s = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(s)) return true;

            if (Regex.IsMatch(s, @"^\d+$"))
            {
                int onlyPort;
                if (!int.TryParse(s, out onlyPort) || onlyPort < 1 || onlyPort > 65535)
                {
                    error = "UI 控制端口必须为 1–65535 之间的整数。\nController port must be between 1 and 65535.";
                    return false;
                }
                normalized = "127.0.0.1:" + onlyPort.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            Match mIpv6 = Regex.Match(s, @"^\[([^\]]+)\]:(\d+)$");
            if (mIpv6.Success)
            {
                int port6;
                if (!int.TryParse(mIpv6.Groups[2].Value, out port6) || port6 < 1 || port6 > 65535)
                {
                    error = "UI 控制端口必须为 1–65535 之间的整数。\nController port must be between 1 and 65535.";
                    return false;
                }
                normalized = "[" + mIpv6.Groups[1].Value + "]:" + port6.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            Match mHost = Regex.Match(s, @"^([A-Za-z0-9._-]+):(\d+)$");
            if (mHost.Success)
            {
                int port;
                if (!int.TryParse(mHost.Groups[2].Value, out port) || port < 1 || port > 65535)
                {
                    error = "UI 控制端口必须为 1–65535 之间的整数。\nController port must be between 1 and 65535.";
                    return false;
                }
                normalized = mHost.Groups[1].Value + ":" + port.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            error = "UI 地址格式无效，请输入端口号（如 9090）或 地址:端口（如 127.0.0.1:9090）。\nInvalid controller format (e.g. 9090 or 127.0.0.1:9090).";
            return false;
        }

        public static OverridePortsModel ExtractPortsModel(string overrideYaml)
        {
            var model = new OverridePortsModel();
            if (!HasEffectiveOverrideContent(overrideYaml)) return model;
            try
            {
                YamlMapNode map = ParseTopLevelMap(overrideYaml);
                for (int i = 0; i < map.Entries.Count; i++)
                {
                    YamlMapEntry e = map.Entries[i];
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(e.Key, e.KeyWasQuoted, out baseKey, out op);
                    var scalar = e.Value as YamlScalarNode;
                    if (scalar == null) continue;

                    if (baseKey == "mixed-port") model.MixedPort = scalar.IsExplicitNull ? "" : scalar.Value;
                    else if (baseKey == "redir-port") model.RedirPort = scalar.IsExplicitNull ? "" : scalar.Value;
                    else if (baseKey == "tproxy-port") model.TProxyPort = scalar.IsExplicitNull ? "" : scalar.Value;
                    else if (baseKey == "external-controller") model.ExternalController = scalar.IsExplicitNull ? "" : scalar.Value;
                    else if (baseKey == "secret")
                    {
                        model.HasSecretOverride = true;
                        model.Secret = scalar.IsExplicitNull ? "" : scalar.Value;
                    }
                }
            }
            catch { }
            return model;
        }

        public static string ApplyPortsModelToOverride(string overrideYaml, OverridePortsModel model)
        {
            if (model == null) model = new OverridePortsModel();
            string nl = DetectLineEnding(overrideYaml ?? "");
            List<YamlTopLevelBlock> blocks = SplitTopLevelBlocks(overrideYaml ?? "");
            var portKeySet = new HashSet<string>(PortKeys, StringComparer.Ordinal);
            var kept = new StringBuilder();

            for (int i = 0; i < blocks.Count; i++)
            {
                YamlTopLevelBlock b = blocks[i];
                if (!b.IsTriviaOnly)
                {
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(b.Key, b.KeyWasQuoted, out baseKey, out op);
                    if (portKeySet.Contains(baseKey)) continue;
                }
                kept.Append(b.RawText);
            }

            var header = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(model.MixedPort))
            {
                header.Append("mixed-port: ").Append(model.MixedPort.Trim()).Append(nl);
            }
            if (!string.IsNullOrWhiteSpace(model.RedirPort))
            {
                header.Append("redir-port: ").Append(model.RedirPort.Trim()).Append(nl);
            }
            if (!string.IsNullOrWhiteSpace(model.TProxyPort))
            {
                header.Append("tproxy-port: ").Append(model.TProxyPort.Trim()).Append(nl);
            }
            if (!string.IsNullOrWhiteSpace(model.ExternalController))
            {
                string ctrl = model.ExternalController.Trim();
                bool safe = Regex.IsMatch(ctrl, @"^[A-Za-z0-9._-]+:\d+$");
                header.Append("external-controller: ").Append(safe ? ctrl : ("\"" + EscapeDoubleQuoted(ctrl) + "\"")).Append(nl);
            }
            if (model.HasSecretOverride)
            {
                header.Append("secret: \"").Append(EscapeDoubleQuoted(model.Secret ?? "")).Append("\"").Append(nl);
            }

            string rest = kept.ToString().TrimStart('\r', '\n');
            if (header.Length == 0) return rest;
            if (string.IsNullOrEmpty(rest)) return header.ToString();
            return header.ToString() + nl + rest;
        }

        public static string FilterOverrideToPortsOnly(string overrideYaml)
        {
            if (string.IsNullOrEmpty(overrideYaml)) return "";
            List<YamlTopLevelBlock> blocks = SplitTopLevelBlocks(overrideYaml);
            var portKeySet = new HashSet<string>(PortKeys, StringComparer.Ordinal);
            var sb = new StringBuilder();
            for (int i = 0; i < blocks.Count; i++)
            {
                YamlTopLevelBlock b = blocks[i];
                if (b.IsTriviaOnly || b.KeyWasQuoted) continue;
                string baseKey;
                OverrideOp op;
                ParseKeyModifier(b.Key, b.KeyWasQuoted, out baseKey, out op);
                if (portKeySet.Contains(baseKey))
                {
                    sb.Append(b.RawText);
                }
            }
            return sb.ToString();
        }

        public static bool HasEffectivePortsOverride(string overrideYaml)
        {
            return HasEffectiveOverrideContent(FilterOverrideToPortsOnly(overrideYaml));
        }

        private static bool MatchesSectionKey(YamlTopLevelBlock block, string sectionName)
        {
            if (block == null || block.IsTriviaOnly || block.KeyWasQuoted) return false;
            string baseKey;
            OverrideOp op;
            ParseKeyModifier(block.Key, block.KeyWasQuoted, out baseKey, out op);
            return string.Equals(baseKey, sectionName, StringComparison.Ordinal);
        }

        public static bool HasSectionOverride(string overrideYaml, string sectionName)
        {
            if (string.IsNullOrEmpty(sectionName) || !HasEffectiveOverrideContent(overrideYaml)) return false;
            List<YamlTopLevelBlock> blocks = SplitTopLevelBlocks(overrideYaml);
            for (int i = 0; i < blocks.Count; i++)
            {
                if (MatchesSectionKey(blocks[i], sectionName)) return true;
            }
            return false;
        }

        public static string ExtractSectionOverride(string overrideYaml, string sectionName)
        {
            if (string.IsNullOrEmpty(sectionName) || string.IsNullOrEmpty(overrideYaml)) return "";
            List<YamlTopLevelBlock> blocks = SplitTopLevelBlocks(overrideYaml);
            var sb = new StringBuilder();
            for (int i = 0; i < blocks.Count; i++)
            {
                if (MatchesSectionKey(blocks[i], sectionName))
                {
                    sb.Append(blocks[i].RawText);
                }
            }
            return sb.ToString().TrimEnd('\r', '\n');
        }

        public static string ReplaceSectionOverride(string overrideYaml, string sectionName, string sectionFragment)
        {
            if (string.IsNullOrEmpty(sectionName))
            {
                throw new ArgumentException("Section name is required.", "sectionName");
            }
            string nl = DetectLineEnding(string.IsNullOrEmpty(overrideYaml) ? sectionFragment : overrideYaml);
            bool hasFragment = HasEffectiveOverrideContent(sectionFragment);

            if (hasFragment)
            {
                YamlMapNode fragMap = ParseTopLevelMap(sectionFragment);
                for (int i = 0; i < fragMap.Entries.Count; i++)
                {
                    YamlMapEntry e = fragMap.Entries[i];
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(e.Key, e.KeyWasQuoted, out baseKey, out op);
                    if (e.KeyWasQuoted || !string.Equals(baseKey, sectionName, StringComparison.Ordinal))
                    {
                        throw new YamlParseException(
                            1,
                            "此编辑器仅允许修改 '" + sectionName + "' 块（支持 " + sectionName + ":、" + sectionName + "!:、+" + sectionName + ":、" + sectionName + "+:）。\n" +
                            "Only '" + sectionName + "' entries are allowed in this section editor.");
                    }
                }
            }

            List<YamlTopLevelBlock> blocks = SplitTopLevelBlocks(overrideYaml ?? "");
            var sb = new StringBuilder();
            bool inserted = false;

            for (int i = 0; i < blocks.Count; i++)
            {
                YamlTopLevelBlock b = blocks[i];
                if (MatchesSectionKey(b, sectionName))
                {
                    if (hasFragment && !inserted)
                    {
                        sb.Append(StripBom(sectionFragment).TrimEnd('\r', '\n')).Append(nl);
                        inserted = true;
                    }
                    continue;
                }
                sb.Append(b.RawText);
            }

            if (hasFragment && !inserted)
            {
                string cur = sb.ToString();
                if (cur.Length > 0 && cur[cur.Length - 1] != '\n')
                {
                    sb.Append(nl);
                }
                sb.Append(StripBom(sectionFragment).TrimEnd('\r', '\n')).Append(nl);
            }

            return sb.ToString().TrimStart('\r', '\n');
        }

        public static void SplitLegacyOverrideToParts(
            string legacyOverrideYaml,
            string baseYaml,
            out string portsYaml,
            out string dnsYaml,
            out string snifferYaml,
            out string hostsYaml,
            out string rulesYaml)
        {
            portsYaml = "";
            dnsYaml = "";
            snifferYaml = "";
            hostsYaml = "";
            rulesYaml = "";

            if (!HasEffectiveOverrideContent(legacyOverrideYaml)) return;

            string nl = DetectLineEnding(legacyOverrideYaml);

            // 1. Ports & controller keys
            OverridePortsModel model = ExtractPortsModel(legacyOverrideYaml);
            if (!string.IsNullOrWhiteSpace(model.MixedPort) ||
                !string.IsNullOrWhiteSpace(model.RedirPort) ||
                !string.IsNullOrWhiteSpace(model.TProxyPort) ||
                !string.IsNullOrWhiteSpace(model.ExternalController) ||
                model.HasSecretOverride)
            {
                string candidatePorts = ApplyPortsModelToOverride("", model);
                if (HasEffectiveOverrideContent(candidatePorts))
                {
                    candidatePorts = candidatePorts.TrimEnd('\r', '\n') + nl;
                    ValidateOverridePart("ports", candidatePorts);
                    portsYaml = candidatePorts;
                }
            }

            // 2. Whole-block sections: dns / sniffer / hosts
            string[] blockSections = new string[] { "dns", "sniffer", "hosts" };
            for (int i = 0; i < blockSections.Length; i++)
            {
                string sec = blockSections[i];
                if (!HasSectionOverride(legacyOverrideYaml, sec)) continue;

                string secRaw = ExtractSectionOverride(legacyOverrideYaml, sec);
                if (!HasEffectiveOverrideContent(secRaw)) continue;

                bool usesDeepMerge = false;
                YamlMapNode secMap = ParseTopLevelMap(secRaw);
                for (int eIdx = 0; eIdx < secMap.Entries.Count; eIdx++)
                {
                    YamlMapEntry e = secMap.Entries[eIdx];
                    string baseKey;
                    OverrideOp op;
                    ParseKeyModifier(e.Key, e.KeyWasQuoted, out baseKey, out op);
                    if (op != OverrideOp.Replace)
                    {
                        usesDeepMerge = true;
                        break;
                    }
                }

                string candidate = "";
                if (usesDeepMerge && !string.IsNullOrEmpty(baseYaml))
                {
                    string merged = MergeYaml(baseYaml, secRaw);
                    string fullBlock = ExtractTopLevelBlockRaw(merged, sec);
                    if (!string.IsNullOrEmpty(fullBlock))
                    {
                        candidate = fullBlock.TrimEnd('\r', '\n') + nl;
                    }
                    else
                    {
                        candidate = StripTopLevelBangFromBlock(secRaw, sec, nl);
                    }
                }
                else
                {
                    candidate = StripTopLevelBangFromBlock(secRaw, sec, nl);
                }

                ValidateOverridePart(sec, candidate);
                if (sec == "dns") dnsYaml = candidate;
                else if (sec == "sniffer") snifferYaml = candidate;
                else if (sec == "hosts") hostsYaml = candidate;
            }

            // 3. Rules section (normalize top-level rules!: to rules:, keep +rules: and rules+:)
            if (HasSectionOverride(legacyOverrideYaml, "rules"))
            {
                string rulesRaw = ExtractSectionOverride(legacyOverrideYaml, "rules");
                if (HasEffectiveOverrideContent(rulesRaw))
                {
                    string normalizedRules = NormalizeToLf(rulesRaw).TrimEnd('\n');
                    string[] lines = normalizedRules.Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (IsBlankOrCommentLine(lines[i])) continue;
                        if (lines[i].Length > 0 && lines[i][0] != ' ' && lines[i][0] != '\t')
                        {
                            Match m = Regex.Match(lines[i], @"^rules!([ \t]*:.*)$");
                            if (m.Success)
                            {
                                lines[i] = "rules" + m.Groups[1].Value;
                            }
                        }
                    }
                    string candidateRules = string.Join(nl, lines) + nl;
                    ValidateOverridePart("rules", candidateRules);
                    rulesYaml = candidateRules;
                }
            }
        }

        public static string GetSectionTemplate(string sectionName)
        {
            string key = (sectionName ?? "full").ToLowerInvariant();
            if (key == "dns")
            {
                return
                    "# Default: recursive deep merge into base dns block\n" +
                    "# Use 'dns!:' to replace the entire dns block\n" +
                    "dns:\n" +
                    "  +fake-ip-filter:\n" +
                    "    - \"+.example.local\"\n" +
                    "  nameserver-policy:\n" +
                    "    \"+.internal.example\":\n" +
                    "      - 223.5.5.5\n";
            }
            if (key == "sniffer")
            {
                return
                    "# Default: deep merge into base sniffer block\n" +
                    "# Use 'sniffer!:' to replace the entire sniffer block\n" +
                    "sniffer:\n" +
                    "  enable: true\n" +
                    "  skip-domain+:\n" +
                    "    - \"+.example.com\"\n";
            }
            if (key == "hosts")
            {
                return
                    "# Default: deep merge into base hosts map\n" +
                    "# Use 'hosts!:' to replace all hosts entries\n" +
                    "hosts:\n" +
                    "  nas.local: 192.168.1.10\n";
            }
            if (key == "rules")
            {
                return
                    "# +rules: prepend at top  |  rules+: insert before MATCH  |  rules: replace all\n" +
                    "+rules:\n" +
                    "  - \"DOMAIN-SUFFIX,example.local,🌐 Direct\"\n" +
                    "rules+:\n" +
                    "  - \"DOMAIN-SUFFIX,example.org,Main Proxy\"\n";
            }
            return
                "# Clash Party compatible override syntax:\n" +
                "#   default : recursive deep merge\n" +
                "#   key!:   : force replace entire block\n" +
                "#   +rules: : prepend list items\n" +
                "#   rules+: : append list items\n" +
                "#   rules:  : replace entire list\n\n" +
                "# mixed-port: 7890\n" +
                "# redir-port: 7891\n" +
                "# tproxy-port: 1536\n" +
                "# external-controller: 127.0.0.1:9090\n" +
                "# secret: \"\"\n\n" +
                "+rules:\n" +
                "  - \"DOMAIN-SUFFIX,example.local,🌐 Direct\"\n";
        }
    }
}
