using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.Core;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.UI.Dialogs
{
    public static class CustomNodesDialog
    {
        private static readonly Color ColBadgeRelayBg = ColorTranslator.FromHtml("#E3F1E7");
        private static readonly Color ColBadgeRelayBorder = ColorTranslator.FromHtml("#B7D8C1");
        private static readonly Color ColBadgeRelayText = ColorTranslator.FromHtml("#2F6F44");
        private static readonly Color ColBadgeIdleBg = ColorTranslator.FromHtml("#E5E2D9");
        private static readonly Color ColBadgeIdleBorder = ColorTranslator.FromHtml("#D1CCC0");
        private static readonly Color ColMutedText = ColorTranslator.FromHtml("#6B727A");
        private static readonly Color ColCardBg = Color.White;

        private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private sealed class CardEnableToggle : Control
        {
            private bool _checked = true;
            private bool _hover = false;

            public event EventHandler Toggled;

            public bool Checked
            {
                get { return _checked; }
                set { if (_checked != value) { _checked = value; this.Invalidate(); } }
            }

            public CardEnableToggle()
            {
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.Cursor = Cursors.Hand;
                this.Size = new Size(28, 16);
            }

            protected override void OnMouseEnter(EventArgs e) { _hover = true; this.Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; this.Invalidate(); base.OnMouseLeave(e); }
            protected override void OnClick(EventArgs e)
            {
                if (!this.Enabled) return;
                _checked = !_checked;
                this.Invalidate();
                if (Toggled != null) Toggled(this, EventArgs.Empty);
                base.OnClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color parentBg = (this.Parent != null) ? this.Parent.BackColor : ColCardBg;
                g.Clear(parentBg);

                RectangleF track = new RectangleF(0f, 0.5f, this.Width - 1f, this.Height - 2f);
                Color trackCol = _checked
                    ? (_hover ? Theme.ColorStartHover : Theme.ColorStart)
                    : (_hover ? ColorTranslator.FromHtml("#C2BDB0") : Theme.ColorToggleOff);
                using (GraphicsPath p = CreateRoundedRect(track, track.Height / 2f))
                using (SolidBrush br = new SolidBrush(trackCol))
                {
                    g.FillPath(br, p);
                }

                float knob = 11f;
                float kx = _checked ? (track.Right - knob - 2f) : (track.X + 2f);
                float ky = track.Y + (track.Height - knob) / 2f;
                using (SolidBrush kb = new SolidBrush(Color.White))
                {
                    g.FillEllipse(kb, kx, ky, knob, knob);
                }
            }
        }

        private static string GetRoleDisplayText(CustomNodeRole role)
        {
            switch (role)
            {
                case CustomNodeRole.RelayEntry: return "前置 Entry";
                case CustomNodeRole.RelayExit: return "落地 Exit";
                default: return "直连 Direct";
            }
        }

        private sealed class RoleCyclePill : Control
        {
            private CustomNodeRole _role = CustomNodeRole.Direct;
            private bool _hover = false;
            private Font _font;

            public event EventHandler RoleChanged;

            public CustomNodeRole Role
            {
                get { return _role; }
                set { if (_role != value) { _role = value; this.Invalidate(); } }
            }

            public RoleCyclePill()
            {
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.Cursor = Cursors.Hand;
                this.Size = new Size(92, 20);
                _font = DpiFont.Get("Microsoft YaHei UI", 7.0f, FontStyle.Bold);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _font != null) { try { _font.Dispose(); } catch { } _font = null; }
                base.Dispose(disposing);
            }

            protected override void OnMouseEnter(EventArgs e) { _hover = true; this.Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; this.Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (this.Enabled && this.ClientRectangle.Contains(e.Location))
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        _role = (CustomNodeRole)(((int)_role + 1) % 3);
                        this.Invalidate();
                        if (RoleChanged != null) RoleChanged(this, EventArgs.Empty);
                    }
                    else if (e.Button == MouseButtons.Right)
                    {
                        _role = (CustomNodeRole)(((int)_role + 2) % 3);
                        this.Invalidate();
                        if (RoleChanged != null) RoleChanged(this, EventArgs.Empty);
                    }
                }
                base.OnMouseUp(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color parentBg = (this.Parent != null) ? this.Parent.BackColor : ColCardBg;
                g.Clear(parentBg);

                Color bg;
                Color bd;
                Color dot;
                Color fg;
                if (!this.Enabled)
                {
                    bg = ColorTranslator.FromHtml("#ECEAE3");
                    bd = ColorTranslator.FromHtml("#DDD9CE");
                    dot = ColorTranslator.FromHtml("#B8BDC3");
                    fg = ColorTranslator.FromHtml("#A6ACB3");
                }
                else if (_role == CustomNodeRole.RelayEntry)
                {
                    bg = _hover ? ColorTranslator.FromHtml("#D2E5F0") : ColorTranslator.FromHtml("#E2EEF5");
                    bd = ColorTranslator.FromHtml("#ADC9DC");
                    dot = ColorTranslator.FromHtml("#2B5B84");
                    fg = ColorTranslator.FromHtml("#2B5B84");
                }
                else if (_role == CustomNodeRole.RelayExit)
                {
                    bg = _hover ? ColorTranslator.FromHtml("#EBD4D9") : ColorTranslator.FromHtml("#F4E4E7");
                    bd = ColorTranslator.FromHtml("#D8B2BA");
                    dot = ColorTranslator.FromHtml("#923D4D");
                    fg = ColorTranslator.FromHtml("#923D4D");
                }
                else
                {
                    bg = _hover ? ColorTranslator.FromHtml("#E3DFD4") : ColorTranslator.FromHtml("#EFECE4");
                    bd = ColorTranslator.FromHtml("#D5D0C3");
                    dot = ColorTranslator.FromHtml("#8C939B");
                    fg = ColorTranslator.FromHtml("#5C636B");
                }

                RectangleF r = new RectangleF(0.5f, 0.5f, this.Width - 2f, this.Height - 2f);
                using (GraphicsPath p = CreateRoundedRect(r, 5f))
                using (SolidBrush br = new SolidBrush(bg))
                using (Pen pn = new Pen(bd, 1f))
                {
                    g.FillPath(br, p);
                    g.DrawPath(pn, p);
                }

                float dotSize = 5.5f;
                string txt = GetRoleDisplayText(_role);
                Size sz = TextRenderer.MeasureText(g, txt, _font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                int totalW = (int)Math.Ceiling(dotSize) + 4 + sz.Width;
                int startX = Math.Max(4, (this.Width - totalW) / 2);
                float dotY = (this.Height - dotSize) / 2f;
                using (SolidBrush db = new SolidBrush(dot))
                {
                    g.FillEllipse(db, startX, dotY, dotSize, dotSize);
                }
                int textX = startX + (int)Math.Ceiling(dotSize) + 4;
                TextRenderer.DrawText(
                    g,
                    txt,
                    _font,
                    new Rectangle(textX, 0, Math.Max(10, this.Width - textX - 2), this.Height),
                    fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }

        private sealed class ImportRoleSelector : Control
        {
            private CustomNodeRole _selected = CustomNodeRole.Direct;
            private int _hoverIdx = -1;
            private Font _font;

            public CustomNodeRole SelectedRole
            {
                get { return _selected; }
                set { if (_selected != value) { _selected = value; this.Invalidate(); } }
            }

            public ImportRoleSelector()
            {
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.Cursor = Cursors.Hand;
                this.Size = new Size(276, 26);
                _font = DpiFont.Get("Microsoft YaHei UI", 7.25f, FontStyle.Bold);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _font != null) { try { _font.Dispose(); } catch { } _font = null; }
                base.Dispose(disposing);
            }

            private int HitIndex(Point pt)
            {
                if (!this.ClientRectangle.Contains(pt) || this.Width <= 0) return -1;
                int segW = this.Width / 3;
                int idx = pt.X / Math.Max(1, segW);
                return Math.Max(0, Math.Min(2, idx));
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                int idx = HitIndex(e.Location);
                if (idx != _hoverIdx) { _hoverIdx = idx; this.Invalidate(); }
                base.OnMouseMove(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                if (_hoverIdx != -1) { _hoverIdx = -1; this.Invalidate(); }
                base.OnMouseLeave(e);
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                if (this.Enabled && e.Button == MouseButtons.Left)
                {
                    int idx = HitIndex(e.Location);
                    if (idx >= 0)
                    {
                        _selected = (CustomNodeRole)idx;
                        this.Invalidate();
                    }
                }
                base.OnMouseClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color parentBg = (this.Parent != null) ? this.Parent.BackColor : Theme.ColorPanelBg;
                g.Clear(parentBg);

                RectangleF outer = new RectangleF(0.5f, 0.5f, this.Width - 2f, this.Height - 2f);
                using (GraphicsPath op = CreateRoundedRect(outer, 6f))
                using (SolidBrush bg = new SolidBrush(ColorTranslator.FromHtml("#EFECE4")))
                using (Pen bd = new Pen(ColorTranslator.FromHtml("#D5D0C3"), 1f))
                {
                    g.FillPath(bg, op);
                    g.DrawPath(bd, op);
                }

                CustomNodeRole[] roles = new CustomNodeRole[] { CustomNodeRole.Direct, CustomNodeRole.RelayEntry, CustomNodeRole.RelayExit };

                float segW = (this.Width - 4f) / 3f;
                for (int i = 0; i < 3; i++)
                {
                    float sx = 2f + i * segW;
                    RectangleF sr = new RectangleF(sx + 0.5f, 2.5f, segW - 1f, this.Height - 6f);
                    bool isSel = (_selected == roles[i]);
                    bool isHov = (_hoverIdx == i && this.Enabled);

                    if (isSel)
                    {
                        if (this.Enabled && sr.Width > 0f && sr.Height > 0f)
                        {
                            using (GraphicsPath sp = CreateRoundedRect(sr, 4.5f))
                            using (LinearGradientBrush sb = new LinearGradientBrush(sr, Theme.ColorSwitchTop, Theme.ColorSwitchBottom, LinearGradientMode.Vertical))
                            {
                                g.FillPath(sb, sp);
                            }
                        }
                        else if (!this.Enabled)
                        {
                            using (GraphicsPath sp = CreateRoundedRect(sr, 4.5f))
                            using (SolidBrush sb = new SolidBrush(ColorTranslator.FromHtml("#B8BDC3")))
                            {
                                g.FillPath(sb, sp);
                            }
                        }
                    }
                    else if (isHov)
                    {
                        using (GraphicsPath sp = CreateRoundedRect(sr, 4.5f))
                        using (SolidBrush sb = new SolidBrush(ColorTranslator.FromHtml("#E3DFD4")))
                        {
                            g.FillPath(sb, sp);
                        }
                    }

                    Color fg = isSel
                        ? Color.White
                        : (this.Enabled ? ColorTranslator.FromHtml("#52585E") : ColorTranslator.FromHtml("#A6ACB3"));
                    TextRenderer.DrawText(
                        g,
                        GetRoleDisplayText(roles[i]),
                        _font,
                        new Rectangle((int)sr.X, (int)sr.Y, (int)sr.Width, (int)sr.Height + 1),
                        fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }
            }
        }

        private sealed class UdpPillButton : Control
        {
            private bool _enabledFlag = true;
            private bool _hover = false;
            private Font _font;

            public event EventHandler Toggled;

            public bool UdpOn
            {
                get { return _enabledFlag; }
                set { if (_enabledFlag != value) { _enabledFlag = value; this.Invalidate(); } }
            }

            public UdpPillButton()
            {
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.Cursor = Cursors.Hand;
                this.Size = new Size(58, 20);
                _font = DpiFont.Get("Microsoft YaHei UI", 7.0f, FontStyle.Bold);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _font != null) { try { _font.Dispose(); } catch { } _font = null; }
                base.Dispose(disposing);
            }

            protected override void OnMouseEnter(EventArgs e) { _hover = true; this.Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; this.Invalidate(); base.OnMouseLeave(e); }
            protected override void OnClick(EventArgs e)
            {
                if (!this.Enabled) return;
                _enabledFlag = !_enabledFlag;
                this.Invalidate();
                if (Toggled != null) Toggled(this, EventArgs.Empty);
                base.OnClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color parentBg = (this.Parent != null) ? this.Parent.BackColor : ColCardBg;
                g.Clear(parentBg);

                Color bg = !this.Enabled
                    ? ColorTranslator.FromHtml("#ECEAE3")
                    : (_enabledFlag
                        ? (_hover ? ColorTranslator.FromHtml("#D4E9DA") : ColBadgeRelayBg)
                        : (_hover ? ColorTranslator.FromHtml("#DDD9CE") : ColBadgeIdleBg));
                Color bd = !this.Enabled
                    ? ColorTranslator.FromHtml("#DDD9CE")
                    : (_enabledFlag ? ColBadgeRelayBorder : ColBadgeIdleBorder);
                Color fg = !this.Enabled
                    ? ColorTranslator.FromHtml("#A6ACB3")
                    : (_enabledFlag ? ColBadgeRelayText : ColMutedText);

                RectangleF r = new RectangleF(0.5f, 0.5f, this.Width - 2f, this.Height - 2f);
                using (GraphicsPath p = CreateRoundedRect(r, 5f))
                using (SolidBrush br = new SolidBrush(bg))
                using (Pen pn = new Pen(bd, 1f))
                {
                    g.FillPath(br, p);
                    g.DrawPath(pn, p);
                }

                string txt = _enabledFlag ? "UDP ON" : "UDP OFF";
                TextRenderer.DrawText(
                    g,
                    txt,
                    _font,
                    new Rectangle(0, 0, this.Width, this.Height),
                    fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }

        private sealed class CustomNodeCard : Panel
        {
            private readonly CustomNodeEntry _entry;
            private readonly Font _fontTitle;
            private readonly Font _fontMeta;
            private readonly Font _fontBtn;
            private readonly CrispyButton _btnEdit;
            private readonly CrispyButton _btnDel;
            private readonly CardEnableToggle _tglEnabled;
            private readonly RoleCyclePill _btnRole;
            private readonly UdpPillButton _btnUdp;

            public Control EnableToggleControl { get { return _tglEnabled; } }
            public Control RolePillControl { get { return _btnRole; } }
            public event EventHandler EditRequested;
            public event EventHandler DeleteRequested;
            public event EventHandler StateChanged;

            public CustomNodeCard(CustomNodeEntry entry, int width, Font fontTitle, Font fontMeta, Font fontBtn)
            {
                _entry = entry;
                _fontTitle = fontTitle;
                _fontMeta = fontMeta;
                _fontBtn = fontBtn;
                this.DoubleBuffered = true;
                this.BackColor = _entry.Enabled ? ColCardBg : ColorTranslator.FromHtml("#F4F2EC");
                this.Width = width;
                this.Height = 102;
                this.Padding = new Padding(0);

                _tglEnabled = new CardEnableToggle
                {
                    Checked = _entry.Enabled
                };
                _tglEnabled.Toggled += (s, e) =>
                {
                    _entry.Enabled = _tglEnabled.Checked;
                    ApplyEnabledVisualState();
                    if (StateChanged != null) StateChanged(this, EventArgs.Empty);
                };
                this.Controls.Add(_tglEnabled);

                _btnRole = new RoleCyclePill
                {
                    Role = _entry.Role
                };
                _btnRole.RoleChanged += (s, e) =>
                {
                    _entry.Role = _btnRole.Role;
                    try { CustomNodeParser.SyncFlagsToRawYaml(_entry); } catch { }
                    if (StateChanged != null) StateChanged(this, EventArgs.Empty);
                };
                this.Controls.Add(_btnRole);

                _btnUdp = new UdpPillButton
                {
                    UdpOn = _entry.UdpEnabled
                };
                _btnUdp.Toggled += (s, e) =>
                {
                    _entry.UdpEnabled = _btnUdp.UdpOn;
                    try { CustomNodeParser.SyncFlagsToRawYaml(_entry); } catch { }
                    if (StateChanged != null) StateChanged(this, EventArgs.Empty);
                };
                this.Controls.Add(_btnUdp);

                _btnEdit = new CrispyButton
                {
                    Text = "编辑 Edit",
                    BorderRadius = 5,
                    ShadowOffset = 1.5f,
                    NormalColor = Theme.ColorPrimary,
                    HoverColor = Theme.ColorPrimaryHover,
                    ForeColor = Color.White,
                    Font = _fontBtn
                };
                _btnEdit.Click += (s, e) => { if (EditRequested != null) EditRequested(this, EventArgs.Empty); };
                this.Controls.Add(_btnEdit);

                _btnDel = new CrispyButton
                {
                    Text = "删除 Del",
                    BorderRadius = 5,
                    ShadowOffset = 1.5f,
                    NormalColor = Theme.ColorStop,
                    HoverColor = Theme.ColorStopHover,
                    ForeColor = Color.White,
                    Font = _fontBtn
                };
                _btnDel.Click += (s, e) => { if (DeleteRequested != null) DeleteRequested(this, EventArgs.Empty); };
                this.Controls.Add(_btnDel);

                ApplyEnabledVisualState();
                LayoutCardControls();
            }

            private void ApplyEnabledVisualState()
            {
                bool on = _entry.Enabled;
                this.BackColor = on ? ColCardBg : ColorTranslator.FromHtml("#F4F2EC");
                _btnRole.Enabled = on;
                _btnUdp.Enabled = on;
                _tglEnabled.Invalidate();
                _btnRole.Invalidate();
                _btnUdp.Invalidate();
                this.Invalidate();
            }

            private void LayoutCardControls()
            {
                if (_tglEnabled == null || _btnRole == null || _btnUdp == null || _btnEdit == null || _btnDel == null) return;
                _tglEnabled.Bounds = new Rectangle(Math.Max(40, this.Width - 36), 8, 28, 16);

                int row3PadX = 8;
                int udpW = 58;
                int row3Gap = 4;
                _btnUdp.Bounds = new Rectangle(Math.Max(row3PadX, this.Width - row3PadX - udpW), 50, udpW, 20);
                _btnRole.Bounds = new Rectangle(row3PadX, 50, Math.Max(70, this.Width - row3PadX * 2 - udpW - row3Gap), 20);

                int padX = 10;
                int gap = 6;
                int btnW = Math.Max(48, (this.Width - padX * 2 - gap) / 2);
                _btnEdit.Bounds = new Rectangle(padX, 74, btnW, 22);
                _btnDel.Bounds = new Rectangle(padX + btnW + gap, 74, Math.Max(48, this.Width - padX - (padX + btnW + gap)), 22);
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                LayoutCardControls();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(this.Parent != null ? this.Parent.BackColor : Theme.ColorPanelBg);

                bool on = _entry.Enabled;
                Color cardFill = on ? ColCardBg : ColorTranslator.FromHtml("#F4F2EC");
                Color titleCol = on ? Theme.ColorText : ColorTranslator.FromHtml("#8B929A");
                Color metaCol = on ? ColMutedText : ColorTranslator.FromHtml("#A6ACB3");

                RectangleF r = new RectangleF(0.5f, 0.5f, this.Width - 2f, this.Height - 2f);
                using (GraphicsPath p = CreateRoundedRect(r, 8f))
                using (SolidBrush br = new SolidBrush(cardFill))
                using (Pen pn = new Pen(Theme.ColorPanelBorder, 1f))
                {
                    g.FillPath(br, p);
                    g.DrawPath(pn, p);
                }

                // Subtle divider above toggle row
                using (Pen div = new Pen(ColorTranslator.FromHtml(on ? "#EFECE4" : "#E5E2D9"), 1f))
                {
                    g.DrawLine(div, 10, 45, this.Width - 10, 45);
                }

                int textMaxW = Math.Max(30, this.Width - 69);
                BadgeKind bKind = NodeBadgeHelper.DetectKind(_entry.Name, _entry.Type);
                NodeBadgeHelper.DrawBadge(g, 10f, 9f, 14f, bKind);
                string titleText = NodeBadgeHelper.CleanNodeName(_entry.Name);
                if (string.IsNullOrEmpty(titleText)) titleText = _entry.Name ?? "";
                TextRenderer.DrawText(
                    g,
                    titleText,
                    _fontTitle,
                    new Rectangle(29, 7, textMaxW, 18),
                    titleCol,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                string endpoint = string.IsNullOrEmpty(_entry.Server)
                    ? (_entry.Type ?? "").ToUpperInvariant()
                    : ((_entry.Type ?? "").ToUpperInvariant() + " · " + _entry.Server + (string.IsNullOrEmpty(_entry.Port) ? "" : (":" + _entry.Port)));
                TextRenderer.DrawText(
                    g,
                    endpoint,
                    _fontMeta,
                    new Rectangle(10, 26, Math.Max(40, this.Width - 20), 15),
                    metaCol,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }

        public static bool Show(IWin32Window owner)
        {
            bool saved = false;
            bool isSaving = false;

            string initialNodesYaml = CoreLifecycleEngine.ReadOverridePartText("nodes");
            List<CustomNodeEntry> entries = CustomNodeParser.ParseNodesYamlFile(initialNodesYaml);

            using (Form dlg = new Form())
            using (Font fontBase = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Regular))
            using (Font fontTitle = DpiFont.Get("Microsoft YaHei UI", 10.5f, FontStyle.Bold))
            using (Font fontSub = DpiFont.Get("Microsoft YaHei UI", 7.75f, FontStyle.Regular))
            using (Font fontSecTitle = DpiFont.Get("Microsoft YaHei UI", 8.5f, FontStyle.Bold))
            using (Font fontBtn = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Bold))
            using (Font fontCardBtn = DpiFont.Get("Microsoft YaHei UI", 7.25f, FontStyle.Bold))
            using (Font fontCardTitle = DpiFont.Get("Microsoft YaHei UI", 8.5f, FontStyle.Bold))
            using (Font fontCardMeta = DpiFont.Get("Consolas", 7.5f, FontStyle.Regular))
            using (ToolTip cardTip = new ToolTip())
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

                dlg.AutoScaleMode = AutoScaleMode.None;
                dlg.Text = "自定义与链式节点管理 / Custom & Chain Relay Nodes";
                dlg.Font = fontBase;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.BackColor = Theme.ColorBg;
                dlg.ClientSize = new Size(760, 480);
                dlg.KeyPreview = true;

                EventHandler applyTitleTheme = (s, e) =>
                {
                    try
                    {
                        if (dlg.IsHandleCreated && dlg.Handle != IntPtr.Zero)
                        {
                            int bgRef = ColorTranslator.ToWin32(Theme.ColorBg);
                            int textRef = ColorTranslator.ToWin32(Theme.ColorText);
                            int borderRef = ColorTranslator.ToWin32(Theme.ColorPanelBorder);
                            Win32.SetTitleBarColor(dlg.Handle, bgRef, textRef, borderRef);
                            if (dlg.Icon != null) Win32.SetWindowIcon(dlg.Handle, dlg.Icon.Handle);
                        }
                    }
                    catch { }
                };
                dlg.HandleCreated += applyTitleTheme;
                dlg.Shown += applyTitleTheme;

                // Top header
                Panel pnlTop = new Panel
                {
                    Dock = DockStyle.Top,
                    Width = 760,
                    Height = 54,
                    BackColor = Theme.ColorBg
                };
                Panel topDiv = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.ColorPanelBorder };
                pnlTop.Controls.Add(topDiv);

                Label lblHeader = new Label
                {
                    Location = new Point(16, 8),
                    Size = new Size(720, 22),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Font = fontTitle,
                    ForeColor = Theme.ColorText,
                    Text = "🔗 自定义与链式节点"
                };
                pnlTop.Controls.Add(lblHeader);

                Label lblSubHeader = new Label
                {
                    Location = new Point(18, 30),
                    Size = new Size(720, 18),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Font = fontSub,
                    ForeColor = ColMutedText,
                    UseMnemonic = false,
                    Text = "Custom Single Nodes & Chain Relay Manager"
                };
                pnlTop.Controls.Add(lblSubHeader);

                // Bottom bar
                Panel pnlBottom = new Panel
                {
                    Dock = DockStyle.Bottom,
                    Width = 760,
                    Height = 54,
                    BackColor = Theme.ColorBg
                };
                Panel botDiv = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.ColorPanelBorder };
                pnlBottom.Controls.Add(botDiv);

                CrispyButton btnSave = new CrispyButton
                {
                    Text = "✅ 保存并生效\nSave & Apply",
                    Location = new Point(760 - 16 - 102 - 8 - 166, 8),
                    Size = new Size(166, 38),
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    NormalColor = Theme.ColorStart,
                    HoverColor = Theme.ColorStartHover,
                    ForeColor = Color.White,
                    Font = fontBtn
                };
                pnlBottom.Controls.Add(btnSave);

                CrispyButton btnCancel = new CrispyButton
                {
                    Text = "✕ 取消\nCancel",
                    Location = new Point(760 - 16 - 102, 8),
                    Size = new Size(102, 38),
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    NormalColor = Theme.ColorStop,
                    HoverColor = Theme.ColorStopHover,
                    ForeColor = Color.White,
                    Font = fontBtn
                };
                pnlBottom.Controls.Add(btnCancel);

                // Body
                Panel pnlBody = new Panel
                {
                    Dock = DockStyle.Fill,
                    Padding = new Padding(16, 8, 16, 8),
                    BackColor = Theme.ColorBg
                };

                // Quick Import card
                RoundedPanel cardImport = new RoundedPanel
                {
                    Dock = DockStyle.Top,
                    Width = 728,
                    Height = 192,
                    BackColor = Theme.ColorPanelBg,
                    BorderColor = Theme.ColorPanelBorder,
                    BorderRadius = 10,
                    Text = "快速导入 / Quick Import (URI / YAML)",
                    TextFont = DpiFont.Get("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
                    TextColor = Theme.ColorText
                };

                Label lblProtocols = new Label
                {
                    Location = new Point(14, 24),
                    Size = new Size(700, 18),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    UseMnemonic = false,
                    Font = fontSub,
                    ForeColor = ColMutedText,
                    Text = "支持 / Support: SS / SSR / VLESS / VMess / Trojan / Hy2 / TUIC / AnyTLS / SOCKS5 / HTTP / WG / YAML"
                };
                cardImport.Controls.Add(lblProtocols);

                YamlCodeEditorControl txtImport = new YamlCodeEditorControl(9.0f, 8.5f)
                {
                    Location = new Point(14, 44),
                    Size = new Size(700, 102),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    PlaceholderText =
                        "粘贴分享链接 (vless://, ss://, hy2://...), 家宽 (ip:port:user:pass) 或 Clash YAML\n" +
                        "Paste URI links (vless://, ss://, hy2://...), ip:port:user:pass, or Clash YAML\n" +
                        "节点名含地区词 (如 US / JP / 香港) 将自动匹配国旗图标\n" +
                        "Region keywords in node name (e.g. US / JP / HK) auto-match flag badges"
                };
                cardImport.Controls.Add(txtImport);

                Label lblImportRole = new Label
                {
                    Location = new Point(14, 155),
                    Size = new Size(106, 24),
                    Font = fontSecTitle,
                    ForeColor = Theme.ColorText,
                    TextAlign = ContentAlignment.MiddleLeft,
                    UseMnemonic = false,
                    Text = "导入角色 / Role:"
                };
                cardImport.Controls.Add(lblImportRole);

                ImportRoleSelector selImportRole = new ImportRoleSelector
                {
                    Location = new Point(122, 154),
                    Size = new Size(276, 26),
                    SelectedRole = CustomNodeRole.Direct
                };
                cardImport.Controls.Add(selImportRole);

                CrispyButton btnParseAdd = new CrispyButton
                {
                    Text = "+ 解析添加 / Add",
                    Location = new Point(728 - 14 - 142, 151),
                    Size = new Size(142, 32),
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    BorderRadius = 7,
                    ShadowOffset = 2f,
                    NormalColor = Theme.ColorStart,
                    HoverColor = Theme.ColorStartHover,
                    ForeColor = Color.White,
                    Font = fontBtn
                };
                cardImport.Controls.Add(btnParseAdd);

                // List header row
                Panel pnlListHeader = new Panel
                {
                    Dock = DockStyle.Top,
                    Width = 728,
                    Height = 26,
                    BackColor = Theme.ColorBg
                };

                Label lblListTitle = new Label
                {
                    Location = new Point(2, 5),
                    Size = new Size(320, 18),
                    Font = fontSecTitle,
                    ForeColor = Theme.ColorText,
                    Text = "已添加节点 / Added Nodes"
                };
                pnlListHeader.Controls.Add(lblListTitle);

                Label lblListSummary = new Label
                {
                    Location = new Point(728 - 342, 5),
                    Size = new Size(340, 18),
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    TextAlign = ContentAlignment.MiddleRight,
                    Font = fontSecTitle,
                    ForeColor = Theme.ColorStop,
                    Text = "Total 0 · Entry 0 · Exit 0"
                };
                pnlListHeader.Controls.Add(lblListSummary);

                // Scrollable node cards list
                CompositedPanel pnlCards = new CompositedPanel
                {
                    Dock = DockStyle.Fill,
                    AutoScroll = false,
                    BackColor = Theme.ColorBg
                };
                pnlCards.HorizontalScroll.Enabled = false;
                pnlCards.HorizontalScroll.Visible = false;
                pnlCards.HorizontalScroll.Maximum = 0;
                pnlCards.AutoScroll = true;

                // Dock order inside pnlBody: Fill first, then Top items bottom-up
                pnlBody.Controls.Add(pnlCards);
                pnlBody.Controls.Add(pnlListHeader);
                pnlBody.Controls.Add(cardImport);

                dlg.Controls.Add(pnlBody);
                dlg.Controls.Add(pnlTop);
                dlg.Controls.Add(pnlBottom);

                Action updateSummaries = () =>
                {
                    int total = entries.Count;
                    int enabledCount = 0;
                    int activeEntry = 0;
                    int activeExit = 0;
                    for (int i = 0; i < total; i++)
                    {
                        if (!entries[i].Enabled) continue;
                        enabledCount++;
                        if (entries[i].Role == CustomNodeRole.RelayEntry) activeEntry++;
                        else if (entries[i].Role == CustomNodeRole.RelayExit) activeExit++;
                    }
                    if (enabledCount == total)
                    {
                        lblListSummary.Text = "Total " + total + " · Entry " + activeEntry + " · Exit " + activeExit;
                    }
                    else
                    {
                        lblListSummary.Text = "Active " + enabledCount + "/" + total + " · Entry " + activeEntry + " · Exit " + activeExit;
                    }
                };

                const int CardCols = 4;
                const int CardGapX = 8;
                const int CardGapY = 8;
                const int CardHeight = 102;
                List<CustomNodeCard> cardControls = new List<CustomNodeCard>();
                Label lblEmptyRef = null;

                Action layoutCardGrid = () =>
                {
                    if (lblEmptyRef != null)
                    {
                        int emptyW = Math.Max(320, pnlCards.ClientSize.Width - 20);
                        lblEmptyRef.Bounds = new Rectangle(10, 22, emptyW, 80);
                        return;
                    }
                    if (cardControls.Count == 0) return;
                    int availW = Math.Max(600, pnlCards.ClientSize.Width - 18);
                    int cardW = (availW - CardGapX * (CardCols - 1)) / CardCols;
                    Point scrollOffset = pnlCards.AutoScrollPosition;
                    pnlCards.SuspendLayout();
                    for (int i = 0; i < cardControls.Count; i++)
                    {
                        int col = i % CardCols;
                        int row = i / CardCols;
                        int x = scrollOffset.X + col * (cardW + CardGapX);
                        int y = scrollOffset.Y + 2 + row * (CardHeight + CardGapY);
                        cardControls[i].Bounds = new Rectangle(x, y, cardW, CardHeight);
                    }
                    pnlCards.ResumeLayout();
                };

                Action rebuildCards = null;
                rebuildCards = () =>
                {
                    updateSummaries();
                    pnlCards.SuspendLayout();
                    pnlCards.AutoScrollPosition = Point.Empty;
                    cardTip.RemoveAll();
                    cardControls.Clear();
                    lblEmptyRef = null;
                    Win32.SafeClearControls(pnlCards);

                    int availW = Math.Max(600, pnlCards.ClientSize.Width - 18);
                    if (entries.Count == 0)
                    {
                        lblEmptyRef = new Label
                        {
                            Text = "暂无自定义节点\n请在上方粘贴分享链接或 YAML 后点击「解析添加」\nNo custom nodes yet. Paste links or YAML above and click Parse & Add.",
                            Font = fontBase,
                            ForeColor = ColMutedText,
                            TextAlign = ContentAlignment.MiddleCenter,
                            Location = new Point(10, 22),
                            Size = new Size(Math.Max(320, pnlCards.ClientSize.Width - 20), 80)
                        };
                        pnlCards.Controls.Add(lblEmptyRef);
                        pnlCards.ResumeLayout();
                        return;
                    }

                    int initialCardW = (availW - CardGapX * (CardCols - 1)) / CardCols;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        int capturedIdx = i;
                        CustomNodeEntry item = entries[i];
                        var card = new CustomNodeCard(item, initialCardW, fontCardTitle, fontCardMeta, fontCardBtn);
                        string tipCleanName = NodeBadgeHelper.CleanNodeName(item.Name);
                        if (string.IsNullOrEmpty(tipCleanName)) tipCleanName = item.Name ?? "";
                        string tipEp = string.IsNullOrEmpty(item.Server)
                            ? (item.Type ?? "").ToUpperInvariant()
                            : ((item.Type ?? "").ToUpperInvariant() + " · " + item.Server + (string.IsNullOrEmpty(item.Port) ? "" : (":" + item.Port)));
                        string tipText = tipCleanName + "\n" + tipEp + "\n角色 / Role: " + GetRoleDisplayText(item.Role);
                        if (!string.IsNullOrEmpty(item.DialerProxy))
                        {
                            tipText += "\n前置 / Dialer: " + item.DialerProxy;
                        }
                        cardTip.SetToolTip(card, tipText);
                        cardTip.SetToolTip(card.EnableToggleControl, "启用/停用该节点 / Enable or disable node");
                        cardTip.SetToolTip(
                            card.RolePillControl,
                            "点击切换节点角色 / Click to switch role:\n• 直连 Direct：正常出站，不进 Chain-Relay\n• 前置 Entry：加入 Chain-Relay 作为前置候选\n• 落地 Exit：注入 dialer-proxy: Chain-Relay 走链式出口");
                        card.StateChanged += (s, e) => updateSummaries();
                        card.DeleteRequested += (s, e) =>
                        {
                            if (isSaving) return;
                            if (capturedIdx >= 0 && capturedIdx < entries.Count)
                            {
                                entries.RemoveAt(capturedIdx);
                                rebuildCards();
                            }
                        };
                        card.EditRequested += (s, e) =>
                        {
                            if (isSaving || capturedIdx < 0 || capturedIdx >= entries.Count) return;
                            CustomNodeEntry target = entries[capturedIdx];
                            CustomNodeEntry updatedEntry = null;
                            string cleanTitleName = NodeBadgeHelper.CleanNodeName(target.Name);
                            if (string.IsNullOrEmpty(cleanTitleName)) cleanTitleName = target.Name ?? "";
                            bool okEdit = YamlEditorDialog.Show(
                                dlg,
                                "编辑节点 / Edit Node: " + cleanTitleName,
                                "",
                                target.RawYaml,
                                target.RawYaml,
                                (string draft, out string errMsg) =>
                                {
                                    errMsg = "";
                                    CustomNodeEntry parsed;
                                    if (!CustomNodeParser.ValidateSingleNodeYaml(draft, out parsed, out errMsg))
                                    {
                                        return false;
                                    }
                                    for (int k = 0; k < entries.Count; k++)
                                    {
                                        if (k == capturedIdx) continue;
                                        if (string.Equals(entries[k].Name, parsed.Name, StringComparison.OrdinalIgnoreCase))
                                        {
                                            errMsg = "已存在同名节点 '" + parsed.Name + "'，请修改 name 字段。\nDuplicate node name.";
                                            return false;
                                        }
                                    }
                                    updatedEntry = parsed;
                                    return true;
                                },
                                true,
                                target.Name);
                            if (okEdit && updatedEntry != null)
                            {
                                updatedEntry.Enabled = target.Enabled;
                                if (target.Role == CustomNodeRole.RelayEntry &&
                                    updatedEntry.Role == CustomNodeRole.Direct &&
                                    string.IsNullOrEmpty(updatedEntry.DialerProxy))
                                {
                                    updatedEntry.Role = CustomNodeRole.RelayEntry;
                                }
                                entries[capturedIdx] = updatedEntry;
                                rebuildCards();
                            }
                        };
                        cardControls.Add(card);
                        pnlCards.Controls.Add(card);
                    }
                    pnlCards.ResumeLayout();
                    layoutCardGrid();
                };

                pnlCards.Resize += (s, e) => layoutCardGrid();

                btnParseAdd.Click += (s, e) =>
                {
                    if (isSaving) return;
                    var existingNames = new List<string>();
                    for (int i = 0; i < entries.Count; i++) existingNames.Add(entries[i].Name);

                    List<CustomNodeEntry> parsedList;
                    string parseErr;
                    if (!CustomNodeParser.ParseImportTextWithRole(txtImport.CodeText, selImportRole.SelectedRole, existingNames, out parsedList, out parseErr))
                    {
                        CenterMsgBox.Show(dlg, parseErr, "解析失败 / Parse Failed", MsgBoxButtonsType.OK, MsgBoxIconType.Warning);
                        txtImport.FocusEditor();
                        return;
                    }
                    entries.AddRange(parsedList);
                    txtImport.SetContentProgrammatic("", 0, 0, true);
                    rebuildCards();
                };

                Action<bool> setBusy = (busy) =>
                {
                    isSaving = busy;
                    txtImport.ReadOnly = busy;
                    selImportRole.Enabled = !busy;
                    btnParseAdd.Enabled = !busy;
                    pnlCards.Enabled = !busy;
                    btnCancel.Enabled = !busy;
                    btnSave.Enabled = !busy;
                    btnSave.Text = busy ? "⏳ 校验中\nValidating" : "✅ 保存并生效\nSave & Apply";
                    btnSave.Invalidate();
                };

                btnCancel.Click += (s, e) =>
                {
                    if (isSaving) return;
                    dlg.DialogResult = DialogResult.Cancel;
                    dlg.Close();
                };

                btnSave.Click += (s, e) =>
                {
                    if (isSaving) return;
                    string serialized = CustomNodeParser.SerializeNodesYamlFile(entries);
                    setBusy(true);
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string err;
                        bool restarted;
                        bool ok = CoreLifecycleEngine.ApplyOverridePartAndReload("nodes", serialized, out err, out restarted);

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
                                        string.IsNullOrEmpty(err) ? "保存或内核校验失败。\nFailed to save or validate nodes." : err,
                                        "校验失败 / Validation Failed",
                                        MsgBoxButtonsType.OK,
                                        MsgBoxIconType.Error);
                                }
                            });
                        }
                        catch { }
                    });
                };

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
                    txtImport.StopTimers();
                };
                dlg.Shown += (s, e) =>
                {
                    try
                    {
                        dlg.Activate();
                        txtImport.InitializeWithContent("");
                        rebuildCards();
                        dlg.BeginInvoke((MethodInvoker)delegate
                        {
                            if (!dlg.IsDisposed)
                            {
                                txtImport.RefreshPlaceholder();
                            }
                        });
                    }
                    catch { }
                };

                Form resolvedOwner;
                bool hasOwner = DialogOwnerHelper.AttachToOwner(dlg, owner, out resolvedOwner);
                if (hasOwner) dlg.ShowDialog(resolvedOwner);
                else dlg.ShowDialog();

                if (ownedIcon != null)
                {
                    try { ownedIcon.Dispose(); } catch { }
                }
            }

            return saved;
        }
    }
}
