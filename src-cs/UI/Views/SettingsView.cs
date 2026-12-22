using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.Core;
using dekisugiwin.UI.Controls;
using dekisugiwin.UI.Dialogs;

namespace dekisugiwin.UI.Views
{
    public class SettingsView : UserControl
    {
        public event EventHandler SettingsApplied;

        private static readonly Point ToastAnchorLeftCol = new Point(84, 44);
        private static readonly Point ToastAnchorRightCol = new Point(456, 44);

        private Label _lblMixedPort;
        private Label _lblRedirPort;
        private Label _lblTProxyPort;
        private Label _lblController;
        private ModernTextBox _txtMixedPort;
        private ModernTextBox _txtRedirPort;
        private ModernTextBox _txtTProxyPort;
        private ModernTextBox _txtController;
        private sealed class EyeToggleButton : Control
        {
            private bool _revealed = false;
            private bool _hover = false;
            private bool _pressed = false;

            public bool Revealed
            {
                get { return _revealed; }
                set
                {
                    if (_revealed != value)
                    {
                        _revealed = value;
                        this.Invalidate();
                    }
                }
            }

            public EyeToggleButton()
            {
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.Cursor = Cursors.Hand;
                this.TabStop = false;
                this.Size = new Size(32, 26);
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                _hover = true;
                this.Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                _hover = false;
                _pressed = false;
                this.Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                _pressed = true;
                this.Invalidate();
                base.OnMouseDown(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                _pressed = false;
                this.Invalidate();
                base.OnMouseUp(e);
            }

            private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
            {
                GraphicsPath path = new GraphicsPath();
                float d = radius * 2f;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                Color parentBg = this.Parent != null ? this.Parent.BackColor : Theme.ColorPanelBg;
                g.Clear(parentBg);

                Color fillCol = _revealed
                    ? (_hover ? Theme.ColorStopHover : Theme.ColorStop)
                    : (_hover ? Theme.ColorStartHover : Theme.ColorStart);
                Color shadowCol = Color.FromArgb(32, 28, 48);
                Color borderCol = Color.FromArgb(32, 28, 48);

                float offset = 2.5f;
                float bodyW = this.Width - 1f - offset;
                float bodyH = this.Height - 1f - offset;
                if (bodyW < 4f) bodyW = 4f;
                if (bodyH < 4f) bodyH = 4f;
                float radius = 6f;

                if (!_pressed)
                {
                    RectangleF sRect = new RectangleF(offset, offset, bodyW, bodyH);
                    using (GraphicsPath sPath = CreateRoundedRect(sRect, radius))
                    using (SolidBrush sBrush = new SolidBrush(shadowCol))
                    {
                        g.FillPath(sBrush, sPath);
                    }
                }

                float curX = _pressed ? offset : 0f;
                float curY = _pressed ? offset : 0f;
                RectangleF bodyRect = new RectangleF(curX, curY, bodyW, bodyH);
                using (GraphicsPath bgPath = CreateRoundedRect(bodyRect, radius))
                using (SolidBrush bgBrush = new SolidBrush(fillCol))
                using (Pen borderPen = new Pen(borderCol, 1.3f))
                {
                    g.FillPath(bgBrush, bgPath);
                    g.DrawPath(borderPen, bgPath);
                }

                float cx = bodyRect.X + bodyRect.Width / 2f;
                float cy = bodyRect.Y + bodyRect.Height / 2f;
                using (Pen pen = new Pen(Color.White, 1.7f))
                using (SolidBrush pupilBrush = new SolidBrush(Color.White))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;

                    if (_revealed)
                    {
                        // Open eye (white icon on stop-red button)
                        using (GraphicsPath eye = new GraphicsPath())
                        {
                            eye.AddBezier(cx - 7.4f, cy, cx - 3.4f, cy - 4.8f, cx + 3.4f, cy - 4.8f, cx + 7.4f, cy);
                            eye.AddBezier(cx + 7.4f, cy, cx + 3.4f, cy + 4.8f, cx - 3.4f, cy + 4.8f, cx - 7.4f, cy);
                            g.DrawPath(pen, eye);
                        }
                        g.FillEllipse(pupilBrush, cx - 2.4f, cy - 2.4f, 4.8f, 4.8f);
                    }
                    else
                    {
                        // Closed eye (white icon on start-green button)
                        using (GraphicsPath lid = new GraphicsPath())
                        {
                            lid.AddBezier(cx - 7.0f, cy - 1.2f, cx - 3.2f, cy + 2.8f, cx + 3.2f, cy + 2.8f, cx + 7.0f, cy - 1.2f);
                            g.DrawPath(pen, lid);
                        }
                        g.DrawLine(pen, cx, cy + 1.8f, cx, cy + 4.6f);
                        g.DrawLine(pen, cx - 4.1f, cy + 0.9f, cx - 5.6f, cy + 3.6f);
                        g.DrawLine(pen, cx + 4.1f, cy + 0.9f, cx + 5.6f, cy + 3.6f);
                    }
                }
            }
        }

        private ModernTextBox _txtSecret;
        private EyeToggleButton _btnToggleSecret;
        private CrispyButton _btnSavePorts;
        private CrispyButton _btnResetPorts;

        private sealed class OverrideBlockCardButton : Control
        {
            private string _title = "";
            private bool _switchChecked = false;
            private bool _hoverCard = false;
            private bool _hoverToggle = false;
            private bool _pressedCard = false;
            private bool _mouseDownOnToggle = false;
            private Font _titleFont;

            public event EventHandler CardClicked;
            public event EventHandler ToggleClicked;

            public string Title
            {
                get { return _title; }
                set
                {
                    string next = value ?? "";
                    if (!string.Equals(_title, next, StringComparison.Ordinal))
                    {
                        _title = next;
                        this.Invalidate();
                    }
                }
            }

            public bool SwitchChecked
            {
                get { return _switchChecked; }
                set
                {
                    if (_switchChecked != value)
                    {
                        _switchChecked = value;
                        this.Invalidate();
                    }
                }
            }

            public Color NormalColor { get; set; }
            public Color HoverColor { get; set; }

            public OverrideBlockCardButton()
            {
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.Cursor = Cursors.Hand;
                this.TabStop = false;
                this.Size = new Size(156, 46);
                this.NormalColor = Theme.ColorPrimary;
                this.HoverColor = Theme.ColorPrimaryHover;
                _titleFont = DpiFont.Get("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _titleFont != null)
                {
                    try { _titleFont.Dispose(); } catch { }
                    _titleFont = null;
                }
                base.Dispose(disposing);
            }

            private RectangleF GetBodyRect(bool depressed)
            {
                float offset = 2.5f;
                float bodyW = this.Width - 1f - offset;
                float bodyH = this.Height - 1f - offset;
                if (bodyW < 4f) bodyW = 4f;
                if (bodyH < 4f) bodyH = 4f;
                float curX = depressed ? offset : 0f;
                float curY = depressed ? offset : 0f;
                return new RectangleF(curX, curY, bodyW, bodyH);
            }

            private RectangleF GetToggleTrackRect(RectangleF bodyRect)
            {
                float trackW = 36f;
                float trackH = 20f;
                float x = bodyRect.Right - 11f - trackW;
                float y = bodyRect.Y + (bodyRect.Height - trackH) / 2f;
                return new RectangleF(x, y, trackW, trackH);
            }

            private Rectangle GetToggleHitRect()
            {
                RectangleF track = GetToggleTrackRect(GetBodyRect(false));
                return new Rectangle(
                    (int)Math.Floor(track.X) - 4,
                    (int)Math.Floor(track.Y) - 4,
                    (int)Math.Ceiling(track.Width) + 8,
                    (int)Math.Ceiling(track.Height) + 8);
            }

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

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (!this.Enabled) return;
                bool nextHoverToggle = GetToggleHitRect().Contains(e.Location);
                bool nextHoverCard = true;
                if (nextHoverToggle != _hoverToggle || nextHoverCard != _hoverCard)
                {
                    _hoverToggle = nextHoverToggle;
                    _hoverCard = nextHoverCard;
                    this.Invalidate();
                }
                base.OnMouseMove(e);
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                if (!this.Enabled) return;
                _hoverCard = true;
                this.Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                _hoverCard = false;
                _hoverToggle = false;
                _pressedCard = false;
                _mouseDownOnToggle = false;
                this.Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (!this.Enabled || e.Button != MouseButtons.Left) return;
                _mouseDownOnToggle = GetToggleHitRect().Contains(e.Location);
                _pressedCard = !_mouseDownOnToggle;
                this.Invalidate();
                base.OnMouseDown(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                bool wasOnToggle = _mouseDownOnToggle;
                bool wasPressedCard = _pressedCard;
                _pressedCard = false;
                _mouseDownOnToggle = false;
                this.Invalidate();

                if (this.Enabled && e.Button == MouseButtons.Left && this.ClientRectangle.Contains(e.Location))
                {
                    if (wasOnToggle && GetToggleHitRect().Contains(e.Location))
                    {
                        if (ToggleClicked != null) ToggleClicked(this, EventArgs.Empty);
                    }
                    else if (wasPressedCard && !wasOnToggle)
                    {
                        if (CardClicked != null) CardClicked(this, EventArgs.Empty);
                    }
                }
                base.OnMouseUp(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                Color parentBg = this.Parent != null ? this.Parent.BackColor : Theme.ColorPanelBg;
                g.Clear(parentBg);

                bool enabled = this.Enabled;
                bool depressed = enabled && _pressedCard && !_hoverToggle;
                float offset = 2.5f;
                float radius = 8f;

                Color shadowCol = enabled ? Color.FromArgb(32, 28, 48) : Color.FromArgb(60, 32, 28, 48);
                Color borderCol = enabled ? Color.FromArgb(32, 28, 48) : Color.FromArgb(160, 165, 175);
                Color fillCol = enabled
                    ? ((_hoverCard && !_hoverToggle) ? HoverColor : NormalColor)
                    : Color.FromArgb(209, 213, 219);
                Color textCol = enabled ? Color.White : Color.FromArgb(156, 163, 175);

                RectangleF bodyBase = GetBodyRect(false);
                if (!depressed)
                {
                    RectangleF sRect = new RectangleF(offset, offset, bodyBase.Width, bodyBase.Height);
                    using (GraphicsPath sPath = CreateRoundedRect(sRect, radius))
                    using (SolidBrush sBrush = new SolidBrush(shadowCol))
                    {
                        g.FillPath(sBrush, sPath);
                    }
                }

                RectangleF bodyRect = GetBodyRect(depressed);
                using (GraphicsPath bodyPath = CreateRoundedRect(bodyRect, radius))
                using (SolidBrush bgBrush = new SolidBrush(fillCol))
                using (Pen borderPen = new Pen(borderCol, 1.3f))
                {
                    g.FillPath(bgBrush, bodyPath);
                    g.DrawPath(borderPen, bodyPath);
                }

                RectangleF trackRect = GetToggleTrackRect(bodyRect);
                int textX = (int)Math.Round(bodyRect.X) + 14;
                int textW = (int)Math.Round(trackRect.X) - 6 - textX;
                if (textW > 4)
                {
                    Rectangle textRect = new Rectangle(textX, (int)Math.Round(bodyRect.Y), textW, (int)Math.Round(bodyRect.Height));
                    Font drawFont = _titleFont ?? this.Font;
                    TextRenderer.DrawText(
                        g,
                        _title,
                        drawFont,
                        textRect,
                        textCol,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }

                Color trackColor;
                if (!enabled)
                {
                    trackColor = Color.FromArgb(182, 188, 196);
                }
                else if (_switchChecked)
                {
                    trackColor = _hoverToggle ? Color.FromArgb(106, 176, 122) : Color.FromArgb(94, 163, 110);
                }
                else
                {
                    trackColor = _hoverToggle ? Color.FromArgb(122, 135, 150) : Color.FromArgb(108, 120, 134);
                }

                using (GraphicsPath trackPath = CreateRoundedRect(trackRect, trackRect.Height / 2f))
                using (SolidBrush trackBrush = new SolidBrush(trackColor))
                {
                    g.FillPath(trackBrush, trackPath);
                    if (enabled)
                    {
                        using (Pen trackBorder = new Pen(Color.FromArgb(55, 255, 255, 255), 1f))
                        {
                            g.DrawPath(trackBorder, trackPath);
                        }
                    }
                }

                float knobSize = 14f;
                float knobX = _switchChecked ? (trackRect.Right - knobSize - 3f) : (trackRect.X + 3f);
                float knobY = trackRect.Y + 3f;
                using (SolidBrush knobBrush = new SolidBrush(enabled ? Color.White : Color.FromArgb(236, 238, 240)))
                {
                    g.FillEllipse(knobBrush, knobX, knobY, knobSize, knobSize);
                }
            }
        }

        private RoundedPanel _cardOverrides;
        private OverrideBlockCardButton _btnSecDns;
        private OverrideBlockCardButton _btnSecSniffer;
        private OverrideBlockCardButton _btnSecHosts;
        private OverrideBlockCardButton _btnSecRules;

        private Label _lblNetRepairStatus;
        private CrispyButton _btnRepairNetwork;

        private bool _settingsBusy = false;
        private bool _isNativeMode = false;
        private string _committedMixed = "";
        private string _committedRedir = "";
        private string _committedTProxy = "";
        private string _committedCtrl = "";
        private string _committedSecret = "";

        public SettingsView()
        {
            this.DoubleBuffered = true;
            this.BackColor = Theme.ColorBg;
            this.Size = new Size(760, 366);
            InitializeComponents();
        }

        private void InitializeComponents()
        {
            Font fLbl = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Regular);
            Font fBtn = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Bold);
            Color cHint = ColorTranslator.FromHtml("#6B727A");

            // Left column: Ports & Controller (single-column top-to-bottom left-aligned form)
            RoundedPanel cardPorts = new RoundedPanel
            {
                Location = new Point(16, 14),
                Size = new Size(356, 336),
                BackColor = Theme.ColorPanelBg,
                BorderColor = Theme.ColorPanelBorder,
                BorderRadius = 10,
                Text = "端口与控制接口 / Ports & Controller",
                TextFont = DpiFont.Get("Microsoft YaHei UI", 8.75f, FontStyle.Bold),
                TextColor = Theme.ColorText
            };
            this.Controls.Add(cardPorts);

            _lblMixedPort = new Label
            {
                Location = new Point(16, 36),
                Size = new Size(92, 26),
                Font = fLbl,
                ForeColor = Theme.ColorText,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "Mixed Port:"
            };
            cardPorts.Controls.Add(_lblMixedPort);

            _txtMixedPort = CreateSettingsTextBox(new Point(110, 36), new Size(230, 26));
            BindPortKeyShortcuts(_txtMixedPort);
            cardPorts.Controls.Add(_txtMixedPort);

            _lblRedirPort = new Label
            {
                Location = new Point(16, 82),
                Size = new Size(92, 26),
                Font = fLbl,
                ForeColor = Theme.ColorText,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "Redir Port:"
            };
            cardPorts.Controls.Add(_lblRedirPort);

            _txtRedirPort = CreateSettingsTextBox(new Point(110, 82), new Size(230, 26));
            BindPortKeyShortcuts(_txtRedirPort);
            cardPorts.Controls.Add(_txtRedirPort);

            _lblTProxyPort = new Label
            {
                Location = new Point(16, 128),
                Size = new Size(92, 26),
                Font = fLbl,
                ForeColor = Theme.ColorText,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "TProxy Port:"
            };
            cardPorts.Controls.Add(_lblTProxyPort);

            _txtTProxyPort = CreateSettingsTextBox(new Point(110, 128), new Size(230, 26));
            BindPortKeyShortcuts(_txtTProxyPort);
            cardPorts.Controls.Add(_txtTProxyPort);

            _lblController = new Label
            {
                Location = new Point(16, 174),
                Size = new Size(92, 26),
                Font = fLbl,
                ForeColor = Theme.ColorText,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "UI Controller:"
            };
            cardPorts.Controls.Add(_lblController);

            _txtController = CreateSettingsTextBox(new Point(110, 174), new Size(230, 26));
            BindPortKeyShortcuts(_txtController);
            cardPorts.Controls.Add(_txtController);

            Label lblSecret = new Label
            {
                Location = new Point(16, 220),
                Size = new Size(92, 26),
                Font = fLbl,
                ForeColor = Theme.ColorText,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "Secret:"
            };
            cardPorts.Controls.Add(lblSecret);

            _txtSecret = CreateSettingsTextBox(new Point(110, 220), new Size(190, 26));
            _txtSecret.InnerTextBox.UseSystemPasswordChar = true;
            BindPortKeyShortcuts(_txtSecret);
            cardPorts.Controls.Add(_txtSecret);

            _btnToggleSecret = new EyeToggleButton
            {
                Location = new Point(306, 219),
                Size = new Size(34, 28),
                Revealed = false
            };
            _btnToggleSecret.Click += (s, e) =>
            {
                bool reveal = !_btnToggleSecret.Revealed;
                _btnToggleSecret.Revealed = reveal;
                _txtSecret.InnerTextBox.UseSystemPasswordChar = !reveal;
            };
            cardPorts.Controls.Add(_btnToggleSecret);

            _btnSavePorts = new CrispyButton
            {
                Location = new Point(16, 282),
                Size = new Size(156, 38),
                BorderRadius = 8,
                LargeIconDualRow = true,
                NormalColor = Theme.ColorStart,
                HoverColor = Theme.ColorStartHover,
                ForeColor = Color.White,
                Font = fBtn,
                Text = "✅ 保存\nSave"
            };
            _btnSavePorts.Click += (s, e) => HandleSavePortsClick();
            cardPorts.Controls.Add(_btnSavePorts);

            _btnResetPorts = new CrispyButton
            {
                Location = new Point(184, 282),
                Size = new Size(156, 38),
                BorderRadius = 8,
                LargeIconDualRow = true,
                NormalColor = Theme.ColorStop,
                HoverColor = Theme.ColorStopHover,
                ForeColor = Color.White,
                Font = fBtn,
                Text = "↺ 重置\nReset"
            };
            _btnResetPorts.Click += (s, e) => HandleResetPortsClick();
            cardPorts.Controls.Add(_btnResetPorts);

            // Right column top: Block Overrides (clean 2x2 grid)
            _cardOverrides = new RoundedPanel
            {
                Location = new Point(388, 14),
                Size = new Size(356, 152),
                BackColor = Theme.ColorPanelBg,
                BorderColor = Theme.ColorPanelBorder,
                BorderRadius = 10,
                Text = "配置块覆写 / Block Overrides",
                TextFont = DpiFont.Get("Microsoft YaHei UI", 8.75f, FontStyle.Bold),
                TextColor = Theme.ColorText
            };
            this.Controls.Add(_cardOverrides);

            _btnSecDns = CreateSectionCard(new Point(16, 34), "dns", "DNS");
            _btnSecSniffer = CreateSectionCard(new Point(184, 34), "sniffer", "Sniffer");
            _btnSecHosts = CreateSectionCard(new Point(16, 92), "hosts", "Hosts");
            _btnSecRules = CreateSectionCard(new Point(184, 92), "rules", "Rules");
            _cardOverrides.Controls.Add(_btnSecDns);
            _cardOverrides.Controls.Add(_btnSecSniffer);
            _cardOverrides.Controls.Add(_btnSecHosts);
            _cardOverrides.Controls.Add(_btnSecRules);

            // Right column bottom: Network Repair
            RoundedPanel cardNet = new RoundedPanel
            {
                Location = new Point(388, 178),
                Size = new Size(356, 172),
                BackColor = Theme.ColorPanelBg,
                BorderColor = Theme.ColorPanelBorder,
                BorderRadius = 10,
                Text = "网络与连接修复 / Network Repair",
                TextFont = DpiFont.Get("Microsoft YaHei UI", 8.75f, FontStyle.Bold),
                TextColor = Theme.ColorText
            };
            this.Controls.Add(cardNet);

            _lblNetRepairStatus = new Label
            {
                Location = new Point(16, 34),
                Size = new Size(324, 72),
                Font = DpiFont.Get("Microsoft YaHei UI", 8.0f, FontStyle.Regular),
                ForeColor = cHint,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "遇到局域网/手机互联失败、切换异常或代理残留时，一键刷新 DNS、断开旧连接并校准系统代理。\nFlush DNS, close old connections, and recalibrate proxy when LAN/device sharing or mode switching fails."
            };
            cardNet.Controls.Add(_lblNetRepairStatus);

            _btnRepairNetwork = new CrispyButton
            {
                Location = new Point(16, 118),
                Size = new Size(324, 38),
                BorderRadius = 8,
                LargeIconDualRow = true,
                NormalColor = Theme.ColorRestart,
                HoverColor = Theme.ColorRestartHover,
                ForeColor = Color.White,
                Font = fBtn,
                Text = "🔧 一键修复网络\nRepair Network"
            };
            _btnRepairNetwork.Click += (s, e) => HandleRepairNetworkClick();
            cardNet.Controls.Add(_btnRepairNetwork);
        }

        private void BindPortKeyShortcuts(ModernTextBox box)
        {
            if (box == null || box.InnerTextBox == null) return;
            box.InnerTextBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    HandleSavePortsClick();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    RestorePortsFromCommitted();
                }
            };
        }

        private void RestorePortsFromCommitted()
        {
            if (_txtMixedPort != null) _txtMixedPort.Text = _committedMixed;
            if (_txtRedirPort != null) _txtRedirPort.Text = _committedRedir;
            if (_txtTProxyPort != null) _txtTProxyPort.Text = _committedTProxy;
            if (_txtController != null) _txtController.Text = _committedCtrl;
            if (_txtSecret != null) _txtSecret.Text = _committedSecret;
        }

        private ModernTextBox CreateSettingsTextBox(Point loc, Size sz)
        {
            return new ModernTextBox
            {
                Location = loc,
                Size = sz,
                BackColor = Theme.ColorInputBg,
                BorderColor = Theme.ColorInputBorder,
                FocusBorderColor = Theme.ColorInputFocusBorder
            };
        }

        private OverrideBlockCardButton CreateSectionCard(Point loc, string sectionKey, string displayTitle)
        {
            var card = new OverrideBlockCardButton
            {
                Location = loc,
                Size = new Size(156, 46),
                NormalColor = Theme.ColorPrimary,
                HoverColor = Theme.ColorPrimaryHover,
                Title = displayTitle,
                SwitchChecked = false
            };
            string captured = sectionKey;
            card.CardClicked += (s, e) => OpenSectionOverrideEditor(captured);
            card.ToggleClicked += (s, e) => HandleSectionToggleClick(captured);
            return card;
        }

        private static string GetSectionDisplayName(string sectionKey)
        {
            if (string.Equals(sectionKey, "sniffer", StringComparison.OrdinalIgnoreCase)) return "Sniffer";
            if (string.Equals(sectionKey, "hosts", StringComparison.OrdinalIgnoreCase)) return "Hosts";
            if (string.Equals(sectionKey, "rules", StringComparison.OrdinalIgnoreCase)) return "Rules";
            return "DNS";
        }

        private static void ReadBasePortsSnapshot(
            out string baseMixed,
            out string baseRedir,
            out string baseTProxy,
            out string baseCtrl,
            out string baseSecret)
        {
            baseMixed = "7890";
            baseRedir = "";
            baseTProxy = "";
            baseCtrl = "127.0.0.1:9090";
            baseSecret = "";
            try
            {
                string basePath = CoreLifecycleEngine.GetActiveBaseConfigPath();
                if (!File.Exists(basePath)
                    && string.Equals(basePath, CoreLifecycleEngine.NativeConfigPath, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(CoreLifecycleEngine.ConfigPath))
                {
                    basePath = CoreLifecycleEngine.ConfigPath;
                }
                if (!File.Exists(basePath)) return;

                string baseRaw = File.ReadAllText(basePath, Encoding.UTF8);
                int mixed = CoreLifecycleEngine.ExtractTopLevelIntScalar(baseRaw, "mixed-port");
                if (mixed <= 0) mixed = CoreLifecycleEngine.ExtractTopLevelIntScalar(baseRaw, "port");
                if (mixed > 0) baseMixed = mixed.ToString();

                int redir = CoreLifecycleEngine.ExtractTopLevelIntScalar(baseRaw, "redir-port");
                if (redir > 0) baseRedir = redir.ToString();

                int tproxy = CoreLifecycleEngine.ExtractTopLevelIntScalar(baseRaw, "tproxy-port");
                if (tproxy > 0) baseTProxy = tproxy.ToString();

                string ctrl = CoreLifecycleEngine.ExtractExternalControllerFromYaml(baseRaw);
                if (!string.IsNullOrEmpty(ctrl)) baseCtrl = ctrl;

                baseSecret = CoreLifecycleEngine.ExtractSecretFromYaml(baseRaw) ?? "";
            }
            catch { }
        }

        public void RefreshView()
        {
            string portsOvText = CoreLifecycleEngine.ReadOverridePartText("ports");
            OverridePortsModel model = YamlMergeEngine.ExtractPortsModel(portsOvText);

            string baseMixed, baseRedir, baseTProxy, baseCtrl, baseSecret;
            ReadBasePortsSnapshot(out baseMixed, out baseRedir, out baseTProxy, out baseCtrl, out baseSecret);

            if (_lblMixedPort != null) _lblMixedPort.Text = "Mixed Port:";
            if (_lblRedirPort != null) _lblRedirPort.Text = "Redir Port:";
            if (_lblTProxyPort != null) _lblTProxyPort.Text = "TProxy Port:";
            if (_lblController != null) _lblController.Text = "UI Controller:";

            string effMixed = !string.IsNullOrEmpty(model.MixedPort) ? model.MixedPort : baseMixed;
            string effRedir = !string.IsNullOrEmpty(model.RedirPort) ? model.RedirPort : baseRedir;
            string effTProxy = !string.IsNullOrEmpty(model.TProxyPort) ? model.TProxyPort : baseTProxy;
            string effCtrl = !string.IsNullOrEmpty(model.ExternalController) ? model.ExternalController : baseCtrl;
            string effSecret = model.HasSecretOverride ? (model.Secret ?? "") : baseSecret;

            if (_txtMixedPort != null) _txtMixedPort.Text = effMixed;
            if (_txtRedirPort != null) _txtRedirPort.Text = effRedir;
            if (_txtTProxyPort != null) _txtTProxyPort.Text = effTProxy;
            if (_txtController != null) _txtController.Text = effCtrl;
            if (_txtSecret != null) _txtSecret.Text = effSecret;

            _committedMixed = effMixed;
            _committedRedir = effRedir;
            _committedTProxy = effTProxy;
            _committedCtrl = effCtrl;
            _committedSecret = effSecret;

            _isNativeMode = string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase);

            if (_btnSecDns != null) _btnSecDns.SwitchChecked = CoreLifecycleEngine.IsOverridePartEnabled("dns");
            if (_btnSecSniffer != null) _btnSecSniffer.SwitchChecked = CoreLifecycleEngine.IsOverridePartEnabled("sniffer");
            if (_btnSecHosts != null) _btnSecHosts.SwitchChecked = CoreLifecycleEngine.IsOverridePartEnabled("hosts");
            if (_btnSecRules != null) _btnSecRules.SwitchChecked = CoreLifecycleEngine.IsOverridePartEnabled("rules");

            if (_cardOverrides != null)
            {
                _cardOverrides.BackColor = _isNativeMode ? Theme.ColorPanelDisabled : Theme.ColorPanelBg;
                _cardOverrides.TextColor = _isNativeMode ? Theme.ColorTextDisabled : Theme.ColorText;
            }

            ApplySettingsInteractiveState();
            if (_cardOverrides != null) _cardOverrides.Invalidate(true);
        }

        private void ApplySettingsInteractiveState()
        {
            bool portsEnabled = !_settingsBusy;
            bool blocksEnabled = !_settingsBusy && !_isNativeMode;
            if (_btnSavePorts != null) _btnSavePorts.Enabled = portsEnabled;
            if (_btnResetPorts != null) _btnResetPorts.Enabled = portsEnabled;
            if (_txtMixedPort != null && _txtMixedPort.InnerTextBox != null) _txtMixedPort.InnerTextBox.ReadOnly = _settingsBusy;
            if (_txtRedirPort != null && _txtRedirPort.InnerTextBox != null) _txtRedirPort.InnerTextBox.ReadOnly = _settingsBusy;
            if (_txtTProxyPort != null && _txtTProxyPort.InnerTextBox != null) _txtTProxyPort.InnerTextBox.ReadOnly = _settingsBusy;
            if (_txtController != null && _txtController.InnerTextBox != null) _txtController.InnerTextBox.ReadOnly = _settingsBusy;
            if (_txtSecret != null && _txtSecret.InnerTextBox != null) _txtSecret.InnerTextBox.ReadOnly = _settingsBusy;
            if (_btnSecDns != null) _btnSecDns.Enabled = blocksEnabled;
            if (_btnSecSniffer != null) _btnSecSniffer.Enabled = blocksEnabled;
            if (_btnSecHosts != null) _btnSecHosts.Enabled = blocksEnabled;
            if (_btnSecRules != null) _btnSecRules.Enabled = blocksEnabled;
            if (_btnRepairNetwork != null) _btnRepairNetwork.Enabled = portsEnabled;
        }

        private void HandleSectionToggleClick(string sectionKey)
        {
            if (_settingsBusy || _isNativeMode) return;
            bool currentlyEnabled = CoreLifecycleEngine.IsOverridePartEnabled(sectionKey);
            bool targetEnabled = !currentlyEnabled;
            if (targetEnabled && !CoreLifecycleEngine.HasOverridePart(sectionKey))
            {
                OpenSectionOverrideEditor(sectionKey);
                return;
            }

            string display = GetSectionDisplayName(sectionKey);
            SetSettingsBusy(true);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string err;
                bool restarted;
                bool ok = CoreLifecycleEngine.SetOverridePartEnabledAndReload(sectionKey, targetEnabled, out err, out restarted);

                if (this.IsDisposed || !this.IsHandleCreated) return;
                try
                {
                    this.BeginInvoke((MethodInvoker)delegate
                    {
                        if (this.IsDisposed) return;
                        SetSettingsBusy(false);
                        RefreshView();
                        if (ok)
                        {
                            OnSettingsApplied();
                            string msg = targetEnabled
                                ? (display + " 覆写已开启 / Enabled")
                                : (display + " 覆写已关闭 / Disabled");
                            FloatingToastControl.ShowToast(this.FindForm(), "配置块覆写 / Block Overrides", msg, "success", ToastAnchorLeftCol);
                        }
                        else
                        {
                            CenterMsgBox.Show(
                                this.FindForm(),
                                string.IsNullOrEmpty(err) ? "切换覆写开关失败。\nFailed to toggle block override." : err,
                                "切换失败 / Toggle Failed",
                                MsgBoxButtonsType.OK,
                                MsgBoxIconType.Error);
                        }
                    });
                }
                catch { }
            });
        }

        private void SetSettingsBusy(bool busy)
        {
            _settingsBusy = busy;
            ApplySettingsInteractiveState();
        }

        private void OnSettingsApplied()
        {
            if (SettingsApplied != null)
            {
                try { SettingsApplied(this, EventArgs.Empty); } catch { }
            }
        }

        private void ApplyPortsOverrideAsync(string updatedPortsYaml, bool isReset)
        {
            if (_settingsBusy) return;
            SetSettingsBusy(true);
            if (isReset)
            {
                if (_btnResetPorts != null)
                {
                    _btnResetPorts.Text = "⏳ 重置中\nResetting";
                    _btnResetPorts.Invalidate();
                }
            }
            else if (_btnSavePorts != null)
            {
                _btnSavePorts.Text = "⏳ 保存中\nSaving";
                _btnSavePorts.Invalidate();
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string err;
                bool restarted;
                bool ok = CoreLifecycleEngine.ApplyOverridePartAndReload("ports", updatedPortsYaml, out err, out restarted);

                if (this.IsDisposed || !this.IsHandleCreated) return;
                try
                {
                    this.BeginInvoke((MethodInvoker)delegate
                    {
                        if (this.IsDisposed) return;
                        if (_btnSavePorts != null)
                        {
                            _btnSavePorts.Text = "✅ 保存\nSave";
                            _btnSavePorts.Invalidate();
                        }
                        if (_btnResetPorts != null)
                        {
                            _btnResetPorts.Text = "↺ 重置\nReset";
                            _btnResetPorts.Invalidate();
                        }
                        SetSettingsBusy(false);
                        RefreshView();
                        if (ok)
                        {
                            OnSettingsApplied();
                            string msg;
                            if (isReset)
                            {
                                msg = "已重置为默认 / Reset";
                            }
                            else if (CoreLifecycleEngine.IsCoreRunning())
                            {
                                msg = restarted
                                    ? "已保存并重启 / Restarted"
                                    : "已保存并重载 / Reloaded";
                            }
                            else
                            {
                                msg = "已保存，下次生效 / Saved";
                            }
                            FloatingToastControl.ShowToast(this.FindForm(), "端口与控制接口 / Ports", msg, "success", ToastAnchorRightCol);
                        }
                        else
                        {
                            CenterMsgBox.Show(
                                this.FindForm(),
                                string.IsNullOrEmpty(err) ? "保存或应用覆写失败。\nFailed to apply override." : err,
                                "应用失败 / Apply Failed",
                                MsgBoxButtonsType.OK,
                                MsgBoxIconType.Error);
                        }
                    });
                }
                catch { }
            });
        }

        private void HandleSavePortsClick()
        {
            if (_settingsBusy) return;
            string mixed, redir, tproxy, ctrl, err;
            if (!YamlMergeEngine.TryNormalizePortInput(_txtMixedPort.Text, out mixed, out err) ||
                !YamlMergeEngine.TryNormalizePortInput(_txtRedirPort.Text, out redir, out err) ||
                !YamlMergeEngine.TryNormalizePortInput(_txtTProxyPort.Text, out tproxy, out err) ||
                !YamlMergeEngine.TryNormalizeControllerInput(_txtController.Text, out ctrl, out err))
            {
                CenterMsgBox.Show(this.FindForm(), err, "输入无效 / Invalid Input", MsgBoxButtonsType.OK, MsgBoxIconType.Warning);
                return;
            }

            string secretVal = _txtSecret.Text ?? "";
            bool unchanged = string.Equals(mixed, _committedMixed, StringComparison.Ordinal)
                && string.Equals(redir, _committedRedir, StringComparison.Ordinal)
                && string.Equals(tproxy, _committedTProxy, StringComparison.Ordinal)
                && string.Equals(ctrl, _committedCtrl, StringComparison.OrdinalIgnoreCase)
                && string.Equals(secretVal, _committedSecret, StringComparison.Ordinal);
            if (unchanged)
            {
                FloatingToastControl.ShowToast(this.FindForm(), "端口与控制接口 / Ports", "配置无变更 / No changes", "success", ToastAnchorRightCol);
                return;
            }

            string baseMixed, baseRedir, baseTProxy, baseCtrl, baseSecret;
            ReadBasePortsSnapshot(out baseMixed, out baseRedir, out baseTProxy, out baseCtrl, out baseSecret);

            var model = new OverridePortsModel
            {
                MixedPort = (!string.IsNullOrEmpty(mixed) && !string.Equals(mixed, baseMixed, StringComparison.Ordinal)) ? mixed : "",
                RedirPort = (!string.IsNullOrEmpty(redir) && !string.Equals(redir, baseRedir, StringComparison.Ordinal)) ? redir : "",
                TProxyPort = (!string.IsNullOrEmpty(tproxy) && !string.Equals(tproxy, baseTProxy, StringComparison.Ordinal)) ? tproxy : "",
                ExternalController = (!string.IsNullOrEmpty(ctrl) && !string.Equals(ctrl, baseCtrl, StringComparison.OrdinalIgnoreCase)) ? ctrl : ""
            };

            if (!string.Equals(secretVal, baseSecret, StringComparison.Ordinal))
            {
                model.HasSecretOverride = true;
                model.Secret = secretVal;
            }
            else
            {
                model.HasSecretOverride = false;
                model.Secret = "";
            }

            string updated = YamlMergeEngine.ApplyPortsModelToOverride("", model);
            ApplyPortsOverrideAsync(updated, false);
        }

        private void HandleResetPortsClick()
        {
            if (_settingsBusy) return;
            if (!CoreLifecycleEngine.HasOverridePart("ports"))
            {
                RefreshView();
                FloatingToastControl.ShowToast(this.FindForm(), "端口与控制接口 / Ports", "当前已为默认 / Default", "success", ToastAnchorRightCol);
                return;
            }
            ApplyPortsOverrideAsync("", true);
        }

        private void OpenSectionOverrideEditor(string sectionKey)
        {
            if (_settingsBusy || _isNativeMode) return;
            string display = sectionKey.ToUpperInvariant();
            if (sectionKey == "sniffer") display = "Sniffer";
            else if (sectionKey == "hosts") display = "Hosts";
            else if (sectionKey == "rules") display = "Rules";

            bool isRules = string.Equals(sectionKey, "rules", StringComparison.OrdinalIgnoreCase);
            string currentPart = CoreLifecycleEngine.ReadOverridePartText(sectionKey);
            string baseBlockRaw = "";
            if (!isRules)
            {
                try
                {
                    if (File.Exists(CoreLifecycleEngine.ConfigPath))
                    {
                        string baseRaw = File.ReadAllText(CoreLifecycleEngine.ConfigPath, Encoding.UTF8);
                        baseBlockRaw = YamlMergeEngine.ExtractTopLevelBlockRaw(baseRaw, sectionKey);
                    }
                }
                catch { }
            }

            string initialText = isRules
                ? currentPart
                : (YamlMergeEngine.HasEffectiveOverrideContent(currentPart) ? currentPart : baseBlockRaw);
            string templateText = isRules
                ? YamlMergeEngine.GetSectionTemplate("rules")
                : baseBlockRaw;
            string subtitle = isRules
                ? "+rules: 前插 Prepend  |  rules+: 后插 Append  |  rules: 整表替换 Replace"
                : "";

            bool saved = YamlEditorDialog.Show(
                this.FindForm(),
                "编辑 " + display + " 覆写 / Edit " + display + " Override",
                subtitle,
                initialText,
                templateText,
                (string draft, out string errMsg) =>
                {
                    errMsg = "";
                    try
                    {
                        string payload = draft ?? "";
                        if (!isRules && (!YamlMergeEngine.HasEffectiveOverrideContent(payload)
                            || (!string.IsNullOrEmpty(baseBlockRaw) && YamlMergeEngine.AreYamlBlocksEquivalent(payload, baseBlockRaw))))
                        {
                            payload = "";
                        }
                        bool restarted;
                        return CoreLifecycleEngine.ApplyOverridePartAndReload(sectionKey, payload, out errMsg, out restarted);
                    }
                    catch (YamlParseException yex)
                    {
                        errMsg = yex.Message;
                        return false;
                    }
                },
                !isRules);

            if (saved)
            {
                RefreshView();
                OnSettingsApplied();
                string savedMsg = CoreLifecycleEngine.HasOverridePart(sectionKey)
                    ? display + " 覆写已生效 / Applied"
                    : display + " 已恢复默认 / Default";
                FloatingToastControl.ShowToast(this.FindForm(), "配置块覆写 / Block Overrides", savedMsg, "success", ToastAnchorLeftCol);
            }
        }

        private void HandleRepairNetworkClick()
        {
            if (_settingsBusy) return;
            SetSettingsBusy(true);
            if (_btnRepairNetwork != null)
            {
                _btnRepairNetwork.Text = "⏳ 修复中\nRepairing";
                _btnRepairNetwork.Invalidate();
            }
            MethodInvoker restoreRepairBtn = delegate
            {
                if (_btnRepairNetwork != null)
                {
                    _btnRepairNetwork.Text = "🔧 一键修复网络\nRepair Network";
                    _btnRepairNetwork.Invalidate();
                }
                SetSettingsBusy(false);
            };

            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<KeyValuePair<int, string>> fwdIfs;
                try
                {
                    fwdIfs = CoreLifecycleEngine.DetectConflictingIpv4ForwardingInterfaces();
                }
                catch
                {
                    fwdIfs = new List<KeyValuePair<int, string>>();
                }
                if (this.IsDisposed || !this.IsHandleCreated) return;
                try
                {
                    this.BeginInvoke((MethodInvoker)delegate
                    {
                        if (this.IsDisposed) return;
                        bool disableFwd = false;
                        if (fwdIfs.Count > 0)
                        {
                            var names = new List<string>();
                            for (int i = 0; i < fwdIfs.Count; i++)
                            {
                                names.Add("• " + fwdIfs[i].Value);
                            }
                            DialogResult r = CenterMsgBox.Show(
                                this.FindForm(),
                                "检测到以下活跃网卡开启了 IPv4 转发（开启 TUN 时可能引起路由冲突）：\n" + string.Join("\n", names.ToArray())
                                + "\n\n是否在修复网络时顺带关闭这些网卡的 IPv4 转发？\n（选「否」将保留转发开关，继续执行 DNS / 连接 / 系统代理修复）\n\n"
                                + "Active adapters have IPv4 Forwarding enabled (may conflict with TUN mode).\nDisable IPv4 Forwarding as part of repair?\n(Choose 'No' to keep forwarding and still repair DNS, connections & system proxy.)",
                                "网络修复选项 / Network Repair Options",
                                MsgBoxButtonsType.YesNo,
                                MsgBoxIconType.Warning);
                            if (r == DialogResult.Cancel)
                            {
                                restoreRepairBtn();
                                return;
                            }
                            disableFwd = (r == DialogResult.Yes);
                        }

                        ThreadPool.QueueUserWorkItem(__ =>
                        {
                            string summary;
                            bool hadError;
                            CoreLifecycleEngine.RepairNetworkConflicts(disableFwd, out summary, out hadError);
                            if (this.IsDisposed || !this.IsHandleCreated) return;
                            try
                            {
                                this.BeginInvoke((MethodInvoker)delegate
                                {
                                    if (this.IsDisposed) return;
                                    restoreRepairBtn();
                                    OnSettingsApplied();
                                    CenterMsgBox.Show(
                                        this.FindForm(),
                                        summary,
                                        hadError ? "修复完成（含警告）/ Done with Warnings" : "修复完成 / Repair Complete",
                                        MsgBoxButtonsType.OK,
                                        hadError ? MsgBoxIconType.Warning : MsgBoxIconType.Information);
                                });
                            }
                            catch { }
                        });
                    });
                }
                catch { }
            });
        }
    }
}
