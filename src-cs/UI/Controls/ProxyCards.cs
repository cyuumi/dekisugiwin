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
// Custom drawn proxy provider, group header, and individual node card controls.
public class ProxyProviderCard : Control {
    private bool _hover = false;
    private bool _expanded = false;
    public bool IsUpdating { get; set; }
    public string ProviderName { get; set; }
    public string VehicleType { get; set; }
    public string UpdateTime { get; set; }
    public string NodeCountText { get; set; }
    public string TrafficText { get; set; }
    public string ExpireText { get; set; }
    public float TrafficRatio { get; set; }
    public Color CardBgColor { get; set; }
    public Color CardBorderColor { get; set; }
    public bool IsExpanded {
        get { return _expanded; }
        set {
            if (_expanded != value) {
                _expanded = value;
                this.Invalidate();
            }
        }
    }
    public event EventHandler OnHealthCheckClick;
    public event EventHandler OnUpdateClick;
    public event EventHandler OnToggleClick;
    public void PerformToggle() {
        if (OnToggleClick != null) OnToggleClick(this, EventArgs.Empty);
    }
    public void PerformHealthCheck() {
        if (OnHealthCheckClick != null) OnHealthCheckClick(this, EventArgs.Empty);
    }
    public void PerformUpdate() {
        if (OnUpdateClick != null) OnUpdateClick(this, EventArgs.Empty);
    }
    private Rectangle _btnCheckRect;
    private Rectangle _btnUpdateRect;
    private Rectangle _btnArrowRect;
    private bool _btnCheckHover = false;
    private bool _btnUpdateHover = false;
    private bool _btnArrowHover = false;
    public ProxyProviderCard() {
        this.SetStyle(ControlStyles.OptimizedDoubleBuffer |
                      ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.UserPaint |
                      ControlStyles.ResizeRedraw, true);
        this.Size = new Size(346, 90);
        this.Cursor = Cursors.Hand;
        this.CardBgColor = Color.FromArgb(250, 248, 245);
        this.CardBorderColor = Color.FromArgb(216, 213, 204);
        this.ProviderName = "";
        this.VehicleType = "HTTP";
        this.UpdateTime = "";
        this.NodeCountText = "";
        this.TrafficText = "";
        this.ExpireText = "";
        this.TrafficRatio = 0.0f;
        UpdateButtons();
    }
    private void UpdateButtons() {
        int bW = this.Width < 500 ? 22 : 26;
        int bH = this.Width < 500 ? 22 : 24;
        int gap = this.Width < 500 ? 3 : 5;
        int rY = 9;
        _btnArrowRect = new Rectangle(this.Width - 10 - bW, rY, bW, bH);
        _btnUpdateRect = new Rectangle(_btnArrowRect.X - gap - bW, rY, bW, bH);
        _btnCheckRect = new Rectangle(_btnUpdateRect.X - gap - bW, rY, bW, bH);
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        UpdateButtons();
        bool cHover = _btnCheckRect.Contains(e.Location);
        bool uHover = _btnUpdateRect.Contains(e.Location);
        bool aHover = _btnArrowRect.Contains(e.Location);
        if (cHover != _btnCheckHover || uHover != _btnUpdateHover || aHover != _btnArrowHover) {
            _btnCheckHover = cHover;
            _btnUpdateHover = uHover;
            _btnArrowHover = aHover;
            this.Invalidate();
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseEnter(EventArgs e) {
        _hover = true;
        this.Invalidate();
        base.OnMouseEnter(e);
    }
    protected override void OnMouseLeave(EventArgs e) {
        _hover = false;
        _btnCheckHover = false;
        _btnUpdateHover = false;
        _btnArrowHover = false;
        this.Invalidate();
        base.OnMouseLeave(e);
    }
    protected override void OnMouseClick(MouseEventArgs e) {
        if (e.Button == MouseButtons.Left) {
            UpdateButtons();
            if (_btnCheckRect.Contains(e.Location)) {
                if (OnHealthCheckClick != null) OnHealthCheckClick(this, EventArgs.Empty);
                return;
            } else if (_btnUpdateRect.Contains(e.Location)) {
                if (this.IsUpdating) return;
                if (OnUpdateClick != null) OnUpdateClick(this, EventArgs.Empty);
                return;
            } else {
                if (OnToggleClick != null) OnToggleClick(this, EventArgs.Empty);
            }
        }
        base.OnMouseClick(e);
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
        float radius = 8f;
        Color cardBg = _expanded ? Color.FromArgb(255, 255, 255) : (_hover ? Color.FromArgb(255, 255, 255) : this.CardBgColor);
        Color cardBorder = _expanded ? Color.FromArgb(160, 155, 145) : (_hover ? Color.FromArgb(195, 190, 180) : this.CardBorderColor);
        if (_expanded) {
            Rectangle topRect = new Rectangle(1, 1, this.Width - 3, this.Height - 1);
            using (GraphicsPath fillPath = GetTopRoundedFillPath(topRect, radius))
            using (GraphicsPath strokePath = GetTopRoundedStrokePath(topRect, radius))
            using (SolidBrush bFill = new SolidBrush(cardBg))
            using (Pen pBorder = new Pen(cardBorder, 1f)) {
                g.FillPath(bFill, fillPath);
                g.DrawPath(pBorder, strokePath);
            }
        } else {
            using (GraphicsPath path = GetRoundedPath(rect, radius))
            using (SolidBrush bFill = new SolidBrush(cardBg))
            using (Pen pBorder = new Pen(cardBorder, 1f)) {
                g.FillPath(bFill, path);
                g.DrawPath(pBorder, path);
            }
        }
        using (Font fTitle = DpiFont.Get("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
        using (SolidBrush bTitle = new SolidBrush(Color.FromArgb(42, 50, 56))) {
            g.DrawString(this.ProviderName ?? "", fTitle, bTitle, 14f, 10f);
            SizeF sTitle = g.MeasureString(this.ProviderName ?? "", fTitle);
            float vX = 14f + sTitle.Width + 6f;
            using (Font fVeh = DpiFont.Get("Microsoft YaHei UI", 7.25f, FontStyle.Bold)) {
                string vText = (this.VehicleType ?? "HTTP").ToUpper();
                SizeF sV = g.MeasureString(vText, fVeh);
                float vW = sV.Width + 8f;
                float vH = 16f;
                using (GraphicsPath vPath = GetRoundedPath(new Rectangle((int)vX, 12, (int)vW, (int)vH), 7f))
                using (SolidBrush bVBg = new SolidBrush(Color.FromArgb(235, 238, 244)))
                using (SolidBrush bVFg = new SolidBrush(Color.FromArgb(85, 116, 137))) {
                    g.FillPath(bVBg, vPath);
                    g.DrawString(vText, fVeh, bVFg, vX + (vW - sV.Width)/2f, 12f + (vH - sV.Height)/2f - 0.5f);
                }
            }
        }
        UpdateButtons();
        DrawMiniButton(g, _btnCheckRect, "\u26A1", _btnCheckHover);
        DrawMiniButton(g, _btnUpdateRect, this.IsUpdating ? "..." : "\u21BB", _btnUpdateHover);
        DrawMiniButton(g, _btnArrowRect, _expanded ? "\u25B2" : "\u25BC", _btnArrowHover);
        using (Font fSub = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Regular))
        using (SolidBrush bSub = new SolidBrush(Color.FromArgb(120, 126, 134))) {
            string line2 = string.Format("Updated: {0}   \u00B7   Nodes: {1}", this.UpdateTime, this.NodeCountText);
            g.DrawString(line2, fSub, bSub, 14f, 33f);
        }
        using (Font fTraffic = DpiFont.Get("Microsoft YaHei UI", 8f, FontStyle.Regular))
        using (SolidBrush bTraffic = new SolidBrush(Color.FromArgb(85, 116, 137)))
        using (SolidBrush bExpire = new SolidBrush(Color.FromArgb(170, 110, 50))) {
            string tStr = "Used: " + (this.TrafficText ?? "--");
            g.DrawString(tStr, fTraffic, bTraffic, 14f, 52f);
            SizeF sT = g.MeasureString(tStr, fTraffic);
            float expX = this.Width < 500 ? Math.Max(155f, 14f + sT.Width + 10f) : Math.Max(260f, 14f + sT.Width + 24f);
            g.DrawString(this.ExpireText ?? "", fTraffic, bExpire, expX, 52f);
        }
        float barX = 14f;
        float barY = 74f;
        float barW = this.Width - 28f;
        float barH = 5f;
        using (GraphicsPath pTrack = GetRoundedPath(new Rectangle((int)barX, (int)barY, (int)barW, (int)barH), 2f))
        using (SolidBrush bTrack = new SolidBrush(Color.FromArgb(230, 228, 222))) {
            g.FillPath(bTrack, pTrack);
        }
        float fillW = Math.Max(0f, Math.Min(barW, barW * this.TrafficRatio));
        if (fillW > 3f) {
            Color fillCol = this.TrafficRatio > 0.85f ? Color.FromArgb(180, 60, 60) : Color.FromArgb(85, 116, 137);
            using (GraphicsPath pFill = GetRoundedPath(new Rectangle((int)barX, (int)barY, (int)fillW, (int)barH), 2f))
            using (SolidBrush bFillBar = new SolidBrush(fillCol)) {
                g.FillPath(bFillBar, pFill);
            }
        }
    }
    private void DrawMiniButton(Graphics g, Rectangle r, string text, bool hover) {
        Color bg = hover ? Color.FromArgb(238, 235, 228) : Color.FromArgb(246, 245, 242);
        Color border = hover ? Color.FromArgb(180, 175, 165) : Color.FromArgb(216, 213, 204);
        using (GraphicsPath path = GetRoundedPath(r, 4f))
        using (SolidBrush bBg = new SolidBrush(bg))
        using (Pen pB = new Pen(border, 1f)) {
            g.FillPath(bBg, path);
            g.DrawPath(pB, path);
        }
        using (Font f = DpiFont.Get("Segoe UI", 9f, FontStyle.Regular))
        using (SolidBrush bText = new SolidBrush(Color.FromArgb(60, 68, 75))) {
            SizeF s = g.MeasureString(text, f);
            g.DrawString(text, f, bText, r.X + (r.Width - s.Width)/2f, r.Y + (r.Height - s.Height)/2f);
        }
    }
    private static GraphicsPath GetTopRoundedFillPath(Rectangle r, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        path.AddLine(r.X, r.Bottom + 1, r.X, r.Y + radius);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom + 1);
        path.CloseFigure();
        return path;
    }
    private static GraphicsPath GetTopRoundedStrokePath(Rectangle r, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        path.AddLine(r.X, r.Bottom + 1, r.X, r.Y + radius);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom + 1);
        return path;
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

public class ProxyGroupHeaderCard : Control {
    private bool _hover = false;
    private bool _expanded = false;
    public string GroupName { get; set; }
    public string GroupType { get; set; }
    public string IconUrl { get; set; }
    public string ActiveNodeName { get; set; }
    public string ActiveNodeIconUrl { get; set; }
    public string DelayText { get; set; }
    public Color DelayTextColor { get; set; }
    public Color DelayBgColor { get; set; }
    public Color CardBgColor { get; set; }
    public Color CardBorderColor { get; set; }
    public event EventHandler OnHeaderToggleClick;
    public event EventHandler OnSpeedTestClick;
    private Rectangle _btnSpeedRect;
    private Rectangle _btnArrowRect;
    private bool _btnSpeedHover = false;
    private bool _btnArrowHover = false;
    public void PerformSpeedTest() {
        if (OnSpeedTestClick != null) OnSpeedTestClick(this, EventArgs.Empty);
    }
    public void PerformToggle() {
        if (OnHeaderToggleClick != null) OnHeaderToggleClick(this, EventArgs.Empty);
    }
    public bool IsExpanded {
        get { return _expanded; }
        set {
            if (_expanded != value) {
                _expanded = value;
                this.Invalidate();
            }
        }
    }
    public ProxyGroupHeaderCard() {
        this.SetStyle(ControlStyles.OptimizedDoubleBuffer |
                      ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.UserPaint |
                      ControlStyles.ResizeRedraw, true);
        this.Size = new Size(346, 46);
        this.Cursor = Cursors.Hand;
        this.GroupName = "";
        this.GroupType = "SELECTOR";
        this.IconUrl = "";
        this.ActiveNodeName = "";
        this.ActiveNodeIconUrl = "";
        this.DelayText = "--";
        this.DelayTextColor = Color.FromArgb(130, 137, 145);
        this.DelayBgColor = Color.FromArgb(242, 244, 246);
        this.CardBgColor = Color.FromArgb(250, 248, 245);
        this.CardBorderColor = Color.FromArgb(216, 213, 204);
        UpdateButtons();
    }
    private void UpdateButtons() {
        int bW = 24;
        int bH = 24;
        int gap = 5;
        int rY = (this.Height - bH) / 2;
        int rightMargin = 10;
        _btnArrowRect = new Rectangle(this.Width - rightMargin - bW, rY, bW, bH);
        _btnSpeedRect = new Rectangle(_btnArrowRect.X - gap - bW, rY, bW, bH);
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        UpdateButtons();
        bool sHover = _btnSpeedRect.Contains(e.Location);
        bool aHover = _btnArrowRect.Contains(e.Location);
        if (sHover != _btnSpeedHover || aHover != _btnArrowHover) {
            _btnSpeedHover = sHover;
            _btnArrowHover = aHover;
            this.Invalidate();
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseEnter(EventArgs e) {
        _hover = true;
        this.Invalidate();
        base.OnMouseEnter(e);
    }
    protected override void OnMouseLeave(EventArgs e) {
        _hover = false;
        _btnSpeedHover = false;
        _btnArrowHover = false;
        this.Invalidate();
        base.OnMouseLeave(e);
    }
    protected override void OnClick(EventArgs e) {
    }
    protected override void OnMouseClick(MouseEventArgs e) {
        if (e.Button == MouseButtons.Left) {
            UpdateButtons();
            if (_btnSpeedRect.Contains(e.Location)) {
                if (OnSpeedTestClick != null) {
                    OnSpeedTestClick(this, EventArgs.Empty);
                }
                return;
            }
            if (OnHeaderToggleClick != null) {
                OnHeaderToggleClick(this, EventArgs.Empty);
            }
        }
        base.OnMouseClick(e);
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
        Color cardBg = _expanded ? Color.FromArgb(255, 255, 255) : (_hover ? Color.FromArgb(255, 255, 255) : this.CardBgColor);
        Color cardBorder = _expanded ? Color.FromArgb(160, 155, 145) : (_hover ? Color.FromArgb(195, 190, 180) : this.CardBorderColor);
        if (_expanded) {
            Rectangle topRect = new Rectangle(1, 1, this.Width - 3, this.Height - 1);
            using (GraphicsPath fillPath = GetTopRoundedFillPath(topRect, radius))
            using (GraphicsPath strokePath = GetTopRoundedStrokePath(topRect, radius))
            using (SolidBrush bFill = new SolidBrush(cardBg))
            using (Pen pBorder = new Pen(cardBorder, 1f)) {
                g.FillPath(bFill, fillPath);
                g.DrawPath(pBorder, strokePath);
            }
        } else {
            using (GraphicsPath path = GetRoundedPath(rect, radius))
            using (SolidBrush bFill = new SolidBrush(cardBg))
            using (Pen pBorder = new Pen(cardBorder, 1f)) {
                g.FillPath(bFill, path);
                g.DrawPath(pBorder, path);
            }
        }
        float gbSize = 18f;
        float gbX = 12f;
        float gbY = 14f;
        BadgeKind gKind = NodeBadgeHelper.DetectKind(this.GroupName, this.GroupType);
        if (NodeBadgeHelper.IsFlagBadge(gKind)) {
            NodeBadgeHelper.DrawBadge(g, gbX, gbY + 1f, 16f, gKind);
        } else {
            Image customIcon = GroupIconHelper.GetIcon(this.IconUrl, this);
            if (customIcon != null) {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(customIcon, gbX, gbY, gbSize, gbSize);
            } else {
                NodeBadgeHelper.DrawBadge(g, gbX, gbY + 1f, 16f, gKind);
            }
        }
        float tX = 14f;
        float tW = 0f;
        using (Font fName = DpiFont.Get("Microsoft YaHei UI", 9.25f, FontStyle.Bold))
        using (SolidBrush bName = new SolidBrush(Color.FromArgb(42, 50, 56))) {
            string gName = NodeBadgeHelper.CleanNodeName(this.GroupName);
            float gTextX = gbX + gbSize + 7f;
            float maxNW = (this.Width < 500 ? 130f : 200f) - gbSize;
            if (g.MeasureString(gName, fName).Width > maxNW) {
                while (gName.Length > 2 && g.MeasureString(gName + "...", fName).Width > maxNW) {
                    gName = gName.Substring(0, gName.Length - 1);
                }
                gName += "...";
            }
            g.DrawString(gName, fName, bName, gTextX, 13f);
            SizeF sN = g.MeasureString(gName, fName);
            tX = gTextX + sN.Width + 6f;
            using (Font fType = DpiFont.Get("Microsoft YaHei UI", 7.25f, FontStyle.Bold)) {
                string gType = (this.GroupType ?? "SELECTOR").ToUpper();
                SizeF sT = g.MeasureString(gType, fType);
                tW = sT.Width + 6f;
                float tH = 15f;
                using (GraphicsPath tPath = GetRoundedPath(new Rectangle((int)tX, 15, (int)tW, (int)tH), 6f))
                using (SolidBrush bTBg = new SolidBrush(Color.FromArgb(235, 238, 244)))
                using (SolidBrush bTFg = new SolidBrush(Color.FromArgb(85, 116, 137))) {
                    g.FillPath(bTBg, tPath);
                    g.DrawString(gType, fType, bTFg, tX + (tW - sT.Width)/2f, 15f + (tH - sT.Height)/2f - 0.5f);
                }
            }
        }
        UpdateButtons();
        DrawMiniButton(g, _btnSpeedRect, "\u26A1", _btnSpeedHover);
        DrawMiniButton(g, _btnArrowRect, _expanded ? "\u25B2" : "\u25BC", _btnArrowHover);
        using (Font fAct = DpiFont.Get("Microsoft YaHei UI", 8f, FontStyle.Regular))
        using (SolidBrush bAct = new SolidBrush(Color.FromArgb(70, 76, 84))) {
            float minAX = tX + tW + 8f;
            float maxAX = (float)_btnSpeedRect.X - 8f;
            float availW = maxAX - minAX;
            if (availW > 30f && !string.IsNullOrEmpty(this.ActiveNodeName)) {
                BadgeKind aKind = NodeBadgeHelper.DetectKind(this.ActiveNodeName, "NODE");
                string aClean = NodeBadgeHelper.CleanNodeName(this.ActiveNodeName);
                float aBadgeSize = 12f;
                float textAvailW = availW - aBadgeSize - 5f;
                if (g.MeasureString(aClean, fAct).Width > textAvailW) {
                    while (aClean.Length > 3 && g.MeasureString(aClean + "...", fAct).Width > textAvailW) {
                        aClean = aClean.Substring(0, aClean.Length - 1);
                    }
                    aClean += "...";
                }
                SizeF sA = g.MeasureString(aClean, fAct);
                float totalW = aBadgeSize + 5f + sA.Width;
                float startX = maxAX - totalW;
                if (startX >= minAX) {
                    if (NodeBadgeHelper.IsFlagBadge(aKind)) {
                        NodeBadgeHelper.DrawBadge(g, startX, 16.5f, aBadgeSize, aKind);
                    } else {
                        Image actIcon = GroupIconHelper.GetIconByNameOrUrl(this.ActiveNodeName, this.ActiveNodeIconUrl, this);
                        if (actIcon != null) {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(actIcon, startX, 15f, aBadgeSize, aBadgeSize);
                        } else {
                            NodeBadgeHelper.DrawBadge(g, startX, 16.5f, aBadgeSize, aKind);
                        }
                    }
                    g.DrawString(aClean, fAct, bAct, startX + aBadgeSize + 5f, 15f);
                }
            }
        }
    }
    private void DrawMiniButton(Graphics g, Rectangle r, string text, bool hover) {
        Color bg = hover ? Color.FromArgb(238, 235, 228) : Color.FromArgb(246, 245, 242);
        Color border = hover ? Color.FromArgb(180, 175, 165) : Color.FromArgb(216, 213, 204);
        using (GraphicsPath path = GetRoundedPath(r, 4f))
        using (SolidBrush bBg = new SolidBrush(bg))
        using (Pen pB = new Pen(border, 1f)) {
            g.FillPath(bBg, path);
            g.DrawPath(pB, path);
        }
        using (Font f = DpiFont.Get("Segoe UI", 8.5f, FontStyle.Regular))
        using (SolidBrush bText = new SolidBrush(Color.FromArgb(60, 68, 75))) {
            SizeF s = g.MeasureString(text, f);
            g.DrawString(text, f, bText, r.X + (r.Width - s.Width)/2f, r.Y + (r.Height - s.Height)/2f);
        }
    }
    private static GraphicsPath GetTopRoundedFillPath(Rectangle r, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        path.AddLine(r.X, r.Bottom + 1, r.X, r.Y + radius);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom + 1);
        path.CloseFigure();
        return path;
    }
    private static GraphicsPath GetTopRoundedStrokePath(Rectangle r, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        path.AddLine(r.X, r.Bottom + 1, r.X, r.Y + radius);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom + 1);
        return path;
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

public class ProxyNodeCard : Control {
    public bool IsTextTruncated() {
        if (string.IsNullOrEmpty(this.NodeName)) return false;
        string dName = NodeBadgeHelper.CleanNodeName(this.NodeName);
        if (string.IsNullOrEmpty(dName)) return false;
        using (var bmp = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(bmp))
        using (Font fTitle = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Bold)) {
            float textX = 6f + 13.5f + 4f;
            float maxW = this.Width - textX - 6f;
            return g.MeasureString(dName, fTitle).Width > maxW;
        }
    }
    private bool _active = false;
    private bool _hover = false;
    private bool _delayHover = false;
    private bool _mouseDownInDelay = false;
    private RectangleF _delayRect = RectangleF.Empty;
    public event EventHandler DelayClick;
    public string NodeName { get; set; }
    public string NodeType { get; set; }
    public string IconUrl { get; set; }
    public string DelayText { get; set; }
    public Color DelayTextColor { get; set; }
    public Color DelayBgColor { get; set; }
    public Color AccentColor { get; set; }
    public Color CardBgColor { get; set; }
    public Color CardBorderColor { get; set; }
    public RectangleF GetDelayRect() {
        if (!_delayRect.IsEmpty) return _delayRect;
        string dText = string.IsNullOrEmpty(this.DelayText) ? "--" : this.DelayText;
        using (var bmp = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(bmp))
        using (Font fBadge = DpiFont.Get("Microsoft YaHei UI", 7f, FontStyle.Bold)) {
            SizeF sBadge = g.MeasureString(dText, fBadge);
            float badgeW = Math.Max(30f, sBadge.Width + 6f);
            float badgeH = 16f;
            float badgeX = this.Width - badgeW - 5f;
            float badgeY = 24.5f;
            _delayRect = new RectangleF(badgeX, badgeY, badgeW, badgeH);
            return _delayRect;
        }
    }
    public bool IsDelayHit(Point pt) {
        RectangleF r = GetDelayRect();
        RectangleF hitRect = new RectangleF(r.X - 2.5f, r.Y - 2.5f, r.Width + 5f, r.Height + 5f);
        return hitRect.Contains(pt);
    }
    public bool IsActive {
        get { return _active; }
        set {
            if (_active != value) {
                _active = value;
                this.Invalidate();
                if (this.IsHandleCreated && this.Visible) {
                    Point mousePt = Control.MousePosition;
                    Rectangle cardScreenRect = this.RectangleToScreen(this.ClientRectangle);
                    if (_hover || cardScreenRect.Contains(mousePt)) {
                        Point localPt = this.PointToClient(mousePt);
                        if (!IsDelayHit(localPt)) {
                            if (IsTextTruncated()) {
                                TriggerHoverTimer(120);
                            } else {
                                if (NodeBubbleToolTip.Instance.CurrentCard == this) {
                                    NodeBubbleToolTip.Instance.HideTip();
                                }
                            }
                        }
                    }
                }
            }
        }
    }
    public static void StopHoverTimer() {
        try {
            _currentHoverCard = null;
            if (_hoverTimer != null) {
                _hoverTimer.Stop();
                _hoverTimer.Dispose();
                _hoverTimer = null;
            }
        } catch {}
    }
    public void CheckHoverToolTip() {
        if (IsTextTruncated()) {
            Point localPt = this.PointToClient(Control.MousePosition);
            if (!IsDelayHit(localPt)) {
                NodeBubbleToolTip.Instance.ShowForCard(this, this.NodeName, this.NodeType);
            }
        }
    }
    public ProxyNodeCard() {
        this.SetStyle(ControlStyles.OptimizedDoubleBuffer |
                      ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.UserPaint |
                      ControlStyles.ResizeRedraw, true);
        this.Size = new Size(170, 48);
        this.Cursor = Cursors.Hand;
        this.NodeName = "";
        this.NodeType = "PROXY";
        this.IconUrl = "";
        this.DelayText = "--";
        this.DelayTextColor = Color.FromArgb(130, 137, 145);
        this.DelayBgColor = Color.FromArgb(242, 244, 246);
        this.AccentColor = Color.FromArgb(146, 61, 77);
        this.CardBgColor = Color.FromArgb(250, 249, 246);
        this.CardBorderColor = Color.FromArgb(228, 225, 218);
    }
    private static System.Windows.Forms.Timer _hoverTimer;
    private static ProxyNodeCard _currentHoverCard;
    private void TriggerHoverTimer(int interval = 100) {
        _currentHoverCard = this;
        if (_hoverTimer == null) {
            _hoverTimer = new System.Windows.Forms.Timer();
            _hoverTimer.Tick += (s, ev) => {
                _hoverTimer.Stop();
                if (NodeBubbleToolTip.IsPointerReallyOverCard(_currentHoverCard)) {
                    Point localPt = _currentHoverCard.PointToClient(Control.MousePosition);
                    if (!_currentHoverCard.IsDelayHit(localPt)) {
                        if (_currentHoverCard.IsTextTruncated()) {
                            NodeBubbleToolTip.Instance.ShowForCard(_currentHoverCard, _currentHoverCard.NodeName, _currentHoverCard.NodeType);
                        } else if (NodeBubbleToolTip.Instance.CurrentCard == _currentHoverCard) {
                            NodeBubbleToolTip.Instance.HideTip();
                        }
                    } else {
                        NodeBubbleToolTip.Instance.HideTip();
                    }
                } else {
                    if (_currentHoverCard != null && !_currentHoverCard.IsDisposed) {
                        _currentHoverCard._hover = false;
                        _currentHoverCard._delayHover = false;
                        _currentHoverCard.Invalidate();
                    }
                    NodeBubbleToolTip.Instance.HideTip();
                }
            };
        }
        _hoverTimer.Interval = interval;
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }
    protected override void OnMouseEnter(EventArgs e) {
        _hover = true;
        this.Invalidate();
        base.OnMouseEnter(e);
        TriggerHoverTimer(100);
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        bool hit = IsDelayHit(e.Location);
        if (hit != _delayHover) {
            _delayHover = hit;
            this.Invalidate();
            if (hit) {
                NodeBubbleToolTip.Instance.HideTip();
            } else {
                TriggerHoverTimer(80);
            }
        } else if (!hit && !NodeBubbleToolTip.Instance.Visible && IsTextTruncated()) {
            if (_hoverTimer == null || !_hoverTimer.Enabled) {
                TriggerHoverTimer(80);
            }
        }
    }
    protected override void OnMouseLeave(EventArgs e) {
        if (NodeBubbleToolTip.IsPointerReallyOverCard(this)) {
            return;
        }
        _hover = false;
        _delayHover = false;
        this.Invalidate();
        base.OnMouseLeave(e);
        if (_currentHoverCard == this) {
            _currentHoverCard = null;
            if (_hoverTimer != null) _hoverTimer.Stop();
            NodeBubbleToolTip.Instance.HideTip();
        }
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        if (e.Button == MouseButtons.Left && IsDelayHit(e.Location)) {
            _mouseDownInDelay = true;
            NodeBubbleToolTip.Instance.HideTip();
        } else {
            _mouseDownInDelay = false;
        }
        base.OnMouseDown(e);
    }
    public void PerformDelayClick() {
        if (this.DelayClick != null) {
            this.DelayClick(this, EventArgs.Empty);
        }
    }
    protected override void OnClick(EventArgs e) {
        Point clientPt = this.PointToClient(Control.MousePosition);
        if (_mouseDownInDelay && IsDelayHit(clientPt)) {
            _mouseDownInDelay = false;
            PerformDelayClick();
            return;
        }
        _mouseDownInDelay = false;
        base.OnClick(e);
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        Color bgCol;
        if (this.Parent is ProxyGridPanel) {
            bgCol = ((ProxyGridPanel)this.Parent).CardBgColor;
        } else if (this.Parent != null) {
            bgCol = this.Parent.BackColor;
        } else {
            bgCol = SystemColors.Control;
        }
        using (SolidBrush bBg = new SolidBrush(bgCol)) {
            g.FillRectangle(bBg, this.ClientRectangle);
        }
        Rectangle rect = new Rectangle(1, 1, this.Width - 3, this.Height - 3);
        float radius = 6f;
        Color curBg = _active ? this.AccentColor : (_hover ? Color.FromArgb(255, 255, 255) : this.CardBgColor);
        Color curBorder = _active ? this.AccentColor : (_hover ? Color.FromArgb(200, 196, 188) : this.CardBorderColor);
        float borderWidth = 1f;
        using (GraphicsPath path = GetRoundedPath(rect, radius))
        using (SolidBrush bCard = new SolidBrush(curBg))
        using (Pen pCard = new Pen(curBorder, borderWidth)) {
            g.FillPath(bCard, path);
            g.DrawPath(pCard, path);
        }
        float bSize = 13.5f;
        float bX = 6f;
        float bY = 7f;
        BadgeKind bKind = NodeBadgeHelper.DetectKind(this.NodeName, this.NodeType);
        if (NodeBadgeHelper.IsFlagBadge(bKind)) {
            NodeBadgeHelper.DrawBadge(g, bX, bY + 0.5f, 13.5f, bKind);
        } else {
            Image customIcon = GroupIconHelper.GetIconByNameOrUrl(this.NodeName, this.IconUrl, this);
            if (customIcon != null) {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(customIcon, bX, bY, bSize, bSize);
            } else {
                NodeBadgeHelper.DrawBadge(g, bX, bY + 0.5f, 13.5f, bKind);
            }
        }
        Color titleColor = _active ? Color.White : Color.FromArgb(45, 51, 57);
        using (Font fTitle = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Bold))
        using (SolidBrush bTitle = new SolidBrush(titleColor)) {
            string dName = NodeBadgeHelper.CleanNodeName(this.NodeName);
            float textX = bX + bSize + 4f;
            float maxW = this.Width - textX - 6f;
            SizeF sT = g.MeasureString(dName, fTitle);
            bool isTrunc = (sT.Width > maxW);
            if (isTrunc) {
                while (dName.Length > 2 && g.MeasureString(dName + "...", fTitle).Width > maxW) {
                    dName = dName.Substring(0, dName.Length - 1);
                }
                dName += "...";
            }
            g.DrawString(dName, fTitle, bTitle, textX, 5.5f);
        }
        Color subColor = _active ? Color.FromArgb(240, 222, 226) : Color.FromArgb(135, 142, 150);
        using (Font fSub = DpiFont.Get("Microsoft YaHei UI", 6.75f, FontStyle.Regular))
        using (SolidBrush bSub = new SolidBrush(subColor)) {
            string pType = NodeBadgeHelper.GetNodeType(this.NodeName, this.NodeType);
            g.DrawString(pType, fSub, bSub, 5.5f, 26f);
        }
        string dText = string.IsNullOrEmpty(this.DelayText) ? "--" : this.DelayText;
        using (Font fBadge = DpiFont.Get("Microsoft YaHei UI", 7f, FontStyle.Bold)) {
            SizeF sBadge = g.MeasureString(dText, fBadge);
            float badgeW = Math.Max(30f, sBadge.Width + 6f);
            float badgeH = 16f;
            float badgeX = this.Width - badgeW - 5f;
            float badgeY = 24.5f;
            RectangleF bRect = new RectangleF(badgeX, badgeY, badgeW, badgeH);
            _delayRect = bRect;
            Color pillBg = _active ? Color.FromArgb(255, 255, 255) : this.DelayBgColor;
            Color pillFg = this.DelayTextColor;
            using (GraphicsPath bPath = GetRoundedPathF(bRect, 8f))
            using (SolidBrush bBgBrush = new SolidBrush(pillBg))
            using (SolidBrush bTxtBrush = new SolidBrush(pillFg)) {
                g.FillPath(bBgBrush, bPath);
                if (_delayHover) {
                    Color hovBorder = _active ? Color.FromArgb(120, 255, 255, 255) : Color.FromArgb(90, pillFg.R, pillFg.G, pillFg.B);
                    using (Pen pHov = new Pen(hovBorder, 1.2f)) {
                        g.DrawPath(pHov, bPath);
                    }
                }
                float tx = badgeX + (badgeW - sBadge.Width) / 2f;
                float ty = badgeY + (badgeH - sBadge.Height) / 2f - 0.5f;
                g.DrawString(dText, fBadge, bTxtBrush, tx, ty);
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
    private static GraphicsPath GetRoundedPathF(RectangleF r, float radius) {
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
}
