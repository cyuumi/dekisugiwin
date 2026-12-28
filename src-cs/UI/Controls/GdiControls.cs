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
using dekisugiwin.Core;

namespace dekisugiwin.UI.Controls
{
// Custom GDI+ painted WinForms controls, switches, buttons, menus, tabs, and double-buffered containers.
public class StatusBadge : Control {
    public Color StatusColor { get; set; }
    public int DotSize { get; set; }
    public int DotSpacing { get; set; }
    public bool CenterInControl { get; set; }
    public bool ShowMetrics { get; set; }
    public string ProxyPort { get; set; }
    public string WebUiPort { get; set; }
    public string PanelPid { get; set; }
    public string PanelMem { get; set; }
    public string CorePid { get; set; }
    public string CoreMem { get; set; }
    public StatusBadge() {
        this.SetStyle(ControlStyles.OptimizedDoubleBuffer | 
                      ControlStyles.AllPaintingInWmPaint | 
                      ControlStyles.UserPaint | 
                      ControlStyles.ResizeRedraw, true);
        this.UpdateStyles();
        this.StatusColor = Color.FromArgb(52, 138, 93);
        this.DotSize = 16;
        this.DotSpacing = 9;
        this.CenterInControl = true;
        this.ShowMetrics = true;
        this.ProxyPort = "7890";
        this.WebUiPort = "9090";
        this.PanelPid = "-";
        this.PanelMem = "-";
        this.CorePid = "-";
        this.CoreMem = "-";
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        Color bgCol = this.Parent != null ? this.Parent.BackColor : this.BackColor;
        using (SolidBrush bgBrush = new SolidBrush(bgCol)) {
            g.FillRectangle(bgBrush, this.ClientRectangle);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        string rawText = (this.Text ?? "").Trim();
        while (rawText.Length > 0 && ((int)rawText[0] == 9679 || (int)rawText[0] == 9675 || (int)rawText[0] == 8226 || char.IsWhiteSpace(rawText[0]))) {
            rawText = rawText.Substring(1).TrimStart();
        }
        string mainText = rawText;
        string subText = "";
        if (rawText.Contains("\n")) {
            string[] lines = rawText.Split('\n');
            mainText = lines[0].Trim();
            subText = lines.Length > 1 ? lines[1].Trim() : "";
        } else if (rawText.Contains("(") && rawText.EndsWith(")")) {
            int pIdx = rawText.IndexOf('(');
            mainText = rawText.Substring(0, pIdx).Trim();
            subText = rawText.Substring(pIdx + 1, rawText.Length - pIdx - 2).Trim();
        }
        using (Font mainFont = DpiFont.Get("Microsoft YaHei UI", 10.5f, FontStyle.Bold))
        using (Font subFont = DpiFont.Get("Microsoft YaHei UI", 8.5f, FontStyle.Regular)) {
            SizeF sMain = g.MeasureString(mainText, mainFont);
            SizeF sSub = string.IsNullOrEmpty(subText) ? new SizeF(0, 0) : g.MeasureString(subText, subFont);
            float textTotalH = string.IsNullOrEmpty(subText) ? sMain.Height : (sMain.Height + sSub.Height - 5);
            float textBlockW = Math.Max(sMain.Width, sSub.Width);
            float totalW = this.DotSize + this.DotSpacing + textBlockW;
            float startX = (this.CenterInControl && !this.ShowMetrics) ? (this.Width - totalW) / 2.0f : 8f;
            float centerY = this.Height / 2.0f;
            float dotY = centerY - (this.DotSize / 2.0f);
            using (SolidBrush ringBrush = new SolidBrush(Color.FromArgb(35, this.StatusColor))) {
                g.FillEllipse(ringBrush, startX - 2.5f, dotY - 2.5f, this.DotSize + 5f, this.DotSize + 5f);
            }
            using (SolidBrush dotBrush = new SolidBrush(this.StatusColor)) {
                g.FillEllipse(dotBrush, startX, dotY, this.DotSize, this.DotSize);
            }
            float textLeftX = startX + this.DotSize + this.DotSpacing;
            float textStartY = centerY - (textTotalH / 2.0f);
            using (SolidBrush mainBrush = new SolidBrush(this.StatusColor)) {
                g.DrawString(mainText, mainFont, mainBrush, textLeftX, textStartY);
            }
            if (!string.IsNullOrEmpty(subText)) {
                Color subColor = Color.FromArgb(170, this.StatusColor.R, this.StatusColor.G, this.StatusColor.B);
                using (SolidBrush subBrush = new SolidBrush(subColor)) {
                    g.DrawString(subText, subFont, subBrush, textLeftX, textStartY + sMain.Height - 5);
                }
            }
            if (this.ShowMetrics) {
                float sepX = 108f;
                using (Pen sepPen = new Pen(Color.FromArgb(45, 140, 147, 152), 1f)) {
                    g.DrawLine(sepPen, sepX, 5f, sepX, this.Height - 5f);
                }
                using (Font kFont = DpiFont.Get("Microsoft YaHei UI", 7.75f, FontStyle.Regular))
                using (Font vFont = DpiFont.Get("Microsoft YaHei UI", 8.0f, FontStyle.Bold))
                using (SolidBrush kBrush = new SolidBrush(Color.FromArgb(140, 147, 152)))
                using (SolidBrush vBrush = new SolidBrush(Color.FromArgb(45, 51, 57))) {
                    float col1X = sepX + 8f;
                    float col2X = sepX + 104f;
                    float lineH = 14f;
                    float r1Y = centerY - 20f;
                    float r2Y = r1Y + lineH;
                    float r3Y = r2Y + lineH;
                    g.DrawString("Port:", kFont, kBrush, col1X, r1Y);
                    SizeF sPort = g.MeasureString("Port:", kFont);
                    g.DrawString(this.ProxyPort ?? "-", vFont, vBrush, col1X + sPort.Width - 2f, r1Y);
                    g.DrawString("WebUI:", kFont, kBrush, col2X, r1Y);
                    SizeF sWeb = g.MeasureString("WebUI:", kFont);
                    g.DrawString(this.WebUiPort ?? "-", vFont, vBrush, col2X + sWeb.Width - 2f, r1Y);
                    g.DrawString("Panel PID:", kFont, kBrush, col1X, r2Y);
                    SizeF sPPid = g.MeasureString("Panel PID:", kFont);
                    g.DrawString(this.PanelPid ?? "-", vFont, vBrush, col1X + sPPid.Width - 2f, r2Y);
                    g.DrawString("Panel Mem:", kFont, kBrush, col2X, r2Y);
                    SizeF sPMem = g.MeasureString("Panel Mem:", kFont);
                    g.DrawString(this.PanelMem ?? "-", vFont, vBrush, col2X + sPMem.Width - 2f, r2Y);
                    g.DrawString("Core PID:", kFont, kBrush, col1X, r3Y);
                    SizeF sCPid = g.MeasureString("Core PID:", kFont);
                    g.DrawString(this.CorePid ?? "-", vFont, vBrush, col1X + sCPid.Width - 2f, r3Y);
                    g.DrawString("Core Mem:", kFont, kBrush, col2X, r3Y);
                    SizeF sCMem = g.MeasureString("Core Mem:", kFont);
                    g.DrawString(this.CoreMem ?? "-", vFont, vBrush, col2X + sCMem.Width - 2f, r3Y);
                }
            }
        }
    }
}
public class DualLabel : Label {
    public bool SubTextDimmed { get; set; }
    public DualLabel() {
        this.SubTextDimmed = true;
        this.Font = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Regular);
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        string[] parts = this.Text.Split('\n');
        using (SolidBrush brush = new SolidBrush(this.ForeColor)) {
            if (parts.Length > 1) {
                using (Font subFont = new Font(this.Font.FontFamily, this.Font.Size - 1.5f * DpiFont.Scale, FontStyle.Regular)) {
                    SizeF s1 = g.MeasureString(parts[0], this.Font);
                    g.DrawString(parts[0], this.Font, brush, 0, 0);
                    Color subColor = SubTextDimmed ? Color.FromArgb(160, this.ForeColor.R, this.ForeColor.G, this.ForeColor.B) : this.ForeColor;
                    using (SolidBrush subBrush = new SolidBrush(subColor)) {
                        g.DrawString(parts[1].Trim(), subFont, subBrush, 0, s1.Height - 4);
                    }
                }
            } else {
                g.DrawString(this.Text, this.Font, brush, 0, 0);
            }
        }
    }
}
public class RoundedPanel : Panel
{
    public int BorderRadius { get; set; }
    public Color BorderColor { get; set; }
    public int BorderThickness { get; set; }
    public override string Text { get; set; }
    public Font TextFont { get; set; }
    public Color TextColor { get; set; }
    public int TextPadding { get; set; }
    public string StatusText { get; set; }
    public Color StatusColor { get; set; }
    public Font StatusFont { get; set; }
    public bool ShowStatusOnBorder { get; set; }
    public RoundedPanel() {
        this.DoubleBuffered = true;
        this.BorderRadius = 12;
        this.BorderColor = Color.FromArgb(210, 210, 215);
        this.BorderThickness = 1;
        this.TextPadding = 12;
        this.TextFont = DpiFont.Get("Microsoft YaHei UI", 9, FontStyle.Bold);
        this.TextColor = Color.Black;
        this.StatusText = "";
        this.StatusColor = Color.FromArgb(220, 38, 38);
        this.StatusFont = DpiFont.Get("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
        this.ShowStatusOnBorder = false;
    }
    protected override void Dispose(bool disposing) {
        if (disposing) {
            if (this.TextFont != null) { try { this.TextFont.Dispose(); } catch {} this.TextFont = null; }
            if (this.StatusFont != null) { try { this.StatusFont.Dispose(); } catch {} this.StatusFont = null; }
        }
        base.Dispose(disposing);
    }
    private GraphicsPath GetRoundedRect(RectangleF rect, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        e.Graphics.Clear(this.Parent != null ? this.Parent.BackColor : Color.White);
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float topOffset = 0;
        float textWidth = 0;
        float textHeight = 0;
        if (!string.IsNullOrEmpty(this.Text)) {
            string[] parts = this.Text.Split('\n');
            if (parts.Length > 1) {
                using (Font subFont = new Font(this.TextFont.FontFamily, this.TextFont.Size - 1.5f * DpiFont.Scale, FontStyle.Regular)) {
                    SizeF s1 = g.MeasureString(parts[0], this.TextFont);
                    SizeF s2 = g.MeasureString(parts[1].Trim(), subFont);
                    textWidth = Math.Max(s1.Width, s2.Width);
                    textHeight = s1.Height + s2.Height - 4;
                }
            } else {
                SizeF sz = g.MeasureString(this.Text, this.TextFont);
                textWidth = sz.Width;
                textHeight = sz.Height;
            }
            topOffset = textHeight / 2f;
        }
        RectangleF rect = new RectangleF(BorderThickness, BorderThickness + topOffset, this.Width - BorderThickness * 2, this.Height - BorderThickness * 2 - topOffset);
        using (GraphicsPath path = GetRoundedRect(rect, BorderRadius)) {
            using (SolidBrush brush = new SolidBrush(this.BackColor)) {
                g.FillPath(brush, path);
            }
            if (BorderThickness > 0) {
                float textX = 0;
                if (!string.IsNullOrEmpty(this.Text)) {
                    textX = rect.X + BorderRadius + TextPadding;
                    RectangleF textRect = new RectangleF(textX - 4, 0, textWidth + 8, textHeight + 2);
                    g.SetClip(textRect, System.Drawing.Drawing2D.CombineMode.Exclude);
                }
                using (Pen pen = new Pen(BorderColor, BorderThickness)) {
                    g.DrawPath(pen, path);
                }
                g.ResetClip();
                if (!string.IsNullOrEmpty(this.Text)) {
                    using (SolidBrush textBrush = new SolidBrush(TextColor)) {
                        string[] parts = this.Text.Split('\n');
                        if (parts.Length > 1) {
                            using (Font subFont = new Font(this.TextFont.FontFamily, this.TextFont.Size - 1.5f * DpiFont.Scale, FontStyle.Regular)) {
                                SizeF s1 = g.MeasureString(parts[0], this.TextFont);
                                g.DrawString(parts[0], this.TextFont, textBrush, textX, 0);
                                Color subColor = Color.FromArgb(160, TextColor.R, TextColor.G, TextColor.B);
                                using (SolidBrush subBrush = new SolidBrush(subColor)) {
                                    g.DrawString(parts[1].Trim(), subFont, subBrush, textX, s1.Height - 4);
                                }
                            }
                        } else {
                            g.DrawString(this.Text, this.TextFont, textBrush, textX, 0);
                        }
                    }
                }
                if (this.ShowStatusOnBorder && !string.IsNullOrEmpty(this.StatusText)) {
                    Font sFont = (this.StatusFont != null ? this.StatusFont : this.TextFont);
                    using (SolidBrush statusBrush = new SolidBrush(this.StatusColor)) {
                        float statusX = textX + textWidth + 14;
                        g.DrawString(this.StatusText, sFont, statusBrush, statusX, 0);
                    }
                }
            }
        }
    }
}
public class SegmentedModeSwitch : Control {
    private int _selectedIndex = 0; // 0: 增强模式 (custom), 1: 原生模式 (native)
    private int _hoverIndex = -1;
    public static bool GlobalLocked = false;
    public bool Locked { get; set; }
    public static DateTime LastGlobalClickTime = DateTime.MinValue;
    public static int GlobalCooldownMs = 250;
    public int SelectedIndex {
        get { return _selectedIndex; }
        set {
            if (_selectedIndex != value) {
                _selectedIndex = value;
                this.Invalidate();
                this.Update();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }
    }
    public bool Checked {
        get { return _selectedIndex == 1; }
        set {
            int newIdx = value ? 1 : 0;
            if (_selectedIndex != newIdx) {
                _selectedIndex = newIdx;
                this.Invalidate();
                this.Update();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }
    }
    public event EventHandler CheckedChanged;
    public Color SwitchBgColor { get; set; }
    public Color SwitchBorderColor { get; set; }
    public Color ActiveColorTop { get; set; }
    public Color ActiveColorBottom { get; set; }
    public Color InactiveTextColor { get; set; }
    public Color InactiveSubTextColor { get; set; }
    public Color HoverBgColor { get; set; }
    private Font _fontZh;
    private Font _fontEn;
    private StringFormat _sf;

    public SegmentedModeSwitch() {
        this.SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        this.Cursor = Cursors.Hand;
        this.Size = new Size(172, 36);
        this.SwitchBgColor = Color.FromArgb(250, 248, 245);
        this.SwitchBorderColor = Color.FromArgb(216, 212, 200);
        this.ActiveColorTop = Color.FromArgb(139, 54, 71);
        this.ActiveColorBottom = Color.FromArgb(155, 64, 82);
        this.InactiveTextColor = Color.FromArgb(82, 88, 94);
        this.InactiveSubTextColor = Color.FromArgb(115, 121, 128);
        this.HoverBgColor = Color.White;
        _fontZh = DpiFont.Get("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
        _fontEn = DpiFont.Get("Microsoft YaHei UI", 6.8f, FontStyle.Bold);
        _sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    }

    protected override void Dispose(bool disposing) {
        if (disposing) {
            if (_fontZh != null) { try { _fontZh.Dispose(); } catch {} _fontZh = null; }
            if (_fontEn != null) { try { _fontEn.Dispose(); } catch {} _fontEn = null; }
            if (_sf != null) { try { _sf.Dispose(); } catch {} _sf = null; }
        }
        base.Dispose(disposing);
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        if (GlobalLocked || this.Locked) return;
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) {
        if (GlobalLocked || this.Locked) return;
        base.OnMouseUp(e);
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        int half = this.Width / 2;
        int newHover = (e.X < half) ? 0 : 1;
        if (newHover != _hoverIndex) {
            _hoverIndex = newHover;
            this.Invalidate();
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) {
        _hoverIndex = -1;
        this.Invalidate();
        base.OnMouseLeave(e);
    }
    protected override void OnClick(EventArgs e) {
        if (GlobalLocked || this.Locked) return;
        DateTime now = DateTime.Now;
        if ((now - LastGlobalClickTime).TotalMilliseconds < GlobalCooldownMs) return;
        Point pt = this.PointToClient(Cursor.Position);
        int half = this.Width / 2;
        int targetIdx = (pt.X < half) ? 0 : 1;
        if (targetIdx != _selectedIndex) {
            LastGlobalClickTime = now;
            this.SelectedIndex = targetIdx;
        }
        base.OnClick(e);
    }
    private GraphicsPath GetRoundRect(Rectangle r, int radius) {
        GraphicsPath path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(this.Parent != null ? this.Parent.BackColor : Color.White);
        Rectangle outerRect = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
        using (GraphicsPath bgPath = GetRoundRect(outerRect, 7)) {
            using (SolidBrush bgBrush = new SolidBrush(this.SwitchBgColor)) {
                g.FillPath(bgBrush, bgPath);
            }
            using (Pen borderPen = new Pen(this.SwitchBorderColor, 1f)) {
                g.DrawPath(borderPen, bgPath);
            }
        }
        int half = this.Width / 2;
        Rectangle leftRect = new Rectangle(2, 2, half - 3, this.Height - 5);
        Rectangle rightRect = new Rectangle(half, 2, this.Width - half - 3, this.Height - 5);
        if (_hoverIndex >= 0 && _hoverIndex != _selectedIndex) {
            Rectangle hoverRect = (_hoverIndex == 0) ? leftRect : rightRect;
            using (GraphicsPath hPath = GetRoundRect(hoverRect, 6)) {
                using (SolidBrush hBrush = new SolidBrush(this.HoverBgColor)) {
                    g.FillPath(hBrush, hPath);
                }
                using (Pen hPen = new Pen(Color.FromArgb(220, 216, 206), 1f)) {
                    g.DrawPath(hPen, hPath);
                }
            }
        }
        Rectangle activeRect = (_selectedIndex == 0) ? leftRect : rightRect;
        using (GraphicsPath activePath = GetRoundRect(activeRect, 6)) {
            using (LinearGradientBrush activeBrush = new LinearGradientBrush(activeRect, this.ActiveColorTop, this.ActiveColorBottom, LinearGradientMode.Vertical)) {
                g.FillPath(activeBrush, activePath);
            }
        }
        if (_fontZh == null || _fontEn == null || _sf == null) return;
        float leftCenterX = leftRect.X + leftRect.Width / 2.0f;
        float rightCenterX = rightRect.X + rightRect.Width / 2.0f;
        float halfW = leftRect.Width;
        RectangleF leftZhRect = new RectangleF(leftCenterX - halfW / 2.0f, 4.0f, halfW, 15.0f);
        RectangleF leftEnRect = new RectangleF(leftCenterX - halfW / 2.0f, 18.7f, halfW, 12.0f);
        RectangleF rightZhRect = new RectangleF(rightCenterX - halfW / 2.0f, 4.0f, halfW, 15.0f);
        RectangleF rightEnRect = new RectangleF(rightCenterX - halfW / 2.0f, 18.7f, halfW, 12.0f);
        using (Brush bLeftEn = new SolidBrush(_selectedIndex == 0 ? Color.FromArgb(253, 232, 236) : this.InactiveSubTextColor))
        using (Brush bRightEn = new SolidBrush(_selectedIndex == 1 ? Color.FromArgb(253, 232, 236) : this.InactiveSubTextColor)) {
            if (_selectedIndex == 0) {
                g.DrawString("\u589E\u5F3A\u6A21\u5F0F", _fontZh, Brushes.White, leftZhRect, _sf);
            } else {
                using (Brush bLeftZh = new SolidBrush(this.InactiveTextColor)) {
                    g.DrawString("\u589E\u5F3A\u6A21\u5F0F", _fontZh, bLeftZh, leftZhRect, _sf);
                }
            }
            g.DrawString("Enhanced", _fontEn, bLeftEn, leftEnRect, _sf);
            if (_selectedIndex == 1) {
                g.DrawString("\u539F\u751F\u6A21\u5F0F", _fontZh, Brushes.White, rightZhRect, _sf);
            } else {
                using (Brush bRightZh = new SolidBrush(this.InactiveTextColor)) {
                    g.DrawString("\u539F\u751F\u6A21\u5F0F", _fontZh, bRightZh, rightZhRect, _sf);
                }
            }
            g.DrawString("Original", _fontEn, bRightEn, rightEnRect, _sf);
        }
    }
}
public class OutboundModeSwitch : Control {
    private int _selectedIndex = 1; // 0: 直连 (Direct), 1: 规则 (Rule), 2: 全局 (Global)
    private int _hoverIndex = -1;
    public static bool GlobalLocked = false;
    public bool Locked { get; set; }
    public static DateTime LastGlobalClickTime = DateTime.MinValue;
    public static int GlobalCooldownMs = 300;
    public int SelectedIndex {
        get { return _selectedIndex; }
        set {
            int clamped = Math.Max(0, Math.Min(2, value));
            if (_selectedIndex != clamped) {
                _selectedIndex = clamped;
                this.Invalidate();
                this.Update();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }
    }
    public string SelectedMode {
        get {
            switch (_selectedIndex) {
                case 0: return "Direct";
                case 1: return "Rule";
                case 2: return "Global";
                default: return "Rule";
            }
        }
        set {
            if (string.IsNullOrEmpty(value)) return;
            string v = value.Trim().ToLowerInvariant();
            if (v == "direct") this.SelectedIndex = 0;
            else if (v == "rule") this.SelectedIndex = 1;
            else if (v == "global") this.SelectedIndex = 2;
        }
    }
    public event EventHandler SelectedIndexChanged;
    public Color SwitchBgColor { get; set; }
    public Color SwitchBorderColor { get; set; }
    public Color ActiveColorTop { get; set; }
    public Color ActiveColorBottom { get; set; }
    public Color InactiveTextColor { get; set; }
    public Color InactiveSubTextColor { get; set; }
    public Color HoverBgColor { get; set; }
    private Font _fontZh;
    private Font _fontEn;
    private StringFormat _sf;

    public OutboundModeSwitch() {
        this.SetStyle(ControlStyles.UserPaint | 
                      ControlStyles.AllPaintingInWmPaint | 
                      ControlStyles.OptimizedDoubleBuffer |
                      ControlStyles.ResizeRedraw, true);
        this.Cursor = Cursors.Hand;
        this.Size = new Size(216, 34);
        this.SwitchBgColor = Color.FromArgb(221, 217, 206);
        this.SwitchBorderColor = Color.FromArgb(206, 201, 189);
        this.ActiveColorTop = Color.FromArgb(139, 54, 71);
        this.ActiveColorBottom = Color.FromArgb(155, 64, 82);
        this.InactiveTextColor = Color.FromArgb(82, 88, 94);
        this.InactiveSubTextColor = Color.FromArgb(115, 121, 128);
        this.HoverBgColor = Color.White;
        _fontZh = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Bold);
        _fontEn = DpiFont.Get("Microsoft YaHei UI", 6.5f, FontStyle.Bold);
        _sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    }

    protected override void Dispose(bool disposing) {
        if (disposing) {
            if (_fontZh != null) { try { _fontZh.Dispose(); } catch {} _fontZh = null; }
            if (_fontEn != null) { try { _fontEn.Dispose(); } catch {} _fontEn = null; }
            if (_sf != null) { try { _sf.Dispose(); } catch {} _sf = null; }
        }
        base.Dispose(disposing);
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        int segW = this.Width / 3;
        int newHover = Math.Max(0, Math.Min(2, e.X / segW));
        if (newHover != _hoverIndex) {
            _hoverIndex = newHover;
            this.Invalidate();
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) {
        _hoverIndex = -1;
        this.Invalidate();
        base.OnMouseLeave(e);
    }
    protected override void OnClick(EventArgs e) {
        if (GlobalLocked || this.Locked) return;
        DateTime now = DateTime.Now;
        if ((now - LastGlobalClickTime).TotalMilliseconds < GlobalCooldownMs) return;
        Point pt = this.PointToClient(Cursor.Position);
        int segW = this.Width / 3;
        int targetIdx = Math.Max(0, Math.Min(2, pt.X / segW));
        if (targetIdx != _selectedIndex) {
            LastGlobalClickTime = now;
            this.SelectedIndex = targetIdx;
        }
        base.OnClick(e);
    }
    private GraphicsPath GetRoundRect(Rectangle r, int radius) {
        GraphicsPath path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(this.Parent != null ? this.Parent.BackColor : Color.White);
        Rectangle outerRect = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
        using (GraphicsPath bgPath = GetRoundRect(outerRect, 7)) {
            using (SolidBrush bgBrush = new SolidBrush(this.SwitchBgColor)) {
                g.FillPath(bgBrush, bgPath);
            }
            using (Pen borderPen = new Pen(this.SwitchBorderColor, 1f)) {
                g.DrawPath(borderPen, bgPath);
            }
        }
        int segW = this.Width / 3;
        if (_hoverIndex >= 0 && _hoverIndex != _selectedIndex) {
            int hX = _hoverIndex * segW + 2;
            Rectangle hoverRect = new Rectangle(hX, 2, segW - 4, this.Height - 5);
            using (GraphicsPath hPath = GetRoundRect(hoverRect, 5)) {
                using (SolidBrush hBrush = new SolidBrush(this.HoverBgColor)) {
                    g.FillPath(hBrush, hPath);
                }
                using (Pen hPen = new Pen(Color.FromArgb(220, 216, 206), 1f)) {
                    g.DrawPath(hPen, hPath);
                }
            }
        }
        int aX = _selectedIndex * segW + 2;
        int aW = (_selectedIndex == 2) ? (this.Width - aX - 3) : (segW - 4);
        Rectangle activeRect = new Rectangle(aX, 2, aW, this.Height - 5);
        using (GraphicsPath activePath = GetRoundRect(activeRect, 6)) {
            using (LinearGradientBrush activeBrush = new LinearGradientBrush(activeRect, this.ActiveColorTop, this.ActiveColorBottom, LinearGradientMode.Vertical)) {
                g.FillPath(activeBrush, activePath);
            }
        }
        if (_fontZh == null || _fontEn == null || _sf == null) return;
        string[] titlesZh = new string[] { "\u76F4\u8FDE", "\u89C4\u5219", "\u5168\u5C40" };
        string[] titlesEn = new string[] { "Direct", "Rule", "Global" };
        for (int i = 0; i < 3; i++) {
            bool isActive = (i == _selectedIndex);
            int curX = i * segW;
            int curW = (i == 2) ? (this.Width - curX) : segW;
            float topY = 4f;
            float botY = 18f;
            using (Brush bEn = new SolidBrush(isActive ? Color.FromArgb(253, 232, 236) : this.InactiveSubTextColor)) {
                if (isActive) {
                    g.DrawString(titlesZh[i], _fontZh, Brushes.White, new RectangleF(curX, topY, curW, 14), _sf);
                } else {
                    using (Brush bZh = new SolidBrush(this.InactiveTextColor)) {
                        g.DrawString(titlesZh[i], _fontZh, bZh, new RectangleF(curX, topY, curW, 14), _sf);
                    }
                }
                g.DrawString(titlesEn[i], _fontEn, bEn, new RectangleF(curX, botY, curW, 12), _sf);
            }
        }
    }
}
public class HeaderVerticalDivider : Control {
    public HeaderVerticalDivider() {
        this.Size = new Size(1, 24);
    }
    protected override void OnPaint(PaintEventArgs e) {
        using (Pen p = new Pen(Color.FromArgb(210, 215, 222))) {
            e.Graphics.DrawLine(p, 0, 0, 0, this.Height);
        }
    }
}
public class ToggleSwitch : Control
{
    public bool Checked { get; set; }
    public static bool GlobalLocked = false;
    public bool Locked { get; set; }
    public static DateTime LastGlobalClickTime = DateTime.MinValue;
    public static int GlobalCooldownMs = 1200;
    public Color OnColor { get; set; }
    public Color OffColor { get; set; }
    public event EventHandler CheckedChanged;
    public ToggleSwitch() {
        this.SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        this.Cursor = Cursors.Hand;
        this.Size = new Size(44, 24);
        this.OnColor = Color.FromArgb(99, 102, 241);
        this.OffColor = Color.FromArgb(209, 213, 219);
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        if (GlobalLocked || this.Locked) return;
        if ((DateTime.Now - LastGlobalClickTime).TotalMilliseconds < GlobalCooldownMs) return;
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) {
        if (GlobalLocked || this.Locked) return;
        if ((DateTime.Now - LastGlobalClickTime).TotalMilliseconds < GlobalCooldownMs) return;
        base.OnMouseUp(e);
    }
    protected override void OnClick(EventArgs e) {
        if (GlobalLocked || this.Locked) return;
        DateTime now = DateTime.Now;
        if ((now - LastGlobalClickTime).TotalMilliseconds < GlobalCooldownMs) return;
        LastGlobalClickTime = now;
        this.Checked = !this.Checked;
        this.Invalidate();
        if (CheckedChanged != null) { CheckedChanged(this, EventArgs.Empty); }
        base.OnClick(e);
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(this.Parent != null ? this.Parent.BackColor : Color.White);
        Rectangle rect = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
        int radius = this.Height - 1;
        Color bgColor = this.Enabled ? (Checked ? OnColor : OffColor) : Color.FromArgb(209, 213, 219);
        using (GraphicsPath path = new GraphicsPath())
        using (SolidBrush brush = new SolidBrush(bgColor)) {
            path.AddArc(rect.X, rect.Y, radius, radius, 90, 180);
            path.AddArc(rect.Right - radius, rect.Y, radius, radius, 270, 180);
            path.CloseFigure();
            g.FillPath(brush, path);
        }
        int toggleSize = this.Height - 5;
        int toggleX = Checked ? this.Width - toggleSize - 3 : 2;
        Rectangle toggleRect = new Rectangle(toggleX, 2, toggleSize, toggleSize);
        using (SolidBrush toggleBrush = new SolidBrush(this.Enabled ? Color.White : Color.FromArgb(243, 244, 246)))
            g.FillEllipse(toggleBrush, toggleRect);
    }
}
public class CrispyButton : Button
{
    public int BorderRadius { get; set; }
    public Color HoverColor { get; set; }
    public Color NormalColor { get; set; }
    public bool IsOutline { get; set; }
    public Color OutlineColor { get; set; }
    public Color OutlineHoverBgColor { get; set; }
    public bool ShowIcon { get; set; }
    public int CustomTextOffsetY { get; set; }
    public Color IconColor { get; set; }
    public bool LargeIconDualRow { get; set; }
    public bool IconBoxed { get; set; }
    public float ShadowOffset { get; set; }
    public Color ShadowColor { get; set; }
    public Color BorderColor { get; set; }

    private bool isHovered = false;
    private bool isPressed = false;

    public CrispyButton() {
        this.FlatStyle = FlatStyle.Flat;
        this.FlatAppearance.BorderSize = 0;
        this.BackColor = Color.Transparent;
        this.Cursor = Cursors.Hand;
        this.Font = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Bold);
        this.BorderRadius = 8;
        this.HoverColor = Color.LightGray;
        this.NormalColor = Color.Gray;
        this.IsOutline = false;
        this.OutlineColor = Color.FromArgb(99, 102, 241);
        this.OutlineHoverBgColor = Color.FromArgb(238, 242, 255);
        this.ShowIcon = false;
        this.CustomTextOffsetY = -1;
        this.IconColor = Color.Green;
        this.LargeIconDualRow = false;
        this.IconBoxed = false;
        this.ShadowOffset = 2.5f;
        this.ShadowColor = Color.FromArgb(32, 28, 48);
        this.BorderColor = Color.FromArgb(32, 28, 48);
    }

    protected override void OnMouseEnter(EventArgs e) { if (!this.Enabled) return; isHovered = true; this.Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { isHovered = false; isPressed = false; this.Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs mevent) { if (!this.Enabled) return; isPressed = true; this.Invalidate(); base.OnMouseDown(mevent); }
    protected override void OnMouseUp(MouseEventArgs mevent) { isPressed = false; this.Invalidate(); base.OnMouseUp(mevent); }
    protected override void OnEnabledChanged(EventArgs e) {
        if (!this.Enabled) { isHovered = false; isPressed = false; }
        this.Invalidate();
        base.OnEnabledChanged(e);
    }

    private static GraphicsPath CreateRoundPath(RectangleF rect, float rad) {
        GraphicsPath path = new GraphicsPath();
        float d = rad * 2f;
        if (d > rect.Width) d = rect.Width;
        if (d > rect.Height) d = rect.Height;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void OnPaint(PaintEventArgs pevent) {
        Graphics g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color parentBg = this.Parent != null ? this.Parent.BackColor : Color.White;
        g.Clear(parentBg);
        bool enabled = this.Enabled;

        float offset = this.ShadowOffset;
        float bodyW = (float)this.Width - 1f - offset;
        float bodyH = (float)this.Height - 1f - offset;
        if (bodyW < 4f) bodyW = 4f;
        if (bodyH < 4f) bodyH = 4f;

        Color curShadowCol = enabled ? this.ShadowColor : Color.FromArgb(60, 32, 28, 48);
        Color curBorderCol = enabled ? this.BorderColor : Color.FromArgb(160, 165, 175);
        Color currentOutlineColor = enabled ? OutlineColor : Color.FromArgb(156, 163, 175);
        Color currentIconColor = enabled ? IconColor : Color.FromArgb(156, 163, 175);
        Color currentForeColor = enabled ? (IsOutline ? OutlineColor : this.ForeColor) : Color.FromArgb(156, 163, 175);

        if (!isPressed || !enabled) {
            RectangleF sRect = new RectangleF(offset, offset, bodyW, bodyH);
            using (GraphicsPath sPath = CreateRoundPath(sRect, (float)BorderRadius))
            using (SolidBrush sBrush = new SolidBrush(curShadowCol)) {
                g.FillPath(sBrush, sPath);
            }
        }

        float curX = (isPressed && enabled) ? offset : 0f;
        float curY = (isPressed && enabled) ? offset : 0f;
        RectangleF bodyRect = new RectangleF(curX, curY, bodyW, bodyH);

        using (GraphicsPath bodyPath = CreateRoundPath(bodyRect, (float)BorderRadius)) {
            if (IsOutline) {
                Color bgColor = enabled ? (isHovered ? OutlineHoverBgColor : parentBg) : parentBg;
                using (SolidBrush brush = new SolidBrush(bgColor)) g.FillPath(brush, bodyPath);
                using (Pen pen = new Pen(currentOutlineColor, 1.3f)) g.DrawPath(pen, bodyPath);
            } else {
                Color bgColor = enabled ? (isHovered ? HoverColor : NormalColor) : Color.FromArgb(209, 213, 219);
                using (SolidBrush brush = new SolidBrush(bgColor)) g.FillPath(brush, bodyPath);
                using (Pen pen = new Pen(curBorderCol, 1.3f)) g.DrawPath(pen, bodyPath);
            }
        }

        Color fg = currentForeColor;
        string[] parts = this.Text.Split('\n');
        string iconStr = "";
        string mainStr = parts[0];
        string subStr = parts.Length > 1 ? parts[1].Trim() : "";
        if (!ShowIcon) {
            int spaceIdx = mainStr.IndexOf(' ');
            if (spaceIdx == 1 || spaceIdx == 2) {
                iconStr = mainStr.Substring(0, spaceIdx);
                mainStr = mainStr.Substring(spaceIdx + 1);
            }
        }
        float iconPt;
        if (LargeIconDualRow && !string.IsNullOrEmpty(subStr)) {
            iconPt = this.Font.Size + 4.0f * DpiFont.Scale;
        } else {
            iconPt = this.Font.Size + 0.5f * DpiFont.Scale;
        }
        using (Font subFont = new Font(this.Font.FontFamily, this.Font.Size - 1.5f * DpiFont.Scale, FontStyle.Regular))
        using (Font iconFont = DpiFont.Get("Segoe UI Emoji", iconPt, FontStyle.Regular)) {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            SizeF sIcon = string.IsNullOrEmpty(iconStr) ? new SizeF(0, 0) : TextRenderer.MeasureText(g, iconStr, iconFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            SizeF sMain = g.MeasureString(mainStr, this.Font);
            SizeF sSub = string.IsNullOrEmpty(subStr) ? new SizeF(0, 0) : g.MeasureString(subStr, subFont);
            float totalH = string.IsNullOrEmpty(subStr) ? sMain.Height : (sMain.Height + sSub.Height - 4);
            float textStartY = (CustomTextOffsetY >= 0) ? (bodyRect.Y + (float)CustomTextOffsetY) : (bodyRect.Y + (bodyRect.Height - totalH) / 2f);
            float iconW = 0f;
            int drawIconSize = 10;
            float iconPadding = 6f;
            if (ShowIcon) {
                iconW = drawIconSize + iconPadding;
            } else if (!string.IsNullOrEmpty(iconStr)) {
                iconW = sIcon.Width + 4f;
            }
            if (LargeIconDualRow && !string.IsNullOrEmpty(subStr)) {
                float lgIconPadding = 6.0f;
                float lgIconW = sIcon.Width + lgIconPadding;
                float maxContentW = Math.Max(sMain.Width, sSub.Width);
                float coreW = lgIconW + maxContentW;
                float iconStartX = bodyRect.X + (bodyRect.Width - coreW) / 2f;
                float textLeftX = iconStartX + lgIconW;
                float minLeft = bodyRect.X + 3.5f;
                if (iconStartX < minLeft) {
                    float shift = minLeft - iconStartX;
                    iconStartX += shift;
                    textLeftX += shift;
                }
                float minRightMargin = 3.5f;
                if (textLeftX + maxContentW > bodyRect.Right - minRightMargin) {
                    float over = (textLeftX + maxContentW) - (bodyRect.Right - minRightMargin);
                    if (iconStartX - over >= minLeft) {
                        iconStartX -= over;
                        textLeftX -= over;
                    }
                }
                if (!string.IsNullOrEmpty(iconStr)) {
                    float iconY = bodyRect.Y + (bodyRect.Height - sIcon.Height) / 2f;
                    TextRenderer.DrawText(g, iconStr, iconFont, new Point((int)iconStartX, (int)iconY), fg, Color.Transparent, TextFormatFlags.NoPadding);
                }
                Color subColor = Color.FromArgb(160, fg.R, fg.G, fg.B);
                using (SolidBrush fgBrush = new SolidBrush(fg))
                using (SolidBrush subBrush = new SolidBrush(subColor)) {
                    g.DrawString(mainStr, this.Font, fgBrush, textLeftX, textStartY);
                    g.DrawString(subStr, subFont, subBrush, textLeftX, textStartY + sMain.Height - 3);
                }
            } else if (!string.IsNullOrEmpty(subStr)) {
                float mainStartX = bodyRect.X + (bodyRect.Width - sMain.Width) / 2f;
                float row2StartX = bodyRect.X + (bodyRect.Width - sSub.Width) / 2f;
                float iconStartX = mainStartX - iconW;
                if (iconStartX < bodyRect.X + 4f) {
                    float shift = (bodyRect.X + 4f) - iconStartX;
                    iconStartX += shift;
                    mainStartX += shift;
                }
                if (ShowIcon) {
                    float circleY = bodyRect.Y + (bodyRect.Height - drawIconSize) / 2f;
                    using (SolidBrush iconBrush = new SolidBrush(currentIconColor)) {
                        g.FillEllipse(iconBrush, iconStartX, circleY, drawIconSize, drawIconSize);
                    }
                } else if (!string.IsNullOrEmpty(iconStr)) {
                    float iconY = textStartY + (sMain.Height - sIcon.Height) / 2f;
                    TextRenderer.DrawText(g, iconStr, iconFont, new Point((int)iconStartX, (int)iconY), fg, Color.Transparent, TextFormatFlags.NoPadding);
                }
                Color subColor = Color.FromArgb(160, fg.R, fg.G, fg.B);
                using (SolidBrush fgBrush = new SolidBrush(fg))
                using (SolidBrush subBrush = new SolidBrush(subColor)) {
                    g.DrawString(mainStr, this.Font, fgBrush, mainStartX, textStartY);
                    g.DrawString(subStr, subFont, subBrush, row2StartX, textStartY + sMain.Height - 3);
                }
            } else {
                float row1TotalW = iconW + sMain.Width;
                float row1StartX = bodyRect.X + (bodyRect.Width - row1TotalW) / 2f;
                if (ShowIcon) {
                    float circleY = bodyRect.Y + (bodyRect.Height - drawIconSize) / 2f;
                    using (SolidBrush iconBrush = new SolidBrush(currentIconColor)) {
                        g.FillEllipse(iconBrush, row1StartX, circleY, drawIconSize, drawIconSize);
                    }
                } else if (!string.IsNullOrEmpty(iconStr)) {
                    float iconY = (bodyRect.Y + (bodyRect.Height - sIcon.Height) / 2f);
                    TextRenderer.DrawText(g, iconStr, iconFont, new Point((int)row1StartX, (int)iconY), fg, Color.Transparent, TextFormatFlags.NoPadding);
                }
                using (SolidBrush fgBrush = new SolidBrush(fg)) {
                    g.DrawString(mainStr, this.Font, fgBrush, row1StartX + iconW, textStartY);
                }
            }
        }
    }
}
public class ModernTextBox : Control {
    private TextBox _innerTb;
    private bool _isFocused = false;
    public Color BorderColor { get; set; }
    public Color FocusBorderColor { get; set; }
    public Color DisabledBackColor { get; set; }
    public Color DisabledBorderColor { get; set; }
    public Color DisabledForeColor { get; set; }
    public string PlaceholderText { get; set; }
    public TextBox InnerTextBox { get { return _innerTb; } }
    public override string Text {
        get { return _innerTb != null ? _innerTb.Text : base.Text; }
        set {
            if (_innerTb != null) _innerTb.Text = value;
            base.Text = value;
            if (!this.Enabled) this.Invalidate();
        }
    }
    public override Color BackColor {
        get { return base.BackColor; }
        set {
            base.BackColor = value;
            if (_innerTb != null) _innerTb.BackColor = value;
        }
    }
    public override Color ForeColor {
        get { return _innerTb != null ? _innerTb.ForeColor : base.ForeColor; }
        set {
            if (_innerTb != null) _innerTb.ForeColor = value;
            base.ForeColor = value;
        }
    }
    public new event EventHandler TextChanged;
    public ModernTextBox() {
        this.SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        this.BackColor = Color.White;
        this.BorderColor = Color.FromArgb(209, 213, 219);
        this.FocusBorderColor = Color.FromArgb(59, 130, 246);
        this.DisabledBackColor = Color.FromArgb(218, 215, 207);
        this.DisabledBorderColor = Color.FromArgb(196, 192, 182);
        this.DisabledForeColor = Theme.ColorTextDisabled;
        this.PlaceholderText = "";
        this.Size = new Size(312, 26);
        _innerTb = new TextBox();
        _innerTb.BorderStyle = BorderStyle.None;
        _innerTb.BackColor = Color.White;
        _innerTb.ForeColor = Color.FromArgb(17, 24, 39);
        _innerTb.Font = DpiFont.Get("Microsoft YaHei UI", 9.0f, FontStyle.Regular);
        _innerTb.Location = new Point(7, 4);
        _innerTb.Width = this.Width - 14;
        _innerTb.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _innerTb.GotFocus += (s, e) => { _isFocused = true; this.Invalidate(); };
        _innerTb.LostFocus += (s, e) => { _isFocused = false; this.Invalidate(); };
        _innerTb.TextChanged += (s, e) => {
            if (this.TextChanged != null) this.TextChanged(this, e);
        };
        this.Controls.Add(_innerTb);
        this.Click += (s, e) => { if (this.Enabled && _innerTb != null && _innerTb.Visible) { _innerTb.Focus(); } };
    }
    protected override void OnEnabledChanged(EventArgs e) {
        if (!this.Enabled) _isFocused = false;
        if (_innerTb != null) {
            _innerTb.Enabled = this.Enabled;
            _innerTb.Visible = this.Enabled;
        }
        this.Invalidate();
        base.OnEnabledChanged(e);
    }
    protected override void OnResize(EventArgs e) {
        base.OnResize(e);
        if (_innerTb != null) {
            _innerTb.Width = this.Width - 14;
            _innerTb.Top = (this.Height - _innerTb.Height) / 2;
        }
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(this.Parent != null ? this.Parent.BackColor : Theme.ColorPanelBg);
        Rectangle r = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
        int radius = 4;
        using (GraphicsPath path = new GraphicsPath()) {
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            Color fillColor = this.Enabled ? this.BackColor : this.DisabledBackColor;
            using (SolidBrush br = new SolidBrush(fillColor)) {
                g.FillPath(br, path);
            }
            Color penColor = !this.Enabled ? this.DisabledBorderColor : (_isFocused ? this.FocusBorderColor : this.BorderColor);
            float penW = (this.Enabled && _isFocused) ? 1.5f : 1.0f;
            using (Pen pen = new Pen(penColor, penW)) {
                g.DrawPath(pen, path);
            }
        }
        if (!this.Enabled) {
            string rawText = (_innerTb != null) ? (_innerTb.Text ?? "") : (base.Text ?? "");
            bool isPlaceholder = string.IsNullOrEmpty(rawText);
            string drawText;
            if (!isPlaceholder && _innerTb != null && (_innerTb.UseSystemPasswordChar || _innerTb.PasswordChar != '\0')) {
                drawText = new string('●', rawText.Length);
            } else {
                drawText = isPlaceholder ? (this.PlaceholderText ?? "") : rawText;
            }
            if (!string.IsNullOrEmpty(drawText)) {
                Rectangle textRect = new Rectangle(7, 1, Math.Max(4, this.Width - 14), Math.Max(4, this.Height - 2));
                Font drawFont = (_innerTb != null && _innerTb.Font != null) ? _innerTb.Font : this.Font;
                Color textCol = isPlaceholder ? Color.FromArgb(156, 162, 168) : this.DisabledForeColor;
                TextRenderer.DrawText(
                    g,
                    drawText,
                    drawFont,
                    textRect,
                    textCol,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }
    }
}
}
