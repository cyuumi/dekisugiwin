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

// Custom GDI+ menus, navigation buttons, tab pills, and double-buffered containers.
namespace dekisugiwin.UI.Controls
{
public class StatusMenuItem : ToolStripMenuItem {
    public StatusMenuItem(string text) : base(text) {}
    public override bool CanSelect {
        get { return false; }
    }
    public override bool Selected {
        get { return false; }
    }
    protected override bool DismissWhenClicked {
        get { return false; }
    }
    protected override void OnClick(EventArgs e) {
    }
}
public class CompactMenuRenderer : ToolStripProfessionalRenderer {
    public CompactMenuRenderer() : base() {}
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) {
        if (e.Item is StatusMenuItem || (e.Item.Tag != null && e.Item.Tag.ToString() == "Status")) {
            return;
        }
        base.OnRenderMenuItemBackground(e);
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
        if (e.Item is StatusMenuItem || (e.Item.Tag != null && e.Item.Tag.ToString() == "Status")) {
            e.TextColor = e.Item.ForeColor;
            Rectangle r = e.TextRectangle;
            r.X += 2;
            e.TextRectangle = r;
        }
        base.OnRenderItemText(e);
    }
}
public class CompactContextMenuStrip : ContextMenuStrip {
    public int MinCompactWidth { get; set; }
    public CompactContextMenuStrip() : base() {
        ShowImageMargin = false;
        ShowCheckMargin = false;
        Padding = new Padding(0, 4, 0, 4);
        MinCompactWidth = 108;
        Renderer = new CompactMenuRenderer();
        this.Font = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Regular);
    }
    protected override void OnItemClicked(ToolStripItemClickedEventArgs e) {
        if (e.ClickedItem is StatusMenuItem || (e.ClickedItem != null && e.ClickedItem.Tag != null && e.ClickedItem.Tag.ToString() == "Status")) {
            return;
        }
        base.OnItemClicked(e);
    }
    private int CalculateCompactWidth() {
        int maxTextWidth = 0;
        foreach (ToolStripItem item in this.Items) {
            if (item.Available && !string.IsNullOrEmpty(item.Text) && !(item is ToolStripSeparator)) {
                Font f = item.Font ?? this.Font;
                Size sz = TextRenderer.MeasureText(item.Text, f);
                if (sz.Width > maxTextWidth) maxTextWidth = sz.Width;
            }
        }
        int neededWidth = maxTextWidth + 24;
        if (neededWidth < MinCompactWidth) neededWidth = MinCompactWidth;
        return neededWidth;
    }
    public override Size GetPreferredSize(Size constrainingSize) {
        return new Size(CalculateCompactWidth(), base.GetPreferredSize(constrainingSize).Height);
    }
    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified) {
        base.SetBoundsCore(x, y, CalculateCompactWidth(), height, specified);
    }
}
public class NavRailButton : Control {
    private bool _active = false;
    private bool _hover = false;
    private bool _isMouseDown = false;
    private Dictionary<string, Image> _renderedIconCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
    protected override void Dispose(bool disposing) {
        if (disposing && _renderedIconCache != null) {
            foreach (var kv in _renderedIconCache) {
                if (kv.Value != null) { try { kv.Value.Dispose(); } catch {} }
            }
            _renderedIconCache.Clear();
        }
        base.Dispose(disposing);
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        _isMouseDown = true;
        this.Invalidate();
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) {
        _isMouseDown = false;
        this.Invalidate();
        base.OnMouseUp(e);
    }
    public string IconText { get; set; }
    public string IconSvgTemplate { get; set; }
    public string Title { get; set; }
    public string SubTitle { get; set; }
    public Color ActiveColor { get; set; }
    public Color NormalColor { get; set; }
    public Color HoverBgColor { get; set; }
    public Color ActiveBgColor { get; set; }
    public int IconSize { get; set; }
    public bool IsActionOnly { get; set; }
    private bool _showRedDot = false;
    public bool ShowRedDot {
        get { return _showRedDot; }
        set {
            if (_showRedDot != value) {
                _showRedDot = value;
                this.Invalidate();
            }
        }
    }
    public bool Active {
        get { return _active; }
        set {
            if (IsActionOnly) return;
            if (_active != value) {
                _active = value;
                this.Invalidate();
            }
            if (value && this.Parent != null) {
                foreach (Control c in this.Parent.Controls) {
                    if (c != this && c is NavRailButton) {
                        NavRailButton other = (NavRailButton)c;
                        if (!other.IsActionOnly && other._active) {
                            other._active = false;
                            other.Invalidate();
                        }
                    }
                }
            }
        }
    }
    public void PerformClick() {
        this.OnClick(EventArgs.Empty);
    }
    public NavRailButton() {
        this.SetStyle(ControlStyles.OptimizedDoubleBuffer |
                      ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.UserPaint |
                      ControlStyles.ResizeRedraw, true);
        this.Size = new Size(48, 60);
        this.Cursor = Cursors.Hand;
        this.IconText = "";
        this.IconSvgTemplate = "";
        this.Title = "";
        this.SubTitle = "";
        this.IconSize = 21;
        this.IsActionOnly = false;
        this.ActiveColor = Color.FromArgb(146, 61, 77);
        this.NormalColor = Color.FromArgb(110, 116, 124);
        this.HoverBgColor = Color.FromArgb(230, 228, 222);
        this.ActiveBgColor = Color.FromArgb(146, 61, 77);
    }
    protected override void OnMouseEnter(EventArgs e) {
        _hover = true;
        this.Invalidate();
        base.OnMouseEnter(e);
    }
    protected override void OnMouseLeave(EventArgs e) {
        _hover = false;
        this.Invalidate();
        base.OnMouseLeave(e);
    }
    private Image GetCachedSvgImage(Color color) {
        if (string.IsNullOrEmpty(this.IconSvgTemplate)) return null;
        string hex = string.Format("#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B);
        string cacheKey = hex + "_" + this.IconSize;
        Image img;
        if (_renderedIconCache.TryGetValue(cacheKey, out img)) {
            return img;
        }
        try {
            string rawSvg = this.IconSvgTemplate;
            if (rawSvg.Contains("{COLOR}")) {
                rawSvg = rawSvg.Replace("{COLOR}", hex);
            } else if (rawSvg.Contains("currentColor")) {
                rawSvg = rawSvg.Replace("currentColor", hex);
            }
            Bitmap bmp = SvgRenderer.RenderSvgToBitmap(rawSvg, this.IconSize, this.IconSize);
            if (bmp != null) {
                _renderedIconCache[cacheKey] = bmp;
                return bmp;
            }
        } catch {}
        return null;
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        Color bgCol = this.Parent != null ? this.Parent.BackColor : SystemColors.Control;
        using (SolidBrush bBg = new SolidBrush(bgCol)) {
            g.FillRectangle(bBg, this.ClientRectangle);
        }
        Rectangle rect = new Rectangle(2, 2, this.Width - 4, this.Height - 4);
        float radius = 7f;
        bool isHighlighted = (_active && !IsActionOnly) || _isMouseDown;
        if (isHighlighted) {
            using (GraphicsPath path = GetRoundedPath(rect, radius))
            using (SolidBrush bAct = new SolidBrush(this.ActiveBgColor)) {
                g.FillPath(bAct, path);
            }
        } else if (_hover) {
            using (GraphicsPath path = GetRoundedPath(rect, radius))
            using (SolidBrush bHov = new SolidBrush(HoverBgColor)) {
                g.FillPath(bHov, path);
            }
        }
        Color textCol = isHighlighted ? Color.White : (_hover ? Color.FromArgb(45, 51, 57) : NormalColor);
        Color subTextCol = isHighlighted ? Color.FromArgb(245, 235, 235) : (_hover ? Color.FromArgb(100, 108, 115) : Color.FromArgb(140, 146, 154));
        Image svgImg = GetCachedSvgImage(textCol);
        using (Font fIcon = DpiFont.Get("Segoe UI Emoji", 14f, FontStyle.Regular))
        using (Font fText = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Bold))
        using (Font fSub = DpiFont.Get("Microsoft YaHei UI", 6.75f, FontStyle.Bold))
        using (SolidBrush bText = new SolidBrush(textCol))
        using (SolidBrush bSub = new SolidBrush(subTextCol)) {
            SizeF sIcon = svgImg != null ? new SizeF(svgImg.Width, svgImg.Height) : g.MeasureString(this.IconText ?? "", fIcon);
            SizeF sText = g.MeasureString(this.Title ?? "", fText);
            SizeF sSub = !string.IsNullOrEmpty(this.SubTitle) ? g.MeasureString(this.SubTitle, fSub) : SizeF.Empty;
            float gap1 = 2.5f;
            float gap2 = 0.5f;
            float totalH = sIcon.Height + gap1 + sText.Height;
            if (!string.IsNullOrEmpty(this.SubTitle)) {
                totalH += gap2 + sSub.Height;
            }
            float startY = (this.Height - totalH) / 2f;
            float iconX = (this.Width - sIcon.Width) / 2f;
            float iconY = startY;
            if (svgImg != null) {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(svgImg, iconX, iconY, sIcon.Width, sIcon.Height);
            } else {
                g.DrawString(this.IconText ?? "", fIcon, bText, iconX, iconY);
            }
            float textX = (this.Width - sText.Width) / 2f;
            float textY = iconY + sIcon.Height + gap1;
            g.DrawString(this.Title ?? "", fText, bText, textX, textY);
            if (!string.IsNullOrEmpty(this.SubTitle)) {
                float subX = (this.Width - sSub.Width) / 2f;
                float subY = textY + sText.Height + gap2;
                g.DrawString(this.SubTitle, fSub, bSub, subX, subY);
            }
        }
        if (this.ShowRedDot) {
            float dotRadius = 3.5f;
            float dotX = this.Width - 9f;
            float dotY = 7f;
            using (SolidBrush bDot = new SolidBrush(Color.FromArgb(235, 68, 90))) {
                g.FillEllipse(bDot, dotX - dotRadius, dotY - dotRadius, dotRadius * 2, dotRadius * 2);
            }
            using (Pen pDot = new Pen(Color.White, 1.2f)) {
                g.DrawEllipse(pDot, dotX - dotRadius, dotY - dotRadius, dotRadius * 2, dotRadius * 2);
            }
        }
    }
    private static GraphicsPath GetRoundedPath(Rectangle r, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
public class TabPillButton : Control {
    private bool _active = false;
    private bool _hover = false;
    private string _title = "Tab";
    private string _subTitle = "";
    private string _badge = "";
    public string Title {
        get { return _title; }
        set {
            if (_title != value) {
                _title = value;
                this.Invalidate();
            }
        }
    }
    public string SubTitle {
        get { return _subTitle; }
        set {
            if (_subTitle != value) {
                _subTitle = value;
                this.Invalidate();
            }
        }
    }
    public string Badge {
        get { return _badge; }
        set {
            if (_badge != value) {
                _badge = value;
                this.Invalidate();
            }
        }
    }
    public Color ActiveBg { get; set; }
    public Color ActiveFg { get; set; }
    public Color NormalBg { get; set; }
    public Color NormalFg { get; set; }
    public Color BorderCol { get; set; }
    public bool Active {
        get { return _active; }
        set {
            if (_active != value) {
                _active = value;
                this.Invalidate();
            }
            if (value && this.Parent != null) {
                foreach (Control c in this.Parent.Controls) {
                    if (c != this && c is TabPillButton) {
                        TabPillButton other = (TabPillButton)c;
                        if (other._active) {
                            other._active = false;
                            other.Invalidate();
                        }
                    }
                }
            }
        }
    }
    public void PerformClick() {
        this.OnClick(EventArgs.Empty);
    }
    public TabPillButton() {
        this.SetStyle(ControlStyles.OptimizedDoubleBuffer |
                      ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.UserPaint |
                      ControlStyles.ResizeRedraw, true);
        this.Size = new Size(130, 34);
        this.Cursor = Cursors.Hand;
        this.Title = "Tab";
        this.SubTitle = "";
        this.Badge = "";
        this.ActiveBg = Color.FromArgb(146, 61, 77);
        this.ActiveFg = Color.White;
        this.NormalBg = Color.FromArgb(245, 244, 240);
        this.NormalFg = Color.FromArgb(50, 58, 64);
        this.BorderCol = Color.FromArgb(216, 213, 204);
    }
    protected override void OnMouseEnter(EventArgs e) {
        _hover = true;
        this.Invalidate();
        base.OnMouseEnter(e);
    }
    protected override void OnMouseLeave(EventArgs e) {
        _hover = false;
        this.Invalidate();
        base.OnMouseLeave(e);
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        Color parentBg = this.Parent != null ? this.Parent.BackColor : SystemColors.Control;
        using (SolidBrush bBg = new SolidBrush(parentBg)) {
            g.FillRectangle(bBg, this.ClientRectangle);
        }
        Rectangle rect = new Rectangle(1, 1, this.Width - 3, this.Height - 3);
        float radius = 7f;
        Color bg = _active ? this.ActiveBg : (_hover ? Color.FromArgb(255, 255, 255) : this.NormalBg);
        Color border = _active ? this.ActiveBg : (_hover ? Color.FromArgb(195, 191, 182) : this.BorderCol);
        using (GraphicsPath path = GetRoundedPath(rect, radius))
        using (SolidBrush bFill = new SolidBrush(bg))
        using (Pen pBorder = new Pen(border, 1f)) {
            g.FillPath(bFill, path);
            g.DrawPath(pBorder, path);
        }
        if (!string.IsNullOrEmpty(this.SubTitle)) {
            using (Font fZh = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Bold))
            using (Font fEn = DpiFont.Get("Microsoft YaHei UI", 6.75f, FontStyle.Regular))
            using (SolidBrush bZh = new SolidBrush(_active ? this.ActiveFg : this.NormalFg))
            using (SolidBrush bEn = new SolidBrush(_active ? Color.FromArgb(242, 235, 237) : Color.FromArgb(120, 126, 134))) {
                string t = this.Title ?? "";
                string sub = this.SubTitle ?? "";
                SizeF sZh = g.MeasureString(t, fZh);
                SizeF sEn = g.MeasureString(sub, fEn);
                float maxTextW = Math.Max(sZh.Width, sEn.Width);
                float topY = 3.6f;
                float botY = 17.6f;
                if (!string.IsNullOrEmpty(this.Badge)) {
                    using (Font fBadge = DpiFont.Get("Microsoft YaHei UI", 7.5f, FontStyle.Bold))
                    using (StringFormat sfBadge = new StringFormat(StringFormat.GenericTypographic)) {
                        sfBadge.Alignment = StringAlignment.Center;
                        sfBadge.LineAlignment = StringAlignment.Center;
                        sfBadge.FormatFlags |= StringFormatFlags.NoWrap;
                        SizeF sB = g.MeasureString(this.Badge, fBadge, PointF.Empty, StringFormat.GenericTypographic);
                        int badgeH = 15;
                        int badgeW = (int)Math.Ceiling(Math.Max(18f, sB.Width + 10f));
                        float totalW = maxTextW + 5f + badgeW;
                        float startX = (this.Width - totalW) / 2f;
                        g.DrawString(t, fZh, bZh, startX + (maxTextW - sZh.Width) / 2f, topY);
                        g.DrawString(sub, fEn, bEn, startX + (maxTextW - sEn.Width) / 2f, botY);
                        int bX = (int)Math.Round(startX + maxTextW + 5f);
                        int bY = (int)Math.Round((this.Height - badgeH) / 2f);
                        Rectangle bRect = new Rectangle(bX, bY, badgeW, badgeH);
                        Color badgeBg = _active ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(226, 222, 214);
                        Color badgeFg = _active ? Color.White : Color.FromArgb(100, 105, 112);
                        using (GraphicsPath bPath = GetRoundedPath(bRect, 7f))
                        using (SolidBrush bBBrush = new SolidBrush(badgeBg))
                        using (SolidBrush bBFg = new SolidBrush(badgeFg)) {
                            g.FillPath(bBBrush, bPath);
                            PointF bCenter = new PointF(bRect.X + bRect.Width / 2f + 0.4f, bRect.Y + bRect.Height / 2f - 1.2f);
                            g.DrawString(this.Badge, fBadge, bBFg, bCenter, sfBadge);
                        }
                    }
                } else {
                    float startX = (this.Width - maxTextW) / 2f;
                    g.DrawString(t, fZh, bZh, startX + (maxTextW - sZh.Width) / 2f, topY);
                    g.DrawString(sub, fEn, bEn, startX + (maxTextW - sEn.Width) / 2f, botY);
                }
            }
        } else {
            using (Font fText = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Bold))
            using (SolidBrush bText = new SolidBrush(_active ? this.ActiveFg : this.NormalFg)) {
                string t = this.Title ?? "";
                SizeF sT = g.MeasureString(t, fText);
                if (!string.IsNullOrEmpty(this.Badge)) {
                    using (Font fBadge = DpiFont.Get("Microsoft YaHei UI", 7.5f, FontStyle.Bold))
                    using (StringFormat sfBadge = new StringFormat(StringFormat.GenericTypographic)) {
                        sfBadge.Alignment = StringAlignment.Center;
                        sfBadge.LineAlignment = StringAlignment.Center;
                        sfBadge.FormatFlags |= StringFormatFlags.NoWrap;
                        SizeF sB = g.MeasureString(this.Badge, fBadge, PointF.Empty, StringFormat.GenericTypographic);
                        int badgeH = 16;
                        int badgeW = (int)Math.Ceiling(Math.Max(20f, sB.Width + 10f));
                        float totalW = sT.Width + 6f + badgeW;
                        float startX = (this.Width - totalW) / 2f;
                        float textY = (this.Height - sT.Height) / 2f;
                        g.DrawString(t, fText, bText, startX, textY);
                        int bX = (int)Math.Round(startX + sT.Width + 6f);
                        int bY = (int)Math.Round((this.Height - badgeH) / 2f);
                        Rectangle bRect = new Rectangle(bX, bY, badgeW, badgeH);
                        Color badgeBg = _active ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(228, 225, 218);
                        Color badgeFg = _active ? Color.White : Color.FromArgb(100, 105, 112);
                        using (GraphicsPath bPath = GetRoundedPath(bRect, 8f))
                        using (SolidBrush bBBrush = new SolidBrush(badgeBg))
                        using (SolidBrush bBFg = new SolidBrush(badgeFg)) {
                            g.FillPath(bBBrush, bPath);
                            g.DrawString(this.Badge, fBadge, bBFg, new PointF(bRect.X + bRect.Width / 2f + 0.4f, bRect.Y + bRect.Height / 2f - 1.2f), sfBadge);
                        }
                    }
                } else {
                    float startX = (this.Width - sT.Width) / 2f;
                    float textY = (this.Height - sT.Height) / 2f;
                    g.DrawString(t, fText, bText, startX, textY);
                }
            }
        }
    }
    private static GraphicsPath GetRoundedPath(Rectangle r, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

public class CompositedForm : Form {
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetClassLong")]
    private static extern uint SetClassLong32(IntPtr hWnd, int nIndex, uint dwNewLong);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetClassLongPtr")]
    private static extern IntPtr SetClassLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    private IntPtr _smallIconHandle = IntPtr.Zero;
    private IntPtr _bigIconHandle = IntPtr.Zero;
    public CompositedForm() {
        this.DoubleBuffered = true;
        this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        this.UpdateStyles();
    }
    public void SetPersistentWindowIcons(IntPtr smallIcon, IntPtr bigIcon) {
        if (smallIcon != IntPtr.Zero) _smallIconHandle = smallIcon;
        if (bigIcon != IntPtr.Zero) _bigIconHandle = bigIcon;
        if (this.IsHandleCreated) {
            ApplyNativeWindowIcons();
        }
    }
    private static void WriteClassIcon(IntPtr hWnd, int nIndex, IntPtr hIcon) {
        if (hWnd == IntPtr.Zero || hIcon == IntPtr.Zero) return;
        try {
            if (IntPtr.Size == 8) SetClassLongPtr64(hWnd, nIndex, hIcon);
            else SetClassLong32(hWnd, nIndex, unchecked((uint)hIcon.ToInt32()));
        } catch {}
    }
    private void ApplyNativeWindowIcons() {
        if (!this.IsHandleCreated) return;
        try {
            IntPtr hWnd = this.Handle;
            if (hWnd == IntPtr.Zero) return;
            IntPtr bigH = (_bigIconHandle != IntPtr.Zero) ? _bigIconHandle : (this.Icon != null ? this.Icon.Handle : IntPtr.Zero);
            IntPtr smallH = (_smallIconHandle != IntPtr.Zero) ? _smallIconHandle : bigH;
            if (smallH != IntPtr.Zero) {
                SendMessage(hWnd, 0x0080, IntPtr.Zero, smallH);
                WriteClassIcon(hWnd, -34, smallH);
            }
            if (bigH != IntPtr.Zero) {
                SendMessage(hWnd, 0x0080, (IntPtr)1, bigH);
                WriteClassIcon(hWnd, -14, bigH);
            }
        } catch {}
    }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        ApplyNativeWindowIcons();
    }
    protected override CreateParams CreateParams {
        get {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED: force entire window tree to composite in off-screen buffer
            cp.ExStyle &= ~0x00000001; // drop WS_EX_DLGMODALFRAME: removes the caption/client seam under GDI scaling
            return cp;
        }
    }
    protected override void WndProc(ref Message m) {
        if (m.Msg == 0x007F) {
            int iconKind = m.WParam.ToInt32();
            if (iconKind == 1) {
                IntPtr bigH = (_bigIconHandle != IntPtr.Zero) ? _bigIconHandle : (this.Icon != null ? this.Icon.Handle : IntPtr.Zero);
                if (bigH != IntPtr.Zero) {
                    m.Result = bigH;
                    return;
                }
            } else {
                IntPtr smallH = (_smallIconHandle != IntPtr.Zero) ? _smallIconHandle : (_bigIconHandle != IntPtr.Zero ? _bigIconHandle : (this.Icon != null ? this.Icon.Handle : IntPtr.Zero));
                if (smallH != IntPtr.Zero) {
                    m.Result = smallH;
                    return;
                }
            }
        }
        if (m.Msg == 0x007E || m.Msg == 0x02E0) {
            TaskbarTracker.SignalRefresh();
        }
        base.WndProc(ref m);
        // After non-client paint, cover the 2px strip right above the client area with BackColor
        if ((m.Msg == 0x0085 || m.Msg == 0x0086 || m.Msg == 0x000F) && this.IsHandleCreated) {
            IntPtr hdc = GetWindowDC(this.Handle);
            if (hdc == IntPtr.Zero) return;
            try {
                Point pt = this.PointToScreen(Point.Empty);
                int top = pt.Y - this.Top;
                int left = pt.X - this.Left;
                if (top > 2) {
                    using (Graphics g = Graphics.FromHdc(hdc))
                    using (SolidBrush b = new SolidBrush(this.BackColor)) {
                        g.FillRectangle(b, left, top - 2, this.ClientSize.Width, 2);
                    }
                }
            } catch {
            } finally {
                ReleaseDC(this.Handle, hdc);
            }
        }
    }
}
public class CompositedPanel : Panel {
    public CompositedPanel() {
        this.DoubleBuffered = true;
        this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        this.UpdateStyles();
    }
    // 阻止 WinForms 在内部卡片/按钮获得焦点时擅自将滚动条跳回顶部或跳转位置
    protected override Point ScrollToControl(Control activeControl) {
        return this.DisplayRectangle.Location;
    }
    protected override void OnScroll(ScrollEventArgs se) {
        base.OnScroll(se);
        this.Invalidate(true);
    }
    protected override void OnMouseWheel(MouseEventArgs e) {
        base.OnMouseWheel(e);
        this.Invalidate(true);
    }
    protected override void WndProc(ref Message m) {
        base.WndProc(ref m);
        if (m.Msg == 0x0115 || m.Msg == 0x0114 || m.Msg == 0x020A) {
            this.Invalidate(true);
        }
    }
}
public class ProxyGridPanel : Panel {
    public float BorderRadius { get; set; }
    private Color _cardBgColor = Color.FromArgb(255, 255, 255);
    public Color CardBgColor {
        get { return _cardBgColor; }
        set {
            _cardBgColor = value;
            this.BackColor = value;
        }
    }
    public Color CardBorderColor { get; set; }

    public ProxyGridPanel() {
        this.DoubleBuffered = true;
        this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        this.UpdateStyles();
        this.BorderRadius = 7f;
        this.CardBgColor = Color.FromArgb(255, 255, 255);
        this.BackColor = Color.FromArgb(255, 255, 255);
        this.CardBorderColor = Color.FromArgb(160, 155, 145);
    }

    private static GraphicsPath GetBottomRoundedFillPath(Rectangle r, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        path.AddLine(r.Right, r.Y - 1, r.Right, r.Bottom - radius);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.AddLine(r.X, r.Bottom - radius, r.X, r.Y - 1);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath GetBottomRoundedStrokePath(Rectangle r, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        path.AddLine(r.Right, r.Y - 1, r.Right, r.Bottom - radius);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.AddLine(r.X, r.Bottom - radius, r.X, r.Y - 1);
        return path;
    }

    protected override void OnPaintBackground(PaintEventArgs e) {
        Color parentBg = this.Parent != null ? this.Parent.BackColor : SystemColors.Control;
        using (SolidBrush bBg = new SolidBrush(parentBg)) {
            e.Graphics.FillRectangle(bBg, this.ClientRectangle);
        }
    }

    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle rect = new Rectangle(1, 0, this.Width - 3, this.Height - 2);
        if (rect.Width > 4 && rect.Height > 4) {
            using (GraphicsPath fillPath = GetBottomRoundedFillPath(rect, this.BorderRadius))
            using (GraphicsPath strokePath = GetBottomRoundedStrokePath(rect, this.BorderRadius))
            using (SolidBrush bFill = new SolidBrush(this.CardBgColor))
            using (Pen pBorder = new Pen(this.CardBorderColor, 1f)) {
                g.FillPath(bFill, fillPath);
                g.DrawPath(pBorder, strokePath);
            }
        }
        base.OnPaint(e);
    }
}
}
