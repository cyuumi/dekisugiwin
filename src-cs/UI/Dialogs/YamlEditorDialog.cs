using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.UI.Dialogs
{
    public delegate bool YamlSaveValidator(string content, out string errorMessage);

    public enum YamlTokenKind
    {
        Plain = 0,
        Comment = 1,
        Key = 2,
        OverrideKey = 3,
        String = 4,
        BoolNull = 5,
        Number = 6,
        Punct = 7,
        Anchor = 8
    }

    public struct YamlHighlightSpan
    {
        public int Start;
        public int Length;
        public YamlTokenKind Kind;

        public YamlHighlightSpan(int start, int length, YamlTokenKind kind)
        {
            Start = start;
            Length = length;
            Kind = kind;
        }
    }

    public static class YamlEditorDialog
    {
        private const int WM_SETREDRAW = 0x000B;
        private const int WM_SIZE = 0x0005;
        private const int WM_SETFOCUS = 0x0007;
        private const int WM_KILLFOCUS = 0x0008;
        private const int WM_PAINT = 0x000F;
        private const int WM_KEYUP = 0x0101;
        private const int WM_HSCROLL = 0x0114;
        private const int WM_VSCROLL = 0x0115;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_PASTE = 0x0302;
        private const int WM_PRINTCLIENT = 0x0318;
        private const int EM_GETEVENTMASK = 0x043B;
        private const int EM_SETEVENTMASK = 0x0445;
        private const int EM_GETSCROLLPOS = 0x04DD;
        private const int EM_SETSCROLLPOS = 0x04DE;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref NativePoint lParam);

        [DllImport("user32.dll")]
        private static extern bool HideCaret(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowCaret(IntPtr hWnd);

        private static IntPtr _msftEditHandle = IntPtr.Zero;

        // Morandi Light+ color palette (Style B)
        private static readonly Color ColEditorBg = Color.White;
        private static readonly Color ColGutterBg = ColorTranslator.FromHtml("#F5F3EE");
        private static readonly Color ColGutterBorder = ColorTranslator.FromHtml("#E2DDD2");
        private static readonly Color ColLineNum = ColorTranslator.FromHtml("#999DA4");
        private static readonly Color ColActiveLineBg = ColorTranslator.FromHtml("#EAE5DA");
        private static readonly Color ColActiveLineBar = ColorTranslator.FromHtml("#923D4D");
        private static readonly Color ColActiveLineNum = ColorTranslator.FromHtml("#2D3339");

        private static readonly Color ColPlain = ColorTranslator.FromHtml("#2D3339");
        private static readonly Color ColComment = ColorTranslator.FromHtml("#6A8759");
        private static readonly Color ColKey = ColorTranslator.FromHtml("#2B5B84");
        private static readonly Color ColOverrideKey = ColorTranslator.FromHtml("#923D4D");
        private static readonly Color ColString = ColorTranslator.FromHtml("#A65E2E");
        private static readonly Color ColBoolNull = ColorTranslator.FromHtml("#7A4BA3");
        private static readonly Color ColNumber = ColorTranslator.FromHtml("#2E7D6B");
        private static readonly Color ColPunct = ColorTranslator.FromHtml("#7A828C");
        private static readonly Color ColAnchor = ColorTranslator.FromHtml("#B06A2B");

        internal static Color GetTokenColor(YamlTokenKind kind)
        {
            switch (kind)
            {
                case YamlTokenKind.Comment: return ColComment;
                case YamlTokenKind.Key: return ColKey;
                case YamlTokenKind.OverrideKey: return ColOverrideKey;
                case YamlTokenKind.String: return ColString;
                case YamlTokenKind.BoolNull: return ColBoolNull;
                case YamlTokenKind.Number: return ColNumber;
                case YamlTokenKind.Punct: return ColPunct;
                case YamlTokenKind.Anchor: return ColAnchor;
                default: return ColPlain;
            }
        }

        private static void AddSpan(List<YamlHighlightSpan> spans, int lineLen, int start, int length, YamlTokenKind kind)
        {
            if (length <= 0 || start < 0 || start >= lineLen) return;
            if (start + length > lineLen) length = lineLen - start;
            if (length <= 0) return;
            if (spans.Count > 0)
            {
                YamlHighlightSpan prev = spans[spans.Count - 1];
                int prevEnd = prev.Start + prev.Length;
                if (start < prevEnd)
                {
                    int shift = prevEnd - start;
                    start = prevEnd;
                    length -= shift;
                    if (length <= 0) return;
                }
            }
            spans.Add(new YamlHighlightSpan(start, length, kind));
        }

        private static int FindQuotedEnd(string s, int start)
        {
            char q = s[start];
            int i = start + 1;
            while (i < s.Length)
            {
                char c = s[i];
                if (q == '"')
                {
                    if (c == '\\' && i + 1 < s.Length)
                    {
                        i += 2;
                        continue;
                    }
                    if (c == '"') return i + 1;
                }
                else
                {
                    if (c == '\'')
                    {
                        if (i + 1 < s.Length && s[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }
                        return i + 1;
                    }
                }
                i++;
            }
            return s.Length;
        }

        private static int FindUnquotedColon(string s, int start, int end)
        {
            bool inSingle = false;
            bool inDouble = false;
            for (int i = start; i < end; i++)
            {
                char c = s[i];
                if (inSingle)
                {
                    if (c == '\'')
                    {
                        if (i + 1 < end && s[i + 1] == '\'') i++;
                        else inSingle = false;
                    }
                }
                else if (inDouble)
                {
                    if (c == '\\' && i + 1 < end) i++;
                    else if (c == '"') inDouble = false;
                }
                else
                {
                    if (c == '\'') inSingle = true;
                    else if (c == '"') inDouble = true;
                    else if (c == '[' || c == '{') return -1;
                    else if (c == '#' && (i == start || s[i - 1] == ' ' || s[i - 1] == '\t')) return -1;
                    else if (c == ':' && (i + 1 == end || s[i + 1] == ' ' || s[i + 1] == '\t' || s[i + 1] == '#'))
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        private static int FindInlineCommentStart(string s, int start)
        {
            bool inSingle = false;
            bool inDouble = false;
            for (int i = start; i < s.Length; i++)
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
                    else if (c == '#' && (i == start || s[i - 1] == ' ' || s[i - 1] == '\t'))
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        private static bool IsBoolOrNullToken(string tok)
        {
            return string.Equals(tok, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tok, "false", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tok, "null", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tok, "~", StringComparison.Ordinal);
        }

        private static bool IsNumberOrIpToken(string tok)
        {
            return Regex.IsMatch(tok, @"^-?\d+(?:\.\d+)*$")
                || Regex.IsMatch(tok, @"^\d+\.\d+\.\d+\.\d+(?:[:/]\d+)?$")
                || Regex.IsMatch(tok, @"^:\d+$");
        }

        private static void TokenizeValueRegion(List<YamlHighlightSpan> spans, string line, int start, int end)
        {
            int i = start;
            while (i < end)
            {
                char c = line[i];
                if (c == ' ' || c == '\t')
                {
                    i++;
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    int qEnd = FindQuotedEnd(line, i);
                    if (qEnd > end) qEnd = end;
                    AddSpan(spans, line.Length, i, qEnd - i, YamlTokenKind.String);
                    i = qEnd;
                    continue;
                }
                if (c == '[' || c == ']' || c == '{' || c == '}' || c == ',')
                {
                    AddSpan(spans, line.Length, i, 1, YamlTokenKind.Punct);
                    i++;
                    continue;
                }
                if (c == '&' || c == '*')
                {
                    int j = i + 1;
                    while (j < end && line[j] != ' ' && line[j] != '\t' && line[j] != ',' && line[j] != ']' && line[j] != '}' && line[j] != '#') j++;
                    AddSpan(spans, line.Length, i, j - i, YamlTokenKind.Anchor);
                    i = j;
                    continue;
                }
                if (c == '<' && i + 1 < end && line[i + 1] == '<')
                {
                    AddSpan(spans, line.Length, i, 2, YamlTokenKind.Anchor);
                    i += 2;
                    continue;
                }

                int tokStart = i;
                while (i < end && line[i] != ' ' && line[i] != '\t' && line[i] != ',' && line[i] != ']' && line[i] != '}' && line[i] != '[' && line[i] != '{' && line[i] != '"' && line[i] != '\'')
                {
                    i++;
                }
                int tokLen = i - tokStart;
                if (tokLen <= 0)
                {
                    i++;
                    continue;
                }
                string tok = line.Substring(tokStart, tokLen);
                if (IsBoolOrNullToken(tok))
                {
                    AddSpan(spans, line.Length, tokStart, tokLen, YamlTokenKind.BoolNull);
                }
                else if (IsNumberOrIpToken(tok))
                {
                    AddSpan(spans, line.Length, tokStart, tokLen, YamlTokenKind.Number);
                }
            }
        }

        private static void TokenizeUriLine(List<YamlHighlightSpan> spans, string line, int start, int schemeLen)
        {
            int len = line.Length;
            AddSpan(spans, len, start, schemeLen, YamlTokenKind.OverrideKey);
            int pos = start + schemeLen;
            if (pos >= len) return;

            int fragIdx = line.IndexOf('#', pos);
            int beforeFrag = (fragIdx >= 0) ? fragIdx : len;
            int qIdx = line.IndexOf('?', pos);
            if (qIdx >= beforeFrag) qIdx = -1;
            int authEnd = (qIdx >= 0) ? qIdx : beforeFrag;

            if (authEnd > pos)
            {
                int atIdx = line.LastIndexOf('@', authEnd - 1, authEnd - pos);
                if (atIdx >= pos)
                {
                    AddSpan(spans, len, atIdx, 1, YamlTokenKind.Punct);
                    int hpStart = atIdx + 1;
                    int slashIdx = (hpStart < authEnd) ? line.IndexOf('/', hpStart, authEnd - hpStart) : -1;
                    int hpEnd = (slashIdx >= 0) ? slashIdx : authEnd;
                    if (hpEnd > hpStart)
                    {
                        string hp = line.Substring(hpStart, hpEnd - hpStart);
                        bool isIpPort = IsNumberOrIpToken(hp) || Regex.IsMatch(hp, @":\d+$");
                        AddSpan(spans, len, hpStart, hpEnd - hpStart, isIpPort ? YamlTokenKind.Number : YamlTokenKind.Anchor);
                    }
                }
            }

            if (qIdx >= 0)
            {
                AddSpan(spans, len, qIdx, 1, YamlTokenKind.Punct);
                int pStart = qIdx + 1;
                while (pStart < beforeFrag)
                {
                    int ampIdx = line.IndexOf('&', pStart, beforeFrag - pStart);
                    int pEnd = (ampIdx >= 0) ? ampIdx : beforeFrag;
                    if (pEnd > pStart)
                    {
                        int eqIdx = line.IndexOf('=', pStart, pEnd - pStart);
                        if (eqIdx > pStart)
                        {
                            AddSpan(spans, len, pStart, eqIdx - pStart, YamlTokenKind.Key);
                            AddSpan(spans, len, eqIdx, 1, YamlTokenKind.Punct);
                            int valStart = eqIdx + 1;
                            if (valStart < pEnd)
                            {
                                string val = line.Substring(valStart, pEnd - valStart);
                                if (IsBoolOrNullToken(val))
                                {
                                    AddSpan(spans, len, valStart, pEnd - valStart, YamlTokenKind.BoolNull);
                                }
                                else if (IsNumberOrIpToken(val))
                                {
                                    AddSpan(spans, len, valStart, pEnd - valStart, YamlTokenKind.Number);
                                }
                            }
                        }
                        else
                        {
                            AddSpan(spans, len, pStart, pEnd - pStart, YamlTokenKind.Key);
                        }
                    }
                    if (ampIdx >= 0)
                    {
                        AddSpan(spans, len, ampIdx, 1, YamlTokenKind.Punct);
                        pStart = ampIdx + 1;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            if (fragIdx >= 0)
            {
                AddSpan(spans, len, fragIdx, len - fragIdx, YamlTokenKind.String);
            }
        }

        public static List<YamlHighlightSpan> TokenizeYamlLine(string line)
        {
            var spans = new List<YamlHighlightSpan>();
            if (string.IsNullOrEmpty(line)) return spans;

            int len = line.Length;
            int idx = 0;
            while (idx < len && (line[idx] == ' ' || line[idx] == '\t')) idx++;
            if (idx >= len) return spans;

            if (line[idx] == '#')
            {
                AddSpan(spans, len, idx, len - idx, YamlTokenKind.Comment);
                return spans;
            }

            if (idx == 0 && (line.TrimEnd() == "---" || line.TrimEnd() == "..."))
            {
                AddSpan(spans, len, 0, len, YamlTokenKind.Punct);
                return spans;
            }

            Match uriMatch = Regex.Match(line.Substring(idx), @"^[A-Za-z][A-Za-z0-9+.-]*://");
            if (uriMatch.Success)
            {
                TokenizeUriLine(spans, line, idx, uriMatch.Length);
                return spans;
            }

            int commentStart = FindInlineCommentStart(line, idx);
            int codeEnd = (commentStart >= 0) ? commentStart : len;

            int cursor = idx;
            // Leading YAML sequence item dash
            if (cursor < codeEnd && line[cursor] == '-' && (cursor + 1 == codeEnd || line[cursor + 1] == ' ' || line[cursor + 1] == '\t'))
            {
                AddSpan(spans, len, cursor, 1, YamlTokenKind.Punct);
                cursor++;
                while (cursor < codeEnd && (line[cursor] == ' ' || line[cursor] == '\t')) cursor++;
            }

            // Detect mapping key before unquoted colon
            bool matchedKey = false;
            if (cursor < codeEnd && (line[cursor] == '"' || line[cursor] == '\''))
            {
                int qEnd = FindQuotedEnd(line, cursor);
                int j = qEnd;
                while (j < codeEnd && (line[j] == ' ' || line[j] == '\t')) j++;
                if (j < codeEnd && line[j] == ':' && (j + 1 == codeEnd || line[j + 1] == ' ' || line[j + 1] == '\t'))
                {
                    AddSpan(spans, len, cursor, qEnd - cursor, YamlTokenKind.Key);
                    AddSpan(spans, len, j, 1, YamlTokenKind.Punct);
                    cursor = j + 1;
                    matchedKey = true;
                }
            }
            else if (cursor < codeEnd)
            {
                int colonIdx = FindUnquotedColon(line, cursor, codeEnd);
                if (colonIdx > cursor)
                {
                    int keyEnd = colonIdx;
                    while (keyEnd > cursor && (line[keyEnd - 1] == ' ' || line[keyEnd - 1] == '\t')) keyEnd--;
                    if (keyEnd > cursor)
                    {
                        string keyText = line.Substring(cursor, keyEnd - cursor);
                        bool isOverride = keyText.StartsWith("+", StringComparison.Ordinal)
                            || keyText.EndsWith("+", StringComparison.Ordinal)
                            || keyText.EndsWith("!", StringComparison.Ordinal);
                        AddSpan(spans, len, cursor, keyEnd - cursor, isOverride ? YamlTokenKind.OverrideKey : YamlTokenKind.Key);
                        AddSpan(spans, len, colonIdx, 1, YamlTokenKind.Punct);
                        cursor = colonIdx + 1;
                        matchedKey = true;
                    }
                }
            }

            if (matchedKey)
            {
                TokenizeValueRegion(spans, line, cursor, codeEnd);
            }
            else
            {
                TokenizeValueRegion(spans, line, cursor, codeEnd);
            }

            if (commentStart >= 0)
            {
                AddSpan(spans, len, commentStart, len - commentStart, YamlTokenKind.Comment);
            }

            return spans;
        }

        private sealed class BadgeTitleLabel : Control
        {
            private readonly string _prefix;
            private string _badgeName;
            private BadgeKind _badgeKind;
            private readonly Font _font;
            private readonly Color _foreColor;
            private readonly Color _backColor;

            public BadgeTitleLabel(string prefix, string badgeName, BadgeKind badgeKind, Font font, Color foreColor, Color backColor)
            {
                _prefix = prefix ?? "";
                _badgeName = badgeName ?? "";
                _badgeKind = badgeKind;
                _font = font;
                _foreColor = foreColor;
                _backColor = backColor;
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.TabStop = false;
            }

            public void UpdateBadge(string badgeSourceName)
            {
                string src = badgeSourceName ?? "";
                string clean = NodeBadgeHelper.CleanNodeName(src);
                if (string.IsNullOrEmpty(clean)) clean = src.Trim();
                _badgeKind = NodeBadgeHelper.DetectKind(src, "NODE");
                _badgeName = clean;
                this.Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(_backColor);

                int x = 0;
                TextFormatFlags baseFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                if (!string.IsNullOrEmpty(_prefix))
                {
                    Size sz = TextRenderer.MeasureText(g, _prefix, _font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    TextRenderer.DrawText(g, _prefix, _font, new Rectangle(x, 0, Math.Min(sz.Width + 2, this.Width), this.Height), _foreColor, baseFlags);
                    x += sz.Width + 6;
                }

                float badgeSize = 16f;
                if (x + badgeSize < this.Width)
                {
                    float by = (this.Height - badgeSize) / 2f;
                    NodeBadgeHelper.DrawBadge(g, x, by, badgeSize, _badgeKind);
                    x += (int)badgeSize + 6;
                }

                if (x < this.Width && !string.IsNullOrEmpty(_badgeName))
                {
                    TextRenderer.DrawText(
                        g,
                        _badgeName,
                        _font,
                        new Rectangle(x, 0, Math.Max(10, this.Width - x), this.Height),
                        _foreColor,
                        baseFlags | TextFormatFlags.EndEllipsis);
                }
            }
        }

        private sealed class FlagPickerButton : Control
        {
            private bool _hover = false;
            private bool _pressed = false;
            private readonly Font _fontZh;
            private readonly Font _fontEn;

            public FlagPickerButton(Font fontBtn)
            {
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.Cursor = Cursors.Hand;
                this.Name = "btnFlagPicker";
                _fontZh = new Font(fontBtn.FontFamily, fontBtn.Size, FontStyle.Bold, GraphicsUnit.Point);
                _fontEn = new Font(fontBtn.FontFamily, Math.Max(6.75f, fontBtn.Size - 1.25f), FontStyle.Regular, GraphicsUnit.Point);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { _fontZh.Dispose(); } catch { }
                    try { _fontEn.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }

            protected override void OnMouseEnter(EventArgs e) { _hover = true; this.Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; this.Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; this.Invalidate(); } base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { if (_pressed) { _pressed = false; this.Invalidate(); } base.OnMouseUp(e); }

            private static System.Drawing.Drawing2D.GraphicsPath RoundPath(RectangleF r, float radius)
            {
                var p = new System.Drawing.Drawing2D.GraphicsPath();
                float d = radius * 2f;
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                return p;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(this.Parent != null ? this.Parent.BackColor : Theme.ColorBg);

                float shOff = 2.5f;
                float pressOff = _pressed ? 1.5f : 0f;
                Color fill = !this.Enabled
                    ? Color.FromArgb(170, 176, 182)
                    : (_hover ? Theme.ColorPrimaryHover : Theme.ColorPrimary);
                Color shadowCol = this.Enabled ? Color.FromArgb(32, 28, 48) : Color.FromArgb(60, 32, 28, 48);

                RectangleF shadowRect = new RectangleF(0.5f, shOff + 0.5f, this.Width - 2f, this.Height - shOff - 1.5f);
                RectangleF bodyRect = new RectangleF(0.5f, 0.5f + pressOff, this.Width - 2f, this.Height - shOff - 1.5f);

                using (var sp = RoundPath(shadowRect, 8f))
                using (var sb = new SolidBrush(shadowCol))
                {
                    g.FillPath(sb, sp);
                }
                using (var bp = RoundPath(bodyRect, 8f))
                using (var bb = new SolidBrush(fill))
                {
                    g.FillPath(bb, bp);
                }

                float badgeSize = 16f;
                float bx = bodyRect.X + 12f;
                float by = bodyRect.Y + (bodyRect.Height - badgeSize) / 2f;
                NodeBadgeHelper.DrawBadge(g, bx, by, badgeSize, BadgeKind.UnitedStates);

                int textX = (int)(bx + badgeSize + 8f);
                int textW = Math.Max(20, (int)bodyRect.Right - textX - 8);
                int row1Y = (int)bodyRect.Y + 4;
                int row2Y = (int)bodyRect.Y + (int)(bodyRect.Height / 2f) - 1;
                TextRenderer.DrawText(g, "旗帜", _fontZh, new Rectangle(textX, row1Y, textW, 16), Color.White, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(g, "Flag", _fontEn, new Rectangle(textX, row2Y, textW, 15), Color.FromArgb(232, 238, 244), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }

        internal sealed class FlagPickerPopupControl : Control
        {
            private const int Cols = 6;
            private const int Rows = 5;
            private const int CellW = 48;
            private const int CellH = 42;
            private const int Pad = 6;
            private const int FooterH = 24;

            private int _hoverIdx = -1;
            private readonly Font _fontCode;
            private readonly Font _fontFooter;
            public event Action<EmojiBadgeCatalogItem> ItemPicked;

            public FlagPickerPopupControl()
            {
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.Cursor = Cursors.Hand;
                this.BackColor = Color.White;
                this.Size = new Size(Cols * CellW + Pad * 2, Rows * CellH + Pad * 2 + FooterH);
                _fontCode = DpiFont.Get("Consolas", 7.25f, FontStyle.Bold);
                _fontFooter = DpiFont.Get("Microsoft YaHei UI", 7.5f, FontStyle.Regular);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { _fontCode.Dispose(); } catch { }
                    try { _fontFooter.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }

            private int HitTestCell(Point pt)
            {
                int gx = pt.X - Pad;
                int gy = pt.Y - Pad;
                if (gx < 0 || gy < 0 || gx >= Cols * CellW || gy >= Rows * CellH) return -1;
                int col = gx / CellW;
                int row = gy / CellH;
                int idx = row * Cols + col;
                return (idx >= 0 && idx < NodeBadgeHelper.FlagPickerItems.Length) ? idx : -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                int idx = HitTestCell(e.Location);
                if (idx != _hoverIdx)
                {
                    _hoverIdx = idx;
                    this.Invalidate();
                }
                base.OnMouseMove(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                if (_hoverIdx != -1)
                {
                    _hoverIdx = -1;
                    this.Invalidate();
                }
                base.OnMouseLeave(e);
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    int idx = HitTestCell(e.Location);
                    if (idx >= 0 && idx < NodeBadgeHelper.FlagPickerItems.Length && ItemPicked != null)
                    {
                        ItemPicked(NodeBadgeHelper.FlagPickerItems[idx]);
                    }
                }
                base.OnMouseClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.White);

                Color hoverBg = ColorTranslator.FromHtml("#EAE5DA");
                Color borderCol = Theme.ColorPanelBorder;
                Color footerBg = ColorTranslator.FromHtml("#F5F3EE");
                Color mutedCol = ColorTranslator.FromHtml("#6B727A");

                var items = NodeBadgeHelper.FlagPickerItems;
                using (SolidBrush hBrush = new SolidBrush(hoverBg))
                using (Pen hPen = new Pen(ColorTranslator.FromHtml("#D1CCC0"), 1f))
                {
                    for (int i = 0; i < items.Length && i < Cols * Rows; i++)
                    {
                        int col = i % Cols;
                        int row = i / Cols;
                        Rectangle cell = new Rectangle(Pad + col * CellW, Pad + row * CellH, CellW, CellH);
                        if (i == _hoverIdx)
                        {
                            Rectangle hr = new Rectangle(cell.X + 2, cell.Y + 2, cell.Width - 4, cell.Height - 4);
                            using (var hp = new System.Drawing.Drawing2D.GraphicsPath())
                            {
                                float d = 10f;
                                hp.AddArc(hr.X, hr.Y, d, d, 180, 90);
                                hp.AddArc(hr.Right - d, hr.Y, d, d, 270, 90);
                                hp.AddArc(hr.Right - d, hr.Bottom - d, d, d, 0, 90);
                                hp.AddArc(hr.X, hr.Bottom - d, d, d, 90, 90);
                                hp.CloseFigure();
                                g.FillPath(hBrush, hp);
                                g.DrawPath(hPen, hp);
                            }
                        }

                        float bSize = 16f;
                        float bx = cell.X + (cell.Width - bSize) / 2f;
                        float by = cell.Y + 7f;
                        NodeBadgeHelper.DrawBadge(g, bx, by, bSize, items[i].Kind);

                        TextRenderer.DrawText(
                            g,
                            items[i].Code,
                            _fontCode,
                            new Rectangle(cell.X, cell.Y + 25, cell.Width, 14),
                            Theme.ColorText,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    }
                }

                Rectangle footerRect = new Rectangle(0, this.Height - FooterH, this.Width, FooterH);
                using (SolidBrush fb = new SolidBrush(footerBg))
                using (Pen fp = new Pen(borderCol, 1f))
                {
                    g.FillRectangle(fb, footerRect);
                    g.DrawLine(fp, 0, footerRect.Y, this.Width, footerRect.Y);
                }

                string footerText = "点击设置 name: 图标 / Click to set name: icon";
                if (_hoverIdx >= 0 && _hoverIdx < items.Length)
                {
                    EmojiBadgeCatalogItem hi = items[_hoverIdx];
                    footerText = hi.LabelZh + " / " + hi.LabelEn + " (" + hi.Code + ")";
                }
                TextRenderer.DrawText(
                    g,
                    footerText,
                    _fontFooter,
                    new Rectangle(8, footerRect.Y, this.Width - 16, footerRect.Height),
                    mutedCol,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

                using (Pen bp = new Pen(borderCol, 1f))
                {
                    g.DrawRectangle(bp, 0, 0, this.Width - 1, this.Height - 1);
                }
            }
        }

        public static string ApplyEmojiToNameLineText(string yamlText, string emoji, out string updatedNodeName)
        {
            updatedNodeName = "";
            if (string.IsNullOrEmpty(yamlText) || string.IsNullOrEmpty(emoji)) return null;

            string normalized = NormalizeToLf(yamlText);
            string[] lines = normalized.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                Match m = Regex.Match(lines[i], @"^([ \t]*name[ \t]*:[ \t]*)(.*)$");
                if (!m.Success) continue;

                string prefix = m.Groups[1].Value;
                string rawVal = m.Groups[2].Value;
                string trimmedRight = rawVal.TrimEnd();
                string quote = "";
                string trailingComment = "";
                string inner = trimmedRight;

                if (trimmedRight.Length >= 2 && (trimmedRight[0] == '"' || trimmedRight[0] == '\''))
                {
                    char q = trimmedRight[0];
                    int closeIdx = -1;
                    for (int k = 1; k < trimmedRight.Length; k++)
                    {
                        if (q == '"' && trimmedRight[k] == '\\' && k + 1 < trimmedRight.Length) { k++; continue; }
                        if (trimmedRight[k] == q)
                        {
                            if (q == '\'' && k + 1 < trimmedRight.Length && trimmedRight[k + 1] == '\'') { k++; continue; }
                            closeIdx = k;
                            break;
                        }
                    }
                    if (closeIdx > 0)
                    {
                        quote = q.ToString();
                        inner = trimmedRight.Substring(1, closeIdx - 1);
                        trailingComment = trimmedRight.Substring(closeIdx + 1);
                    }
                }
                else
                {
                    int hashIdx = FindInlineCommentStart(trimmedRight, 0);
                    if (hashIdx >= 0)
                    {
                        trailingComment = trimmedRight.Substring(hashIdx);
                        inner = trimmedRight.Substring(0, hashIdx).TrimEnd();
                    }
                }

                string innerTrim = inner.TrimStart();
                int eLen;
                BadgeKind eKind;
                if (NodeBadgeHelper.TryParseEmojiBadge(innerTrim, 0, out eLen, out eKind))
                {
                    innerTrim = innerTrim.Substring(eLen).TrimStart();
                }

                string newInner = string.IsNullOrEmpty(innerTrim) ? emoji : (emoji + " " + innerTrim);
                updatedNodeName = newInner;
                lines[i] = prefix + quote + newInner + quote + (string.IsNullOrEmpty(trailingComment) ? "" : trailingComment);
                return string.Join("\n", lines);
            }

            return null;
        }

        internal sealed class YamlRichTextBox : RichTextBox
        {
            public event EventHandler ViewportChanged;
            public Action OnPlainPasteRequested;
            public bool HasOverlayBadges { get; private set; }
            public string PlaceholderText { get; set; }
            private bool _wasEmpty = true;
            private static readonly Color ColPlaceholder = ColorTranslator.FromHtml("#9CA2AA");

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    if (_msftEditHandle == IntPtr.Zero)
                    {
                        string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
                        string msftFull = !string.IsNullOrEmpty(sysDir) ? Path.Combine(sysDir, "msftedit.dll") : "";
                        _msftEditHandle = LoadLibrary((!string.IsNullOrEmpty(msftFull) && File.Exists(msftFull)) ? msftFull : "msftedit.dll");
                    }
                    if (_msftEditHandle != IntPtr.Zero)
                    {
                        cp.ClassName = "RICHEDIT50W";
                    }
                    return cp;
                }
            }

            public YamlRichTextBox()
            {
                this.DetectUrls = false;
                this.AcceptsTab = true;
                this.WordWrap = false;
                this.BorderStyle = BorderStyle.None;
                this.ScrollBars = RichTextBoxScrollBars.Both;
                this.HideSelection = false;
                this.BackColor = ColEditorBg;
                this.ForeColor = ColPlain;
                this.MaxLength = 0;
            }

            private static bool ContainsOverlayBadges(string text)
            {
                if (string.IsNullOrEmpty(text)) return false;
                for (int i = 0; i < text.Length; i++)
                {
                    if (text[i] == '\uD83C')
                    {
                        int charLen;
                        BadgeKind kind;
                        if (NodeBadgeHelper.TryParseEmojiBadge(text, i, out charLen, out kind))
                        {
                            return true;
                        }
                    }
                }
                return false;
            }

            public void RefreshOverlayState(bool repaintNow)
            {
                HasOverlayBadges = ContainsOverlayBadges(this.Text);
                if (repaintNow && HasOverlayBadges && this.IsHandleCreated && !this.IsDisposed)
                {
                    DrawOverlayBadgesToWindow();
                }
            }

            private int MeasureLineHeightSafe()
            {
                int fallback = Math.Max(15, (int)Math.Ceiling(this.Font.GetHeight()));
                try
                {
                    int c0 = this.GetFirstCharIndexFromLine(0);
                    int c1 = this.GetFirstCharIndexFromLine(1);
                    if (c0 >= 0 && c1 > c0)
                    {
                        int y0 = this.GetPositionFromCharIndex(c0).Y;
                        int y1 = this.GetPositionFromCharIndex(c1).Y;
                        if (y1 > y0 && y1 - y0 < fallback * 3) return y1 - y0;
                    }
                }
                catch { }
                return fallback;
            }

            private static Color BlendSelectionColor(Color baseCol, Color hiCol, float alpha)
            {
                int r = (int)Math.Round(baseCol.R * (1f - alpha) + hiCol.R * alpha);
                int g = (int)Math.Round(baseCol.G * (1f - alpha) + hiCol.G * alpha);
                int b = (int)Math.Round(baseCol.B * (1f - alpha) + hiCol.B * alpha);
                return Color.FromArgb(Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b)));
            }

            private void DrawOverlayBadges(Graphics g)
            {
                if (!HasOverlayBadges || this.IsDisposed || !this.IsHandleCreated) return;
                string text = this.Text ?? "";
                if (text.Length == 0) return;

                Rectangle clientRect = this.ClientRectangle;
                if (clientRect.Width <= 0 || clientRect.Height <= 0) return;

                int totalLines = CountLines(text);
                int firstChar = this.GetCharIndexFromPosition(new Point(1, 1));
                int firstLine = this.GetLineFromCharIndex(firstChar);
                if (firstLine < 0) firstLine = 0;

                int lastChar = this.GetCharIndexFromPosition(new Point(1, Math.Max(2, clientRect.Height - 1)));
                int lastLine = this.GetLineFromCharIndex(lastChar) + 1;
                if (lastLine >= totalLines) lastLine = totalLines - 1;

                int lineHeight = MeasureLineHeightSafe();
                int selStart = this.SelectionStart;
                int selEnd = selStart + this.SelectionLength;
                bool hasFocus = this.Focused;
                // RICHEDIT50W on Win10/11 renders focused selection as ~39% Highlight alpha blend over editor bg
                Color selBg = hasFocus
                    ? BlendSelectionColor(ColEditorBg, SystemColors.Highlight, 0.392f)
                    : Color.FromArgb(204, 213, 226);

                System.Drawing.Drawing2D.GraphicsState state = g.Save();
                try
                {
                    g.SetClip(clientRect, System.Drawing.Drawing2D.CombineMode.Intersect);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

                    using (SolidBrush normalBrush = new SolidBrush(ColEditorBg))
                    using (SolidBrush selBrush = new SolidBrush(selBg))
                    {
                        for (int lineIdx = firstLine; lineIdx <= lastLine; lineIdx++)
                        {
                            int lineStart = this.GetFirstCharIndexFromLine(lineIdx);
                            if (lineStart < 0 || lineStart >= text.Length) continue;

                            int lineEnd = text.IndexOf('\n', lineStart);
                            if (lineEnd < 0) lineEnd = text.Length;
                            if (lineEnd > lineStart && text[lineEnd - 1] == '\r') lineEnd--;
                            if (lineEnd <= lineStart) continue;

                            // Quick check before scanning character positions
                            bool hasMarker = false;
                            for (int k = lineStart; k < lineEnd; k++)
                            {
                                if (text[k] == '\uD83C') { hasMarker = true; break; }
                            }
                            if (!hasMarker) continue;

                            for (int absIdx = lineStart; absIdx < lineEnd; absIdx++)
                            {
                                if (text[absIdx] != '\uD83C') continue;
                                int charLen;
                                BadgeKind kind;
                                if (!NodeBadgeHelper.TryParseEmojiBadge(text, absIdx, out charLen, out kind)) continue;

                                Point ptStart = this.GetPositionFromCharIndex(absIdx);
                                if (ptStart.Y + lineHeight < 0) continue;
                                if (ptStart.Y > clientRect.Height) return;

                                int nextIdx = absIdx + charLen;
                                int fallbackW = (int)Math.Ceiling(lineHeight * (charLen >= 4 ? 1.1f : 0.95f));
                                int spanW = fallbackW;
                                if (nextIdx < text.Length && text[nextIdx] != '\n' && text[nextIdx] != '\r')
                                {
                                    Point ptEnd = this.GetPositionFromCharIndex(nextIdx);
                                    if (ptEnd.Y == ptStart.Y && ptEnd.X > ptStart.X)
                                    {
                                        spanW = ptEnd.X - ptStart.X;
                                    }
                                }
                                int minW = Math.Max(12, lineHeight - 2);
                                int maxW = lineHeight * 2;
                                if (spanW < minW) spanW = minW;
                                if (spanW > maxW) spanW = maxW;

                                if (ptStart.X + spanW < 0 || ptStart.X > clientRect.Width)
                                {
                                    absIdx += charLen - 1;
                                    continue;
                                }

                                bool isSelected = (selEnd > selStart && absIdx < selEnd && nextIdx > selStart);
                                Rectangle eraseRect = new Rectangle(ptStart.X, ptStart.Y, spanW, lineHeight);
                                g.FillRectangle(isSelected ? selBrush : normalBrush, eraseRect);

                                float badgeSize = Math.Max(11f, Math.Min(lineHeight - 3f, spanW - 1.5f));
                                float bx = ptStart.X + (spanW - badgeSize) / 2f;
                                float by = ptStart.Y + (lineHeight - badgeSize) / 2f + 0.5f;
                                NodeBadgeHelper.DrawBadge(g, bx, by, badgeSize, kind);

                                absIdx += charLen - 1;
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    g.Restore(state);
                }
            }

            public void DrawOverlayBadgesToWindow()
            {
                if (!HasOverlayBadges || this.IsDisposed || !this.IsHandleCreated) return;
                bool hidCaret = false;
                try
                {
                    if (this.Focused)
                    {
                        hidCaret = HideCaret(this.Handle);
                    }
                    using (Graphics g = Graphics.FromHwnd(this.Handle))
                    {
                        DrawOverlayBadges(g);
                    }
                }
                catch { }
                finally
                {
                    if (hidCaret)
                    {
                        try { ShowCaret(this.Handle); } catch { }
                    }
                }
            }

            private void DrawPlaceholder(Graphics g)
            {
                if (string.IsNullOrEmpty(PlaceholderText) || !string.IsNullOrEmpty(this.Text)) return;
                Rectangle rect = new Rectangle(6, 2, Math.Max(20, this.ClientSize.Width - 10), Math.Max(18, this.ClientSize.Height - 4));
                using (Font fPh = DpiFont.Get("Microsoft YaHei UI", 8.5f, FontStyle.Regular))
                {
                    TextRenderer.DrawText(
                        g,
                        PlaceholderText,
                        fPh,
                        rect,
                        ColPlaceholder,
                        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                }
            }

            public void EnsurePlaceholderPainted()
            {
                if (string.IsNullOrEmpty(PlaceholderText) || !string.IsNullOrEmpty(this.Text) || this.IsDisposed || !this.IsHandleCreated) return;
                DrawPlaceholderToWindow();
            }

            private void DrawPlaceholderToWindow()
            {
                if (string.IsNullOrEmpty(PlaceholderText) || !string.IsNullOrEmpty(this.Text) || this.IsDisposed || !this.IsHandleCreated) return;
                bool hidCaret = false;
                try
                {
                    if (this.Focused) hidCaret = HideCaret(this.Handle);
                    using (Graphics g = Graphics.FromHwnd(this.Handle))
                    {
                        DrawPlaceholder(g);
                    }
                }
                catch { }
                finally
                {
                    if (hidCaret)
                    {
                        try { ShowCaret(this.Handle); } catch { }
                    }
                }
            }

            protected override void OnTextChanged(EventArgs e)
            {
                bool isEmpty = string.IsNullOrEmpty(this.Text);
                HasOverlayBadges = !isEmpty && ContainsOverlayBadges(this.Text);
                if (isEmpty != _wasEmpty)
                {
                    _wasEmpty = isEmpty;
                    if (this.IsHandleCreated && !this.IsDisposed) this.Invalidate();
                }
                base.OnTextChanged(e);
            }

            protected override void OnSelectionChanged(EventArgs e)
            {
                base.OnSelectionChanged(e);
                if (HasOverlayBadges && this.IsHandleCreated && !this.IsDisposed)
                {
                    DrawOverlayBadgesToWindow();
                }
            }

            private void RaiseViewportChanged()
            {
                if (ViewportChanged != null)
                {
                    ViewportChanged(this, EventArgs.Empty);
                }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_PASTE)
                {
                    if (!this.ReadOnly && OnPlainPasteRequested != null)
                    {
                        OnPlainPasteRequested();
                    }
                    return;
                }
                base.WndProc(ref m);
                if (m.Msg == WM_PAINT)
                {
                    if (this.IsHandleCreated)
                    {
                        if (HasOverlayBadges) DrawOverlayBadgesToWindow();
                        else if (string.IsNullOrEmpty(this.Text) && !string.IsNullOrEmpty(PlaceholderText)) DrawPlaceholderToWindow();
                    }
                }
                else if (m.Msg == WM_PRINTCLIENT)
                {
                    if (m.WParam != IntPtr.Zero && this.IsHandleCreated)
                    {
                        try
                        {
                            using (Graphics g = Graphics.FromHdc(m.WParam))
                            {
                                if (HasOverlayBadges) DrawOverlayBadges(g);
                                else if (string.IsNullOrEmpty(this.Text) && !string.IsNullOrEmpty(PlaceholderText)) DrawPlaceholder(g);
                            }
                        }
                        catch { }
                    }
                }
                else if (m.Msg == WM_SETFOCUS || m.Msg == WM_KILLFOCUS)
                {
                    if (this.IsHandleCreated && string.IsNullOrEmpty(this.Text) && !string.IsNullOrEmpty(PlaceholderText))
                    {
                        DrawPlaceholderToWindow();
                    }
                }
                else if (m.Msg == WM_VSCROLL || m.Msg == WM_HSCROLL || m.Msg == WM_MOUSEWHEEL ||
                         m.Msg == WM_SIZE || m.Msg == WM_KEYUP || m.Msg == WM_LBUTTONUP)
                {
                    RaiseViewportChanged();
                    if (this.IsHandleCreated)
                    {
                        if (HasOverlayBadges) DrawOverlayBadgesToWindow();
                        else if (string.IsNullOrEmpty(this.Text) && !string.IsNullOrEmpty(PlaceholderText)) DrawPlaceholderToWindow();
                    }
                }
                else if (m.Msg == WM_MOUSEMOVE)
                {
                    bool leftDown = (m.WParam.ToInt64() & 0x0001) != 0 || (Control.MouseButtons & MouseButtons.Left) != 0;
                    if (leftDown && HasOverlayBadges && this.IsHandleCreated)
                    {
                        DrawOverlayBadgesToWindow();
                    }
                }
            }
        }

        internal sealed class LineNumberGutter : Control
        {
            private readonly YamlRichTextBox _editor;
            private readonly Font _numFont;
            private readonly Font _numFontBold;
            private readonly int _minWidth;

            public LineNumberGutter(YamlRichTextBox editor, Font baseCodeFont, int minWidth)
            {
                _editor = editor;
                _minWidth = minWidth;
                _numFont = new Font(baseCodeFont.FontFamily, baseCodeFont.Size, FontStyle.Regular, GraphicsUnit.Point);
                _numFontBold = new Font(baseCodeFont.FontFamily, baseCodeFont.Size, FontStyle.Bold, GraphicsUnit.Point);
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.BackColor = ColGutterBg;
                this.Width = Math.Max(_minWidth, 34);
                this.TabStop = false;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    if (_numFont != null) { try { _numFont.Dispose(); } catch { } }
                    if (_numFontBold != null) { try { _numFontBold.Dispose(); } catch { } }
                }
                base.Dispose(disposing);
            }

            public void UpdateWidthForLineCount(int lineCount)
            {
                int digits = Math.Max(2, lineCount.ToString().Length);
                int desired = Math.Max(_minWidth, 16 + digits * 8);
                if (this.Width != desired)
                {
                    this.Width = desired;
                }
            }

            private int MeasureLineHeight()
            {
                if (_editor != null && _editor.IsHandleCreated)
                {
                    int c0 = _editor.GetFirstCharIndexFromLine(0);
                    int c1 = _editor.GetFirstCharIndexFromLine(1);
                    if (c0 >= 0 && c1 > c0)
                    {
                        int y0 = _editor.GetPositionFromCharIndex(c0).Y;
                        int y1 = _editor.GetPositionFromCharIndex(c1).Y;
                        if (y1 > y0) return y1 - y0;
                    }
                }
                return Math.Max(14, (int)Math.Ceiling(_numFont.GetHeight()));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(ColGutterBg);

                if (_editor == null || _editor.IsDisposed || !_editor.IsHandleCreated)
                {
                    using (Pen bp = new Pen(ColGutterBorder, 1f))
                    {
                        g.DrawLine(bp, this.Width - 1, 0, this.Width - 1, this.Height);
                    }
                    return;
                }

                string text = _editor.Text ?? "";
                int totalLines = 1;
                for (int i = 0; i < text.Length; i++)
                {
                    if (text[i] == '\n') totalLines++;
                }

                int firstChar = _editor.GetCharIndexFromPosition(new Point(1, 1));
                int firstLine = _editor.GetLineFromCharIndex(firstChar);
                if (firstLine < 0) firstLine = 0;

                int lastChar = _editor.GetCharIndexFromPosition(new Point(1, Math.Max(2, _editor.ClientSize.Height - 1)));
                int lastLine = _editor.GetLineFromCharIndex(lastChar) + 1;
                if (lastLine >= totalLines) lastLine = totalLines - 1;

                int activeLine = _editor.GetLineFromCharIndex(Math.Min(_editor.SelectionStart, text.Length));
                int lineHeight = MeasureLineHeight();
                int rowCount = lastLine - firstLine + 1;
                if (rowCount <= 0) return;

                int[] rowYs = new int[rowCount + 1];
                int prevY = int.MinValue;
                for (int r = 0; r <= rowCount; r++)
                {
                    int line = firstLine + r;
                    int y;
                    if (line < totalLines)
                    {
                        int charIdx = _editor.GetFirstCharIndexFromLine(line);
                        if (charIdx >= 0)
                        {
                            y = _editor.GetPositionFromCharIndex(charIdx).Y;
                            if (r > 0 && y <= prevY) y = prevY + lineHeight;
                        }
                        else
                        {
                            y = (prevY != int.MinValue) ? (prevY + lineHeight) : 0;
                        }
                    }
                    else
                    {
                        y = (prevY != int.MinValue) ? (prevY + lineHeight) : 0;
                    }
                    rowYs[r] = y;
                    prevY = y;
                }

                using (SolidBrush activeBg = new SolidBrush(ColActiveLineBg))
                using (SolidBrush activeBar = new SolidBrush(ColActiveLineBar))
                {
                    for (int r = 0; r < rowCount; r++)
                    {
                        int line = firstLine + r;
                        int y = rowYs[r];
                        int nextY = rowYs[r + 1];
                        int rowH = (nextY > y) ? (nextY - y) : lineHeight;

                        if (y + rowH < 0) continue;
                        if (y > this.Height) break;

                        bool isActive = (line == activeLine);
                        if (isActive)
                        {
                            g.FillRectangle(activeBg, 0, y, this.Width - 1, rowH);
                            g.FillRectangle(activeBar, 0, y, 2, rowH);
                        }

                        Rectangle numRect = new Rectangle(4, y, this.Width - 11, rowH);
                        TextRenderer.DrawText(
                            g,
                            (line + 1).ToString(),
                            isActive ? _numFontBold : _numFont,
                            numRect,
                            isActive ? ColActiveLineNum : ColLineNum,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    }
                }

                using (Pen borderPen = new Pen(ColGutterBorder, 1f))
                {
                    g.DrawLine(borderPen, this.Width - 1, 0, this.Width - 1, this.Height);
                }
            }
        }

        internal sealed class UndoEntry
        {
            public string Text;
            public int SelStart;
            public int SelLength;

            public UndoEntry(string text, int selStart, int selLength)
            {
                Text = text ?? "";
                SelStart = selStart;
                SelLength = selLength;
            }
        }

        internal sealed class TextUndoStack
        {
            private const int MaxDepth = 80;
            private readonly List<UndoEntry> _undo = new List<UndoEntry>();
            private readonly List<UndoEntry> _redo = new List<UndoEntry>();

            public void Clear()
            {
                _undo.Clear();
                _redo.Clear();
            }

            public void Record(string text, int selStart, int selLength)
            {
                string val = text ?? "";
                if (_undo.Count > 0 && string.Equals(_undo[_undo.Count - 1].Text, val, StringComparison.Ordinal))
                {
                    _undo[_undo.Count - 1].SelStart = selStart;
                    _undo[_undo.Count - 1].SelLength = selLength;
                    return;
                }
                _undo.Add(new UndoEntry(val, selStart, selLength));
                if (_undo.Count > MaxDepth)
                {
                    _undo.RemoveAt(0);
                }
                _redo.Clear();
            }

            public UndoEntry Undo(string currentText, int curStart, int curLen)
            {
                if (_undo.Count == 0) return null;
                string curVal = currentText ?? "";
                UndoEntry target = _undo[_undo.Count - 1];
                _undo.RemoveAt(_undo.Count - 1);

                if (string.Equals(target.Text, curVal, StringComparison.Ordinal))
                {
                    if (_undo.Count == 0)
                    {
                        _undo.Add(target);
                        return null;
                    }
                    target = _undo[_undo.Count - 1];
                    _undo.RemoveAt(_undo.Count - 1);
                }

                _redo.Add(new UndoEntry(curVal, curStart, curLen));
                return target;
            }

            public UndoEntry Redo(string currentText, int curStart, int curLen)
            {
                if (_redo.Count == 0) return null;
                UndoEntry target = _redo[_redo.Count - 1];
                _redo.RemoveAt(_redo.Count - 1);
                _undo.Add(new UndoEntry(currentText ?? "", curStart, curLen));
                if (_undo.Count > MaxDepth)
                {
                    _undo.RemoveAt(0);
                }
                return target;
            }
        }

        internal static int CountLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return 1;
            int count = 1;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n') count++;
            }
            return count;
        }

        internal static void ApplySyntaxHighlighting(YamlRichTextBox rtb, Font emojiFont, bool forceAll)
        {
            if (rtb == null || rtb.IsDisposed || !rtb.IsHandleCreated) return;
            string text = rtb.Text ?? "";
            if (text.Length == 0) return;

            int savedStart = rtb.SelectionStart;
            int savedLen = rtb.SelectionLength;
            NativePoint scrollPos = new NativePoint();
            SendMessage(rtb.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref scrollPos);
            IntPtr eventMask = SendMessage(rtb.Handle, EM_GETEVENTMASK, IntPtr.Zero, IntPtr.Zero);

            SendMessage(rtb.Handle, EM_SETEVENTMASK, IntPtr.Zero, IntPtr.Zero);
            SendMessage(rtb.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try
            {
                int totalLines = CountLines(text);
                int startLine = 0;
                int endLine = totalLines - 1;

                if (!forceAll && totalLines > 350)
                {
                    int cTop = rtb.GetCharIndexFromPosition(new Point(1, 1));
                    int cBot = rtb.GetCharIndexFromPosition(new Point(1, Math.Max(2, rtb.ClientSize.Height - 1)));
                    startLine = Math.Max(0, rtb.GetLineFromCharIndex(cTop) - 20);
                    endLine = Math.Min(totalLines - 1, rtb.GetLineFromCharIndex(cBot) + 30);
                }

                string[] lines = text.Split('\n');
                int rangeStartOffset = 0;
                for (int i = 0; i < startLine && i < lines.Length; i++)
                {
                    rangeStartOffset += lines[i].Length + 1;
                }

                int rangeEndOffset = rangeStartOffset;
                for (int i = startLine; i <= endLine && i < lines.Length; i++)
                {
                    rangeEndOffset += lines[i].Length;
                    if (i < lines.Length - 1) rangeEndOffset++;
                }

                if (rangeEndOffset > rangeStartOffset)
                {
                    rtb.Select(rangeStartOffset, rangeEndOffset - rangeStartOffset);
                    rtb.SelectionColor = ColPlain;
                }

                int offset = rangeStartOffset;
                for (int i = startLine; i <= endLine && i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line.Length > 0)
                    {
                        List<YamlHighlightSpan> spans = TokenizeYamlLine(line);
                        for (int s = 0; s < spans.Count; s++)
                        {
                            YamlHighlightSpan sp = spans[s];
                            if (sp.Kind == YamlTokenKind.Plain) continue;
                            rtb.Select(offset + sp.Start, sp.Length);
                            rtb.SelectionColor = GetTokenColor(sp.Kind);
                        }

                        if (emojiFont != null)
                        {
                            for (int j = 0; j < line.Length; j++)
                            {
                                int eLen;
                                BadgeKind eKind;
                                if (NodeBadgeHelper.TryParseEmojiBadge(line, j, out eLen, out eKind))
                                {
                                    rtb.Select(offset + j, eLen);
                                    rtb.SelectionFont = emojiFont;
                                    j += eLen - 1;
                                }
                                else if (char.IsHighSurrogate(line[j]) && j + 1 < line.Length && char.IsLowSurrogate(line[j + 1]))
                                {
                                    int runLen = 2;
                                    if (j + 3 < line.Length &&
                                        line[j] == '\uD83C' && line[j + 1] >= '\uDDE6' && line[j + 1] <= '\uDDFF' &&
                                        line[j + 2] == '\uD83C' && line[j + 3] >= '\uDDE6' && line[j + 3] <= '\uDDFF')
                                    {
                                        runLen = 4;
                                    }
                                    if (j + runLen < line.Length && line[j + runLen] == '\uFE0F') runLen++;
                                    rtb.Select(offset + j, runLen);
                                    rtb.SelectionFont = emojiFont;
                                    j += runLen - 1;
                                }
                            }
                        }
                    }
                    offset += line.Length + 1;
                }

                int maxLen = text.Length;
                int safeStart = Math.Max(0, Math.Min(savedStart, maxLen));
                int safeLen = Math.Max(0, Math.Min(savedLen, maxLen - safeStart));
                rtb.Select(safeStart, safeLen);
                SendMessage(rtb.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref scrollPos);
            }
            finally
            {
                SendMessage(rtb.Handle, EM_SETEVENTMASK, IntPtr.Zero, eventMask);
                SendMessage(rtb.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                rtb.RefreshOverlayState(false);
                rtb.Invalidate();
            }
        }

        internal static string NormalizeToLf(string s)
        {
            return (s ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
        }

        internal static void SetEditorRedraw(IntPtr handle, bool enabled)
        {
            SendMessage(handle, WM_SETREDRAW, enabled ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
        }

        internal static Color EditorBackgroundColor { get { return ColEditorBg; } }

        public static bool Show(
            IWin32Window owner,
            string title,
            string subtitle,
            string initialContent,
            string templateContent,
            YamlSaveValidator onValidateAndSave,
            bool isWholeBlockMode = false,
            string headerBadgeSource = null)
        {
            Color cBg = Theme.ColorBg;
            Color cBorder = Theme.ColorPanelBorder;
            Color cText = Theme.ColorText;
            Color cSub = ColorTranslator.FromHtml("#6B727A");

            bool saved = false;
            bool isSaving = false;

            using (Form dlg = new Form())
            using (Font fontBase = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Regular))
            using (Font fontTitle = DpiFont.Get("Microsoft YaHei UI", 10f, FontStyle.Bold))
            using (Font fontHint = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Regular))
            using (Font fontBtn = DpiFont.Get("Microsoft YaHei UI", 8.5f, FontStyle.Bold))
            using (Font fontStatus = DpiFont.Get("Consolas", 9f, FontStyle.Regular))
            {
                Icon ownedIcon = null;
                Form ownerForm = owner as Form;
                if (ownerForm != null && ownerForm.Icon != null)
                {
                    dlg.Icon = ownerForm.Icon;
                }
                else
                {
                    try
                    {
                        string exe = Application.ExecutablePath;
                        if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                        {
                            ownedIcon = Icon.ExtractAssociatedIcon(exe);
                            if (ownedIcon != null) dlg.Icon = ownedIcon;
                        }
                    }
                    catch { }
                }

                string rawTitle = string.IsNullOrEmpty(title) ? "YAML 覆写编辑 / YAML Override Editor" : title;
                string cleanedWinTitle = NodeBadgeHelper.CleanNodeName(rawTitle);
                if (string.IsNullOrEmpty(cleanedWinTitle)) cleanedWinTitle = rawTitle;

                dlg.AutoScaleMode = AutoScaleMode.None;
                dlg.Text = cleanedWinTitle;
                dlg.Font = fontBase;
                dlg.FormBorderStyle = FormBorderStyle.Sizable;
                dlg.MaximizeBox = true;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.BackColor = cBg;
                dlg.ClientSize = new Size(680, 470);
                dlg.MinimumSize = new Size(560, 380);
                dlg.KeyPreview = true;

                EventHandler applyTitleTheme = (s, e) =>
                {
                    try
                    {
                        if (dlg.IsHandleCreated && dlg.Handle != IntPtr.Zero)
                        {
                            int bgRef = ColorTranslator.ToWin32(cBg);
                            int textRef = ColorTranslator.ToWin32(cText);
                            int borderRef = ColorTranslator.ToWin32(cBorder);
                            Win32.SetTitleBarColor(dlg.Handle, bgRef, textRef, borderRef);
                            if (dlg.Icon != null)
                            {
                                Win32.SetWindowIcon(dlg.Handle, dlg.Icon.Handle);
                            }
                        }
                    }
                    catch { }
                };
                dlg.HandleCreated += applyTitleTheme;
                dlg.Shown += applyTitleTheme;

                bool hasSubtitle = !string.IsNullOrWhiteSpace(subtitle);
                Panel pnlTop = new Panel
                {
                    Dock = DockStyle.Top,
                    Width = 680,
                    Height = hasSubtitle ? 60 : 42,
                    BackColor = cBg
                };
                Panel topDivider = new Panel
                {
                    Dock = DockStyle.Bottom,
                    Height = 1,
                    BackColor = cBorder
                };
                pnlTop.Controls.Add(topDivider);

                BadgeTitleLabel lblBadgeTitleRef = null;
                string badgePrefixRef = "";
                if (!string.IsNullOrWhiteSpace(headerBadgeSource))
                {
                    string displayTitle = string.IsNullOrEmpty(title) ? "编辑覆写配置 / Edit Override" : title;
                    string prefix = "";
                    string cleanBadgeName = NodeBadgeHelper.CleanNodeName(headerBadgeSource);
                    if (string.IsNullOrEmpty(cleanBadgeName)) cleanBadgeName = headerBadgeSource.Trim();
                    int sepIdx = displayTitle.IndexOf(": ", StringComparison.Ordinal);
                    if (sepIdx >= 0)
                    {
                        prefix = displayTitle.Substring(0, sepIdx + 1);
                    }
                    else
                    {
                        prefix = NodeBadgeHelper.CleanNodeName(displayTitle);
                        if (string.Equals(prefix, cleanBadgeName, StringComparison.Ordinal)) prefix = "";
                    }
                    badgePrefixRef = prefix;
                    BadgeKind headerKind = NodeBadgeHelper.DetectKind(headerBadgeSource, "NODE");
                    lblBadgeTitleRef = new BadgeTitleLabel(prefix, cleanBadgeName, headerKind, fontTitle, cText, cBg)
                    {
                        Location = new Point(16, hasSubtitle ? 8 : 10),
                        Size = new Size(648, 22),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                    };
                    pnlTop.Controls.Add(lblBadgeTitleRef);
                }
                else
                {
                    Label lblTitle = new Label
                    {
                        Location = new Point(16, hasSubtitle ? 8 : 10),
                        Size = new Size(648, 22),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                        Font = fontTitle,
                        ForeColor = cText,
                        Text = string.IsNullOrEmpty(title) ? "编辑覆写配置 / Edit Override" : cleanedWinTitle
                    };
                    pnlTop.Controls.Add(lblTitle);
                }

                if (hasSubtitle)
                {
                    Label lblHint = new Label
                    {
                        Location = new Point(16, 32),
                        Size = new Size(648, 22),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                        Font = fontHint,
                        ForeColor = cSub,
                        Text = subtitle
                    };
                    pnlTop.Controls.Add(lblHint);
                }

                Panel pnlBottom = new Panel
                {
                    Dock = DockStyle.Bottom,
                    Width = 680,
                    Height = 56,
                    BackColor = cBg
                };
                Panel botDivider = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = 1,
                    BackColor = cBorder
                };
                pnlBottom.Controls.Add(botDivider);

                CrispyButton btnSave = new CrispyButton
                {
                    Text = "✅ 保存\nSave",
                    Location = new Point(16, 9),
                    Size = new Size(104, 38),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left,
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    NormalColor = Theme.ColorStart,
                    HoverColor = Theme.ColorStartHover,
                    ForeColor = Color.White,
                    Font = fontBtn
                };
                pnlBottom.Controls.Add(btnSave);

                CrispyButton btnPrimaryLeft = new CrispyButton
                {
                    Text = isWholeBlockMode ? "↺ 重置\nReset" : "📄 模板\nTemplate",
                    Location = new Point(128, 9),
                    Size = new Size(104, 38),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left,
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    NormalColor = isWholeBlockMode ? Theme.ColorStop : Theme.ColorPrimary,
                    HoverColor = isWholeBlockMode ? Theme.ColorStopHover : Theme.ColorPrimaryHover,
                    ForeColor = Color.White,
                    Font = fontBtn
                };
                pnlBottom.Controls.Add(btnPrimaryLeft);

                CrispyButton btnClear = null;
                FlagPickerButton btnFlagPicker = null;
                ToolStripDropDown flagDropDown = null;
                if (!isWholeBlockMode)
                {
                    btnClear = new CrispyButton
                    {
                        Text = "✕ 清空\nClear",
                        Location = new Point(240, 9),
                        Size = new Size(104, 38),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left,
                        BorderRadius = 8,
                        LargeIconDualRow = true,
                        NormalColor = Theme.ColorStop,
                        HoverColor = Theme.ColorStopHover,
                        ForeColor = Color.White,
                        Font = fontBtn
                    };
                    pnlBottom.Controls.Add(btnClear);
                }
                else if (lblBadgeTitleRef != null)
                {
                    btnFlagPicker = new FlagPickerButton(fontBtn)
                    {
                        Location = new Point(240, 9),
                        Size = new Size(104, 38),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left
                    };
                    pnlBottom.Controls.Add(btnFlagPicker);
                }

                Label lblCaretPos = new Label
                {
                    Location = new Point(pnlBottom.Width - 16 - 160, 18),
                    Size = new Size(160, 20),
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    Font = fontStatus,
                    ForeColor = cSub,
                    TextAlign = ContentAlignment.MiddleRight,
                    Text = "Ln 1, Col 1"
                };
                pnlBottom.Controls.Add(lblCaretPos);

                Panel pnlBody = new Panel
                {
                    Dock = DockStyle.Fill,
                    Padding = new Padding(16, 10, 16, 10),
                    BackColor = cBg
                };

                string normInit = NormalizeToLf(initialContent);
                YamlCodeEditorControl editor = new YamlCodeEditorControl(10f, 9.5f)
                {
                    Dock = DockStyle.Fill
                };
                pnlBody.Controls.Add(editor);

                // Dock order on Form: Fill first, then Top & Bottom
                dlg.Controls.Add(pnlBody);
                dlg.Controls.Add(pnlTop);
                dlg.Controls.Add(pnlBottom);

                editor.CaretPositionChanged += (s, e) =>
                {
                    lblCaretPos.Text = "Ln " + editor.CurrentLine + ", Col " + editor.CurrentColumn;
                };

                Action<bool> setBusy = (busy) =>
                {
                    isSaving = busy;
                    editor.ReadOnly = busy;
                    btnPrimaryLeft.Enabled = !busy;
                    if (btnClear != null) btnClear.Enabled = !busy;
                    if (btnFlagPicker != null) btnFlagPicker.Enabled = !busy;
                    btnSave.Enabled = !busy;
                    btnSave.Text = busy ? "⏳ 校验中\nValidating" : "✅ 保存\nSave";
                    btnSave.Invalidate();
                };

                if (btnFlagPicker != null)
                {
                    var pickerCtl = new FlagPickerPopupControl();
                    var host = new ToolStripControlHost(pickerCtl)
                    {
                        Margin = Padding.Empty,
                        Padding = Padding.Empty,
                        AutoSize = false,
                        Size = pickerCtl.Size
                    };
                    flagDropDown = new ToolStripDropDown
                    {
                        Margin = Padding.Empty,
                        Padding = Padding.Empty,
                        AutoClose = true,
                        DropShadowEnabled = true
                    };
                    flagDropDown.Items.Add(host);

                    pickerCtl.ItemPicked += (EmojiBadgeCatalogItem picked) =>
                    {
                        flagDropDown.Close();
                        if (isSaving || picked == null) return;
                        string updatedName;
                        editor.ApplyEmojiToNameOrCaret(picked.Emoji, out updatedName);
                        if (!string.IsNullOrEmpty(updatedName) && lblBadgeTitleRef != null)
                        {
                            lblBadgeTitleRef.UpdateBadge(updatedName);
                            string cleanTitle = NodeBadgeHelper.CleanNodeName(updatedName);
                            if (string.IsNullOrEmpty(cleanTitle)) cleanTitle = updatedName;
                            dlg.Text = string.IsNullOrEmpty(badgePrefixRef) ? cleanTitle : (badgePrefixRef + " " + cleanTitle);
                        }
                        editor.FocusEditor();
                    };

                    btnFlagPicker.Click += (s, e) =>
                    {
                        if (isSaving) return;
                        if (flagDropDown.Visible)
                        {
                            flagDropDown.Close();
                            return;
                        }
                        Point btnScreen = btnFlagPicker.PointToScreen(Point.Empty);
                        int popY = btnScreen.Y - pickerCtl.Height - 4;
                        Rectangle work = Screen.FromControl(btnFlagPicker).WorkingArea;
                        if (popY < work.Top + 4)
                        {
                            popY = btnScreen.Y + btnFlagPicker.Height + 4;
                        }
                        int popX = Math.Max(work.Left + 4, Math.Min(btnScreen.X, work.Right - pickerCtl.Width - 4));
                        flagDropDown.Show(new Point(popX, popY));
                    };
                }

                Action triggerSave = () =>
                {
                    if (isSaving) return;
                    if (onValidateAndSave == null)
                    {
                        saved = true;
                        dlg.DialogResult = DialogResult.OK;
                        dlg.Close();
                        return;
                    }

                    string draft = editor.CodeText.Replace("\n", "\r\n");
                    setBusy(true);

                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string errMsg = "";
                        bool ok = false;
                        try
                        {
                            ok = onValidateAndSave(draft, out errMsg);
                        }
                        catch (Exception ex)
                        {
                            ok = false;
                            errMsg = ex.Message;
                        }

                        if (dlg.IsDisposed || !dlg.IsHandleCreated) return;
                        try
                        {
                            dlg.BeginInvoke((MethodInvoker)delegate
                            {
                                if (dlg.IsDisposed) return;
                                setBusy(false);
                                if (ok)
                                {
                                    saved = true;
                                    dlg.DialogResult = DialogResult.OK;
                                    dlg.Close();
                                }
                                else
                                {
                                    CenterMsgBox.Show(
                                        dlg,
                                        string.IsNullOrEmpty(errMsg) ? "保存或校验失败。\nValidation or save failed." : errMsg,
                                        "校验失败 / Validation Failed",
                                        MsgBoxButtonsType.OK,
                                        MsgBoxIconType.Error);
                                    editor.FocusEditor();
                                }
                            });
                        }
                        catch { }
                    });
                };

                btnPrimaryLeft.Click += (s, e) =>
                {
                    if (isSaving) return;
                    string tpl = NormalizeToLf(templateContent);
                    if (string.IsNullOrEmpty(tpl)) return;
                    string curText = editor.CodeText;
                    if (!string.IsNullOrWhiteSpace(curText) && !string.Equals(curText.Trim(), tpl.Trim(), StringComparison.Ordinal))
                    {
                        DialogResult r = CenterMsgBox.Show(
                            dlg,
                            isWholeBlockMode
                                ? "当前编辑器已有修改，是否重置为初始内容？\nReset current editor content to its initial state?"
                                : "当前编辑器已有内容，是否用示例模板替换？\nReplace current editor content with template?",
                            isWholeBlockMode ? "重置确认 / Confirm Reset" : "插入模板 / Insert Template",
                            MsgBoxButtonsType.YesNo,
                            MsgBoxIconType.Question);
                        if (r != DialogResult.Yes) return;
                    }
                    editor.SetContentProgrammatic(tpl, tpl.Length, 0, false);
                    if (lblBadgeTitleRef != null && !string.IsNullOrWhiteSpace(headerBadgeSource))
                    {
                        lblBadgeTitleRef.UpdateBadge(headerBadgeSource);
                        dlg.Text = cleanedWinTitle;
                    }
                    editor.FocusEditor();
                };

                if (btnClear != null)
                {
                    btnClear.Click += (s, e) =>
                    {
                        if (isSaving) return;
                        editor.SetContentProgrammatic("", 0, 0, false);
                        editor.FocusEditor();
                    };
                }

                btnSave.Click += (s, e) => triggerSave();

                dlg.KeyDown += (s, e) =>
                {
                    if (isSaving) return;
                    if (e.KeyCode == Keys.Escape)
                    {
                        dlg.DialogResult = DialogResult.Cancel;
                        dlg.Close();
                    }
                };

                dlg.FormClosing += (s, e) =>
                {
                    if (isSaving)
                    {
                        e.Cancel = true;
                        return;
                    }
                    if (flagDropDown != null)
                    {
                        try { flagDropDown.Close(); flagDropDown.Dispose(); } catch { }
                    }
                    editor.StopTimers();
                };

                dlg.Shown += (s, e) =>
                {
                    try
                    {
                        dlg.Activate();
                        editor.InitializeWithContent(normInit);
                        editor.FocusEditor();
                    }
                    catch { }
                };

                Form resolvedOwner;
                bool hasOwner = DialogOwnerHelper.AttachToOwner(dlg, owner, out resolvedOwner);
                if (hasOwner)
                {
                    dlg.ShowDialog(resolvedOwner);
                }
                else
                {
                    dlg.ShowDialog();
                }

                if (ownedIcon != null)
                {
                    try { ownedIcon.Dispose(); } catch { }
                }
            }

            return saved;
        }
    }

    internal sealed class YamlCodeEditorControl : Panel
    {
        private readonly Font _codeFont;
        private readonly Font _emojiFont;
        private readonly System.Windows.Forms.Timer _highlightTimer;
        private readonly YamlEditorDialog.YamlRichTextBox _editor;
        private readonly YamlEditorDialog.LineNumberGutter _gutter;
        private readonly YamlEditorDialog.TextUndoStack _undoStack = new YamlEditorDialog.TextUndoStack();
        private bool _isProgrammaticEdit = false;

        public event EventHandler CaretPositionChanged;
        public int CurrentLine { get; private set; }
        public int CurrentColumn { get; private set; }

        public bool ReadOnly
        {
            get { return _editor != null && _editor.ReadOnly; }
            set { if (_editor != null) _editor.ReadOnly = value; }
        }

        public string PlaceholderText
        {
            get { return _editor != null ? (_editor.PlaceholderText ?? "") : ""; }
            set { if (_editor != null) { _editor.PlaceholderText = value ?? ""; if (_editor.IsHandleCreated) _editor.Invalidate(); } }
        }

        public void ApplyEmojiToNameOrCaret(string emoji, out string updatedNodeName)
        {
            updatedNodeName = "";
            if (_editor == null || _editor.IsDisposed || _editor.ReadOnly || string.IsNullOrEmpty(emoji)) return;
            string current = YamlEditorDialog.NormalizeToLf(_editor.Text ?? "");
            string replaced = YamlEditorDialog.ApplyEmojiToNameLineText(current, emoji, out updatedNodeName);
            if (replaced != null)
            {
                RecordUndo();
                int caret = Math.Max(0, Math.Min(_editor.SelectionStart, replaced.Length));
                ReplaceAllText(replaced, caret, 0);
                RecordUndo();
            }
            else
            {
                RecordUndo();
                bool prevProg = _isProgrammaticEdit;
                _isProgrammaticEdit = true;
                try
                {
                    _editor.SelectedText = emoji + " ";
                }
                finally
                {
                    _isProgrammaticEdit = prevProg;
                }
                RecordUndo();
                RehighlightNow(true);
            }
        }

        public string CodeText
        {
            get { return YamlEditorDialog.NormalizeToLf((_editor != null ? _editor.Text : "") ?? ""); }
        }

        public YamlCodeEditorControl(float codeFontSizePt = 10f, float emojiFontSizePt = 9.5f)
        {
            CurrentLine = 1;
            CurrentColumn = 1;
            this.Padding = new Padding(1);
            this.BackColor = Theme.ColorInputBorder;

            _codeFont = DpiFont.Get("Consolas", codeFontSizePt, FontStyle.Regular);
            _emojiFont = DpiFont.Get("Segoe UI Emoji", emojiFontSizePt, FontStyle.Regular);
            _highlightTimer = new System.Windows.Forms.Timer();
            _highlightTimer.Interval = 70;

            Panel pnlInner = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = YamlEditorDialog.EditorBackgroundColor
            };

            _editor = new YamlEditorDialog.YamlRichTextBox
            {
                Dock = DockStyle.Fill,
                Font = _codeFont
            };

            int minGutterWidth = (codeFontSizePt < 9.5f) ? 34 : 42;
            _gutter = new YamlEditorDialog.LineNumberGutter(_editor, _codeFont, minGutterWidth)
            {
                Dock = DockStyle.Left
            };

            Panel pnlPad = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(6, 4, 2, 2),
                BackColor = YamlEditorDialog.EditorBackgroundColor
            };
            pnlPad.Controls.Add(_editor);

            // Dock order: Fill first, then Left gutter
            pnlInner.Controls.Add(pnlPad);
            pnlInner.Controls.Add(_gutter);
            this.Controls.Add(pnlInner);

            _editor.OnPlainPasteRequested = PastePlainText;

            _highlightTimer.Tick += (s, e) =>
            {
                _highlightTimer.Stop();
                if (_editor.ReadOnly || _editor.IsDisposed || !_editor.IsHandleCreated) return;
                RehighlightNow(false);
            };

            _editor.TextChanged += (s, e) =>
            {
                if (_isProgrammaticEdit) return;
                RecordUndo();
                UpdateStatusAndGutter();
                _highlightTimer.Stop();
                _highlightTimer.Start();
            };

            _editor.SelectionChanged += (s, e) =>
            {
                if (_isProgrammaticEdit) return;
                UpdateStatusAndGutter();
            };

            _editor.ViewportChanged += (s, e) =>
            {
                _gutter.Invalidate();
                if (YamlEditorDialog.CountLines(_editor.Text ?? "") > 350)
                {
                    _highlightTimer.Stop();
                    _highlightTimer.Start();
                }
            };

            _editor.KeyDown += HandleEditorKeyDown;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _highlightTimer.Stop(); } catch { }
                try { _highlightTimer.Dispose(); } catch { }
                try { _codeFont.Dispose(); } catch { }
                try { _emojiFont.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        public void StopTimers()
        {
            try { _highlightTimer.Stop(); } catch { }
        }

        public void FocusEditor()
        {
            if (_editor != null && !_editor.IsDisposed)
            {
                _editor.Focus();
            }
        }

        public void RefreshPlaceholder()
        {
            if (_editor == null || _editor.IsDisposed || !_editor.IsHandleCreated) return;
            _editor.Invalidate();
            _editor.Update();
            _editor.EnsurePlaceholderPainted();
        }

        public void InitializeWithContent(string initialText)
        {
            string normalized = YamlEditorDialog.NormalizeToLf(initialText);
            bool prevProg = _isProgrammaticEdit;
            _isProgrammaticEdit = true;
            try
            {
                if (_editor.IsHandleCreated)
                {
                    YamlEditorDialog.SetEditorRedraw(_editor.Handle, false);
                }
                _editor.Text = normalized;
                _editor.Select(normalized.Length, 0);
            }
            finally
            {
                if (_editor.IsHandleCreated)
                {
                    YamlEditorDialog.SetEditorRedraw(_editor.Handle, true);
                    _editor.Invalidate();
                }
                _isProgrammaticEdit = prevProg;
            }
            _undoStack.Clear();
            RecordUndo();
            RehighlightNow(true);
        }

        public void SetContentProgrammatic(string newText, int selStart, int selLen, bool resetUndo = false)
        {
            if (!resetUndo)
            {
                RecordUndo();
            }
            ReplaceAllText(newText, selStart, selLen);
            if (resetUndo)
            {
                _undoStack.Clear();
            }
            RecordUndo();
        }

        private void RecordUndo()
        {
            _undoStack.Record(_editor.Text ?? "", _editor.SelectionStart, _editor.SelectionLength);
        }

        private void UpdateStatusAndGutter()
        {
            if (_editor == null || _editor.IsDisposed) return;
            string cur = _editor.Text ?? "";
            int totalLines = YamlEditorDialog.CountLines(cur);
            _gutter.UpdateWidthForLineCount(totalLines);

            if (_editor.IsHandleCreated)
            {
                int pos = Math.Max(0, Math.Min(_editor.SelectionStart, cur.Length));
                int lineIdx = _editor.GetLineFromCharIndex(pos);
                if (lineIdx < 0) lineIdx = 0;
                int lineStart = _editor.GetFirstCharIndexFromLine(lineIdx);
                int colIdx = (lineStart >= 0) ? Math.Max(0, pos - lineStart) : 0;
                CurrentLine = lineIdx + 1;
                CurrentColumn = colIdx + 1;
                _gutter.Invalidate();
            }
            else
            {
                CurrentLine = 1;
                CurrentColumn = 1;
            }

            if (CaretPositionChanged != null)
            {
                CaretPositionChanged(this, EventArgs.Empty);
            }
        }

        private void RehighlightNow(bool forceAll)
        {
            _highlightTimer.Stop();
            bool prevProg = _isProgrammaticEdit;
            _isProgrammaticEdit = true;
            try
            {
                if (_editor.IsHandleCreated)
                {
                    YamlEditorDialog.ApplySyntaxHighlighting(_editor, _emojiFont, forceAll);
                }
            }
            finally
            {
                _isProgrammaticEdit = prevProg;
            }
            UpdateStatusAndGutter();
        }

        private void ReplaceAllText(string newText, int selStart, int selLen)
        {
            string normalized = YamlEditorDialog.NormalizeToLf(newText);
            bool prevProg = _isProgrammaticEdit;
            _isProgrammaticEdit = true;
            try
            {
                if (_editor.IsHandleCreated)
                {
                    YamlEditorDialog.SetEditorRedraw(_editor.Handle, false);
                }
                _editor.Text = normalized;
                int safeStart = Math.Max(0, Math.Min(selStart, normalized.Length));
                int safeLen = Math.Max(0, Math.Min(selLen, normalized.Length - safeStart));
                _editor.Select(safeStart, safeLen);
            }
            finally
            {
                if (_editor.IsHandleCreated)
                {
                    YamlEditorDialog.SetEditorRedraw(_editor.Handle, true);
                }
                _isProgrammaticEdit = prevProg;
            }
            RehighlightNow(true);
        }

        private void PastePlainText()
        {
            if (_editor.ReadOnly) return;
            string clipText = "";
            try
            {
                if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                {
                    clipText = Clipboard.GetText(TextDataFormat.UnicodeText);
                }
                else if (Clipboard.ContainsText())
                {
                    clipText = Clipboard.GetText();
                }
            }
            catch { return; }

            if (string.IsNullOrEmpty(clipText)) return;
            RecordUndo();
            string normalized = YamlEditorDialog.NormalizeToLf(clipText);
            bool prevProg = _isProgrammaticEdit;
            _isProgrammaticEdit = true;
            try
            {
                _editor.SelectedText = normalized;
            }
            finally
            {
                _isProgrammaticEdit = prevProg;
            }
            RecordUndo();
            RehighlightNow(true);
        }

        private void HandleTabIndent(bool outdent)
        {
            string text = _editor.Text ?? "";
            int selStart = Math.Max(0, Math.Min(_editor.SelectionStart, text.Length));
            int selLen = Math.Max(0, Math.Min(_editor.SelectionLength, text.Length - selStart));

            if (!outdent && selLen == 0)
            {
                RecordUndo();
                bool prevProg = _isProgrammaticEdit;
                _isProgrammaticEdit = true;
                try
                {
                    _editor.SelectedText = "  ";
                }
                finally
                {
                    _isProgrammaticEdit = prevProg;
                }
                RecordUndo();
                RehighlightNow(false);
                return;
            }

            int blockStart = selStart;
            while (blockStart > 0 && text[blockStart - 1] != '\n') blockStart--;

            int selEnd = selStart + selLen;
            if (selLen > 0 && selEnd > blockStart && text[selEnd - 1] == '\n') selEnd--;
            int blockEnd = selEnd;
            while (blockEnd < text.Length && text[blockEnd] != '\n') blockEnd++;

            string segment = text.Substring(blockStart, blockEnd - blockStart);
            string[] segLines = segment.Split('\n');
            int deltaStart = 0;
            int deltaTotal = 0;

            for (int i = 0; i < segLines.Length; i++)
            {
                string ln = segLines[i];
                if (outdent)
                {
                    int remove = 0;
                    if (ln.StartsWith("  ", StringComparison.Ordinal)) remove = 2;
                    else if (ln.StartsWith(" ", StringComparison.Ordinal) || ln.StartsWith("\t", StringComparison.Ordinal)) remove = 1;
                    if (remove > 0)
                    {
                        segLines[i] = ln.Substring(remove);
                        if (i == 0) deltaStart -= Math.Min(remove, selStart - blockStart);
                        deltaTotal -= remove;
                    }
                }
                else
                {
                    segLines[i] = "  " + ln;
                    if (i == 0) deltaStart += 2;
                    deltaTotal += 2;
                }
            }

            if (deltaTotal == 0) return;

            RecordUndo();
            string replaced = string.Join("\n", segLines);
            string nextText = text.Substring(0, blockStart) + replaced + text.Substring(blockEnd);
            int nextStart = Math.Max(blockStart, selStart + deltaStart);
            int nextLen = (selLen == 0) ? 0 : Math.Max(0, selLen + deltaTotal - deltaStart);
            ReplaceAllText(nextText, nextStart, nextLen);
            RecordUndo();
        }

        private void HandleEnterAutoIndent()
        {
            string text = _editor.Text ?? "";
            int selStart = Math.Max(0, Math.Min(_editor.SelectionStart, text.Length));
            int lineStart = selStart;
            while (lineStart > 0 && text[lineStart - 1] != '\n') lineStart--;

            string beforeCaret = text.Substring(lineStart, selStart - lineStart);
            int indentSpaces = 0;
            for (int i = 0; i < beforeCaret.Length; i++)
            {
                if (beforeCaret[i] == ' ') indentSpaces++;
                else if (beforeCaret[i] == '\t') indentSpaces += 2;
                else break;
            }

            string trimmedBefore = beforeCaret.Trim();
            if (!string.IsNullOrEmpty(trimmedBefore) &&
                !trimmedBefore.StartsWith("#", StringComparison.Ordinal) &&
                trimmedBefore.EndsWith(":", StringComparison.Ordinal))
            {
                indentSpaces += 2;
            }

            RecordUndo();
            string insertStr = "\n" + new string(' ', indentSpaces);
            bool prevProg = _isProgrammaticEdit;
            _isProgrammaticEdit = true;
            try
            {
                _editor.SelectedText = insertStr;
            }
            finally
            {
                _isProgrammaticEdit = prevProg;
            }
            RecordUndo();
            RehighlightNow(false);
        }

        private void HandleEditorKeyDown(object sender, KeyEventArgs e)
        {
            if (_editor.ReadOnly) return;
            if (e.KeyCode == Keys.Tab && !e.Control && !e.Alt)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                HandleTabIndent(e.Shift);
            }
            else if (e.KeyCode == Keys.Enter && !e.Control && !e.Alt)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                HandleEnterAutoIndent();
            }
            else if ((e.Control && e.KeyCode == Keys.V) || (e.Shift && e.KeyCode == Keys.Insert))
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                PastePlainText();
            }
            else if (e.Control && e.KeyCode == Keys.A)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                _editor.SelectAll();
            }
            else if (e.Control && !e.Shift && e.KeyCode == Keys.Z)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                YamlEditorDialog.UndoEntry prev = _undoStack.Undo(_editor.Text ?? "", _editor.SelectionStart, _editor.SelectionLength);
                if (prev != null)
                {
                    ReplaceAllText(prev.Text, prev.SelStart, prev.SelLength);
                }
            }
            else if ((e.Control && e.KeyCode == Keys.Y) || (e.Control && e.Shift && e.KeyCode == Keys.Z))
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                YamlEditorDialog.UndoEntry next = _undoStack.Redo(_editor.Text ?? "", _editor.SelectionStart, _editor.SelectionLength);
                if (next != null)
                {
                    ReplaceAllText(next.Text, next.SelStart, next.SelLength);
                }
            }
        }
    }
}
