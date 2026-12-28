using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using dekisugiwin.Common;
using dekisugiwin.Core;
using dekisugiwin.UI.Dialogs;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.UI.Views
{
    public partial class DashboardView : CompositedPanel
    {
        public SegmentedModeSwitch ToggleMode;
        public HeaderVerticalDivider HeaderDivider;
        public ToggleSwitch ToggleTun;
        public DualLabel LblTun;
        public ToggleSwitch ToggleUwp;
        public DualLabel LblUwp;
        public ToggleSwitch ToggleAuto;
        public DualLabel LblAuto;

        public RoundedPanel PnlCustomOuter;
        public DualLabel Lbl1, Lbl2, Lbl3;
        public ModernTextBox TxtUrl1, TxtUrl2, TxtUrl3;
        public CrispyButton BtnSaveCustom, BtnRestoreCustom;
        private CustomNodesPillButton _btnCustomNodes;

        private sealed class CustomNodesPillButton : Control
        {
            private int _nodeCount = 0;
            private bool _hover = false;
            private bool _pressed = false;
            private Font _fontText;
            private Font _fontBadge;

            public int NodeCount
            {
                get { return _nodeCount; }
                set { if (_nodeCount != value) { _nodeCount = value; this.Invalidate(); } }
            }

            public CustomNodesPillButton()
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
                this.Size = new Size(158, 30);
                _fontText = DpiFont.Get("Microsoft YaHei UI", 7.5f, FontStyle.Bold);
                _fontBadge = DpiFont.Get("Microsoft YaHei UI", 7.0f, FontStyle.Bold);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    if (_fontText != null) { try { _fontText.Dispose(); } catch { } _fontText = null; }
                    if (_fontBadge != null) { try { _fontBadge.Dispose(); } catch { } _fontBadge = null; }
                }
                base.Dispose(disposing);
            }

            protected override void OnMouseEnter(EventArgs e) { if (!this.Enabled) return; _hover = true; this.Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; this.Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseDown(MouseEventArgs e) { if (this.Enabled) { _pressed = true; this.Invalidate(); } base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; this.Invalidate(); base.OnMouseUp(e); }
            protected override void OnEnabledChanged(EventArgs e)
            {
                if (!this.Enabled) { _hover = false; _pressed = false; }
                this.Invalidate();
                base.OnEnabledChanged(e);
            }

            private static System.Drawing.Drawing2D.GraphicsPath MakeRounded(RectangleF r, float radius)
            {
                var path = new System.Drawing.Drawing2D.GraphicsPath();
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

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Color parentBg = (this.Parent != null) ? this.Parent.BackColor : Theme.ColorPanelBg;
                g.Clear(parentBg);

                bool enabled = this.Enabled;
                float offset = 2.0f;
                float bodyW = Math.Max(4f, (float)this.Width - 1f - offset);
                float bodyH = Math.Max(4f, (float)this.Height - 1f - offset);
                float radius = 7f;
                Color shadowCol = enabled ? Color.FromArgb(32, 28, 48) : Color.FromArgb(60, 32, 28, 48);
                Color borderCol = enabled ? Color.FromArgb(32, 28, 48) : Color.FromArgb(160, 165, 175);
                Color bg = !enabled ? Color.FromArgb(209, 213, 219) : (_hover ? Theme.ColorStartHover : Theme.ColorStart);
                Color fg = enabled ? Color.White : Color.FromArgb(156, 163, 175);

                if (!_pressed || !enabled)
                {
                    RectangleF sRect = new RectangleF(offset, offset, bodyW, bodyH);
                    using (var sPath = MakeRounded(sRect, radius))
                    using (var sBrush = new SolidBrush(shadowCol))
                    {
                        g.FillPath(sBrush, sPath);
                    }
                }

                float curX = (_pressed && enabled) ? offset : 0f;
                float curY = (_pressed && enabled) ? offset : 0f;
                RectangleF bodyRect = new RectangleF(curX, curY, bodyW, bodyH);
                using (var path = MakeRounded(bodyRect, radius))
                using (var brush = new SolidBrush(bg))
                using (var pen = new Pen(borderCol, 1.2f))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }

                bool hasBadge = (_nodeCount > 0);
                int badgeW = hasBadge ? Math.Max(18, (_nodeCount.ToString().Length * 7) + 8) : 0;
                int rightPad = hasBadge ? (badgeW + 10) : 6;
                Rectangle textRect = new Rectangle(
                    (int)Math.Round(bodyRect.X) + 6,
                    (int)Math.Round(bodyRect.Y),
                    Math.Max(20, (int)Math.Round(bodyRect.Width) - 6 - rightPad),
                    (int)Math.Round(bodyRect.Height));

                TextRenderer.DrawText(
                    g,
                    "🔗 自定义 / Custom",
                    _fontText,
                    textRect,
                    fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

                if (hasBadge)
                {
                    float bh = 16f;
                    float bx = bodyRect.Right - 6f - badgeW;
                    float by = bodyRect.Y + (bodyRect.Height - bh) / 2f;
                    RectangleF bRect = new RectangleF(bx, by, badgeW, bh);
                    using (var bPath = MakeRounded(bRect, bh / 2f))
                    using (var bBrush = new SolidBrush(enabled ? Color.White : Color.FromArgb(235, 237, 240)))
                    {
                        g.FillPath(bBrush, bPath);
                    }
                    TextRenderer.DrawText(
                        g,
                        _nodeCount.ToString(),
                        _fontBadge,
                        Rectangle.Round(bRect),
                        enabled ? Theme.ColorStart : Color.FromArgb(156, 163, 175),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }
            }
        }

        public RoundedPanel PnlNativeOuter;
        public DualLabel LblNatUrl;
        public ModernTextBox TxtNativeUrl;
        public CrispyButton BtnNatPull;

        public RoundedPanel PnlGlobalSS;
        public StatusBadge LblServiceStatus;
        public CrispyButton BtnGlobalStart;
        public CrispyButton BtnGlobalRestart;
        public CrispyButton BtnGlobalStop;

        public event EventHandler ServiceStateChanged;
        public bool IsActionProcessing { get { return _isActionProcessing; } }

        private bool _uiInitialized = false;
        private bool _isActionProcessing = false;
        private bool _suppressModeChange = false;
        private bool _suppressTunChange = false;
        private bool _suppressAutoChange = false;
        private bool _suppressUwpChange = false;
        private DateTime _lastAutoStartPollUtc = DateTime.MinValue;
        private DateTime _lastUwpPollUtc = DateTime.MinValue;

        private const string PlaceholderMainUrl = "请输入主要地址 (Enter Main URL)";
        private const string PlaceholderBackUrl = "请输入备用地址 (Enter Back URL)";
        private const string PlaceholderExtraUrl = "请输入额外地址 (Enter Extra URL)";
        private const string PlaceholderNativeUrl = "请输入原生订阅地址 (Enter Original URL)";

        private DateTime _lastMemTrimTime = DateTime.MinValue;
        private string _cachedProxyPort = null;
        private string _cachedWebUiPort = null;

        private string _syncedUrl1 = "";
        private string _syncedUrl2 = "";
        private string _syncedUrl3 = "";
        private string _syncedNativeUrl = "";
        private DateTime _lastConfigYamlWriteUtc = DateTime.MinValue;
        private long _lastConfigYamlLength = -1;
        private DateTime _lastSettingsXmlWriteUtc = DateTime.MinValue;
        private long _lastSettingsXmlLength = -1;
        private FileSystemWatcher _configWatcher = null;
        private System.Windows.Forms.Timer _configDebounceTimer = null;
        private int _livePollInFlight = 0;

        public DashboardView()
        {
            this.DoubleBuffered = true;
            this.BackColor = Theme.ColorBg;
            this.Size = new Size(760, 366);
            InitializeComponents();
            LoadConfigData();
            InitConfigFileWatcher();
            UpdatePanelStates();
            UpdateCoreStatusUI();
            _uiInitialized = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { if (_configWatcher != null) { _configWatcher.EnableRaisingEvents = false; _configWatcher.Dispose(); _configWatcher = null; } } catch { }
                try { if (_configDebounceTimer != null) { _configDebounceTimer.Stop(); _configDebounceTimer.Dispose(); _configDebounceTimer = null; } } catch { }
            }
            base.Dispose(disposing);
        }

        private void SetCueBanner(ModernTextBox tb, string placeholder)
        {
            if (tb == null || tb.InnerTextBox == null) return;
            tb.PlaceholderText = placeholder ?? "";
            TextBox inner = tb.InnerTextBox;
            if (inner.IsHandleCreated)
            {
                try { Win32.SendMessage(inner.Handle, Win32.EM_SETCUEBANNER, (IntPtr)1, placeholder); } catch {}
            }
            else
            {
                inner.AccessibleDescription = placeholder;
                inner.HandleCreated += (s, e) =>
                {
                    try { Win32.SendMessage(inner.Handle, Win32.EM_SETCUEBANNER, (IntPtr)1, inner.AccessibleDescription); } catch {}
                };
            }
        }

        private void InitializeComponents()
        {
            Font fontHeaderLabel = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Bold);
            Font fontBtnBold = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Bold);

            ToggleMode = new SegmentedModeSwitch
            {
                Location = new Point(16, 9),
                Size = new Size(172, 36),
                SwitchBgColor = Theme.ColorPanelBg,
                SwitchBorderColor = Theme.ColorPanelBorder,
                ActiveColorTop = Theme.ColorSwitchTop,
                ActiveColorBottom = Theme.ColorSwitchBottom,
                InactiveTextColor = Theme.ColorSwitchInactiveText,
                InactiveSubTextColor = Theme.ColorSwitchInactiveSub,
                HoverBgColor = Color.White,
                Checked = (ConfigManager.GetRunMode() == "native")
            };
            ToggleMode.CheckedChanged += (s, e) =>
            {
                if (!_uiInitialized || _suppressModeChange)
                {
                    UpdatePanelStates();
                    return;
                }
                if (_isActionProcessing || BlockFilter.Instance.Block || SegmentedModeSwitch.GlobalLocked)
                {
                    _suppressModeChange = true;
                    ToggleMode.Checked = (ConfigManager.GetRunMode() == "native");
                    UpdatePanelStates();
                    _suppressModeChange = false;
                    return;
                }
                HandleModeChange();
            };
            this.Controls.Add(ToggleMode);

            HeaderDivider = new HeaderVerticalDivider
            {
                Location = new Point(197, 14),
                Size = new Size(1, 26)
            };
            this.Controls.Add(HeaderDivider);

            ToggleTun = new ToggleSwitch
            {
                Location = new Point(206, 17),
                Size = new Size(38, 20),
                OnColor = Theme.ColorToggleOn,
                OffColor = Theme.ColorToggleOff,
                Checked = CoreLifecycleEngine.GetRealTunStatus()
            };
            ToggleTun.CheckedChanged += (s, e) =>
            {
                if (!_uiInitialized || _suppressTunChange) return;
                if (_isActionProcessing || BlockFilter.Instance.Block)
                {
                    _suppressTunChange = true;
                    ToggleTun.Checked = !ToggleTun.Checked;
                    _suppressTunChange = false;
                    return;
                }
                bool enable = ToggleTun.Checked;
                if (enable && !EnsureNoIpv4ForwardingConflictForTun())
                {
                    SetToggleCheckedSilent(ToggleTun, ref _suppressTunChange, false);
                    return;
                }
                InvokeToggleSwitchAction(
                    () =>
                    {
                        bool done = false;
                        bool tunOk = true;
                        bool realTun = enable;
                        string tunErr = "";
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try { tunOk = CoreLifecycleEngine.TryHandleTunChange(enable, out realTun, out tunErr); }
                            catch (Exception ex)
                            {
                                tunOk = false;
                                tunErr = ex.Message;
                                try { realTun = CoreLifecycleEngine.GetRealTunStatus(); } catch { }
                            }
                            finally { done = true; }
                        });
                        while (!done)
                        {
                            Thread.Sleep(25);
                            Application.DoEvents();
                        }
                        if (!tunOk && !string.IsNullOrEmpty(tunErr))
                        {
                            CenterMsgBox.Show(
                                this.FindForm(),
                                tunErr,
                                "TUN 切换失败 / TUN Toggle Failed",
                                MsgBoxButtonsType.OK,
                                MsgBoxIconType.Warning);
                        }
                    },
                    () =>
                    {
                        bool realTun = CoreLifecycleEngine.GetRealTunStatus();
                        _suppressTunChange = true;
                        ToggleTun.Checked = realTun;
                        _suppressTunChange = false;
                    },
                    1200);
            };
            this.Controls.Add(ToggleTun);

            LblTun = new DualLabel
            {
                Text = "TUN模式\nTUN Mode",
                Location = new Point(244, 14),
                AutoSize = false,
                Size = new Size(60, 36),
                Font = fontHeaderLabel
            };
            this.Controls.Add(LblTun);

            bool isWin8OrNewer = (Environment.OSVersion.Version >= new Version(6, 2));
            ToggleUwp = new ToggleSwitch
            {
                Location = new Point(514, 18),
                Size = new Size(38, 20),
                OnColor = Theme.ColorToggleOn,
                OffColor = Theme.ColorToggleOff,
                Checked = CoreLifecycleEngine.GetUwpExemptStatus(),
                Visible = isWin8OrNewer
            };
            ToggleUwp.CheckedChanged += (s, e) =>
            {
                if (!_uiInitialized || _suppressUwpChange) return;
                if (_isActionProcessing || BlockFilter.Instance.Block)
                {
                    SetToggleCheckedSilent(ToggleUwp, ref _suppressUwpChange, !ToggleUwp.Checked);
                    return;
                }
                bool target = ToggleUwp.Checked;
                int posX, posY;
                GetCenteredPopupPos(460, 160, out posX, out posY);

                InvokeToggleSwitchAction(
                    () =>
                    {
                        if (target) CoreLifecycleEngine.RunUwpExemptDialog(posX, posY);
                        else CoreLifecycleEngine.RunUwpResetDialog(posX, posY);
                    },
                    () => SetToggleCheckedSilent(ToggleUwp, ref _suppressUwpChange, CoreLifecycleEngine.GetUwpExemptStatus()),
                    1200);
            };
            this.Controls.Add(ToggleUwp);

            LblUwp = new DualLabel
            {
                Text = "回环豁免\nUWP Exempt",
                Location = new Point(556, 14),
                AutoSize = false,
                Size = new Size(70, 36),
                Font = fontHeaderLabel,
                Visible = isWin8OrNewer
            };
            this.Controls.Add(LblUwp);

            ToggleAuto = new ToggleSwitch
            {
                Location = new Point(644, 18),
                Size = new Size(38, 20),
                OnColor = Theme.ColorToggleOn,
                OffColor = Theme.ColorToggleOff,
                Checked = CoreLifecycleEngine.GetAutoStartStatus(false)
            };
            ToggleAuto.CheckedChanged += (s, e) =>
            {
                if (!_uiInitialized || _suppressAutoChange) return;
                if (_isActionProcessing || BlockFilter.Instance.Block)
                {
                    SetToggleCheckedSilent(ToggleAuto, ref _suppressAutoChange, !ToggleAuto.Checked);
                    return;
                }
                bool target = ToggleAuto.Checked;
                string arg = target ? "-AutoStart" : "-NoAutoStart";
                InvokeToggleSwitchAction(
                    () => CoreLifecycleEngine.InvokeSafeProcess(arg),
                    () => SetToggleCheckedSilent(ToggleAuto, ref _suppressAutoChange, CoreLifecycleEngine.GetAutoStartStatus(true)),
                    1200);
            };
            this.Controls.Add(ToggleAuto);

            LblAuto = new DualLabel
            {
                Text = "开机自启\nAuto Start",
                Location = new Point(686, 14),
                AutoSize = false,
                Size = new Size(58, 36),
                Font = fontHeaderLabel
            };
            this.Controls.Add(LblAuto);

            PnlCustomOuter = new RoundedPanel
            {
                Text = "增强模式设置\nEnhanced Mode Settings",
                Location = new Point(16, 55),
                Size = new Size(356, 296),
                BackColor = Theme.ColorPanelBg,
                BorderColor = Theme.ColorPanelBorder,
                TextColor = Theme.ColorText
            };
            this.Controls.Add(PnlCustomOuter);

            Lbl1 = new DualLabel { Text = "主要地址:\nMain URL:", Location = new Point(16, 38), AutoSize = false, Size = new Size(160, 30) };
            _btnCustomNodes = new CustomNodesPillButton
            {
                Location = new Point(182, 33),
                Size = new Size(158, 30)
            };
            _btnCustomNodes.Click += (s, e) => OpenCustomNodesDialog();
            TxtUrl1 = new ModernTextBox { Location = new Point(16, 72), Size = new Size(324, 26), BackColor = Theme.ColorInputBg, BorderColor = Theme.ColorInputBorder, FocusBorderColor = Theme.ColorInputFocusBorder };
            SetCueBanner(TxtUrl1, PlaceholderMainUrl);

            Lbl2 = new DualLabel { Text = "备用地址:\nBack URL:", Location = new Point(16, 108), AutoSize = false, Size = new Size(324, 30) };
            TxtUrl2 = new ModernTextBox { Location = new Point(16, 142), Size = new Size(324, 26), BackColor = Theme.ColorInputBg, BorderColor = Theme.ColorInputBorder, FocusBorderColor = Theme.ColorInputFocusBorder };
            SetCueBanner(TxtUrl2, PlaceholderBackUrl);

            Lbl3 = new DualLabel { Text = "额外地址:\nExtra URL:", Location = new Point(16, 178), AutoSize = false, Size = new Size(324, 30) };
            TxtUrl3 = new ModernTextBox { Location = new Point(16, 212), Size = new Size(324, 26), BackColor = Theme.ColorInputBg, BorderColor = Theme.ColorInputBorder, FocusBorderColor = Theme.ColorInputFocusBorder };
            SetCueBanner(TxtUrl3, PlaceholderExtraUrl);

            PnlCustomOuter.Controls.Add(Lbl1);
            PnlCustomOuter.Controls.Add(_btnCustomNodes);
            PnlCustomOuter.Controls.Add(TxtUrl1);
            PnlCustomOuter.Controls.Add(Lbl2);
            PnlCustomOuter.Controls.Add(TxtUrl2);
            PnlCustomOuter.Controls.Add(Lbl3);
            PnlCustomOuter.Controls.Add(TxtUrl3);

            BtnSaveCustom = new CrispyButton
            {
                Text = "✅ 保存地址\nSave URLs",
                Location = new Point(16, 248),
                Size = new Size(224, 38),
                CustomTextOffsetY = -1,
                LargeIconDualRow = true,
                NormalColor = Theme.ColorPrimary,
                HoverColor = Theme.ColorPrimaryHover,
                ForeColor = Color.White,
                Font = fontBtnBold
            };
            BtnSaveCustom.Click += (s, e) => SaveCustomSubscription();
            PnlCustomOuter.Controls.Add(BtnSaveCustom);

            BtnRestoreCustom = new CrispyButton
            {
                Text = "↩ 还原\nRestore",
                Location = new Point(250, 248),
                Size = new Size(90, 38),
                CustomTextOffsetY = -1,
                LargeIconDualRow = true,
                NormalColor = Theme.ColorStop,
                HoverColor = Theme.ColorStopHover,
                ForeColor = Color.White,
                Font = fontBtnBold
            };
            BtnRestoreCustom.Click += (s, e) => RestoreDefaultConfig();
            PnlCustomOuter.Controls.Add(BtnRestoreCustom);

            PnlNativeOuter = new RoundedPanel
            {
                Text = "原生模式设置\nOriginal Mode Settings",
                Location = new Point(388, 55),
                Size = new Size(356, 156),
                BackColor = Theme.ColorPanelBg,
                BorderColor = Theme.ColorPanelBorder,
                TextColor = Theme.ColorText
            };
            this.Controls.Add(PnlNativeOuter);

            LblNatUrl = new DualLabel { Text = "原生订阅地址:\nOriginal URL:", Location = new Point(16, 38), AutoSize = false, Size = new Size(324, 30) };
            TxtNativeUrl = new ModernTextBox { Location = new Point(16, 72), Size = new Size(324, 26), BackColor = Theme.ColorInputBg, BorderColor = Theme.ColorInputBorder, FocusBorderColor = Theme.ColorInputFocusBorder };
            SetCueBanner(TxtNativeUrl, PlaceholderNativeUrl);

            PnlNativeOuter.Controls.Add(LblNatUrl);
            PnlNativeOuter.Controls.Add(TxtNativeUrl);

            BtnNatPull = new CrispyButton
            {
                Text = "⬇ 下载原生配置\nDownload Config",
                Location = new Point(16, 108),
                Size = new Size(324, 38),
                CustomTextOffsetY = -1,
                LargeIconDualRow = true,
                NormalColor = Theme.ColorPrimary,
                HoverColor = Theme.ColorPrimaryHover,
                ForeColor = Color.White,
                Font = fontBtnBold
            };
            BtnNatPull.Click += (s, e) => PullNativeConfig();
            PnlNativeOuter.Controls.Add(BtnNatPull);

            PnlGlobalSS = new RoundedPanel
            {
                Text = "启停控制\nService Control",
                Location = new Point(388, 221),
                Size = new Size(356, 130),
                BackColor = Theme.ColorPanelBg,
                BorderColor = Theme.ColorPanelBorder,
                TextColor = Theme.ColorText
            };
            this.Controls.Add(PnlGlobalSS);

            LblServiceStatus = new StatusBadge
            {
                Location = new Point(16, 32),
                Size = new Size(324, 44),
                DotSize = 16,
                DotSpacing = 9,
                CenterInControl = false,
                ShowMetrics = true,
                StatusColor = Theme.ColorStop,
                Text = "已停止 (Stopped)"
            };
            PnlGlobalSS.Controls.Add(LblServiceStatus);

            BtnGlobalStart = new CrispyButton
            {
                Text = "▶ 启动\nStart",
                Location = new Point(16, 82),
                Size = new Size(324, 38),
                CustomTextOffsetY = -1,
                LargeIconDualRow = true,
                NormalColor = Theme.ColorStart,
                HoverColor = Theme.ColorStartHover,
                ForeColor = Color.White,
                Font = fontBtnBold
            };
            BtnGlobalStart.Click += (s, e) => StartService();
            PnlGlobalSS.Controls.Add(BtnGlobalStart);

            BtnGlobalRestart = new CrispyButton
            {
                Text = "🔄 重启\nRestart",
                Location = new Point(16, 82),
                Size = new Size(156, 38),
                CustomTextOffsetY = -1,
                LargeIconDualRow = true,
                NormalColor = Theme.ColorRestart,
                HoverColor = Theme.ColorRestartHover,
                ForeColor = Color.White,
                Font = fontBtnBold,
                Visible = false
            };
            BtnGlobalRestart.Click += (s, e) => RestartService();
            PnlGlobalSS.Controls.Add(BtnGlobalRestart);

            BtnGlobalStop = new CrispyButton
            {
                Text = "⏹ 停止\nStop",
                Location = new Point(184, 82),
                Size = new Size(156, 38),
                CustomTextOffsetY = -1,
                LargeIconDualRow = true,
                NormalColor = Theme.ColorStop,
                HoverColor = Theme.ColorStopHover,
                ForeColor = Color.White,
                Font = fontBtnBold,
                Visible = false
            };
            BtnGlobalStop.Click += (s, e) => StopService();
            PnlGlobalSS.Controls.Add(BtnGlobalStop);
        }

        private void SetPanelState(RoundedPanel panel, bool enabled)
        {
            if (panel == null) return;
            if (!enabled && panel.ContainsFocus)
            {
                try
                {
                    Form host = this.FindForm();
                    if (host != null) host.ActiveControl = null;
                }
                catch { }
            }
            panel.Enabled = enabled;
            panel.BackColor = enabled ? Theme.ColorPanelBg : Theme.ColorPanelDisabled;
            panel.TextColor = enabled ? Theme.ColorText : Theme.ColorTextDisabled;
            foreach (Control c in panel.Controls)
            {
                if (c is Label)
                {
                    if (c.Tag != null && c.Tag.ToString() == "StatusLabel") continue;
                    c.ForeColor = enabled ? Theme.ColorText : Theme.ColorTextDisabled;
                }
            }
            panel.Invalidate(true);
        }

        public void RefreshCustomNodesBadge()
        {
            if (_btnCustomNodes == null) return;
            int total, relay;
            CoreLifecycleEngine.GetCustomNodesSummary(out total, out relay);
            _btnCustomNodes.NodeCount = total;
            bool isNative = string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase);
            _btnCustomNodes.Enabled = !isNative;
            _btnCustomNodes.Invalidate();
        }

        private void OpenCustomNodesDialog()
        {
            if (_isActionProcessing) return;
            if (string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase)) return;
            bool saved = CustomNodesDialog.Show(this.FindForm());
            if (saved)
            {
                RefreshCustomNodesBadge();
                try { ProxyPreloadHelper.ResetAllCache(); } catch { }
                if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
                FloatingToastControl.ShowToast(this.FindForm(), "自定义与链式节点 / Custom Nodes", "节点已保存并生效 / Applied", "success", new Point(456, 44));
            }
        }

        public void UpdatePanelStates()
        {
            bool isNative = string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase);
            // 原生模式下禁用并置灰左侧增强模式设置区块；右侧原生模式设置保持可用，避免增强模式下尚未拉取 original.yaml 时无法先下载再切换的死锁
            SetPanelState(PnlCustomOuter, !isNative);
            SetPanelState(PnlNativeOuter, true);
            RefreshCustomNodesBadge();
        }

        private void InvokeToggleSwitchAction(Action action, Action syncAction, int cooldownMs)
        {
            if (BlockFilter.Instance.Block || ToggleSwitch.GlobalLocked || SegmentedModeSwitch.GlobalLocked || _isActionProcessing)
            {
                return;
            }
            Stopwatch sw = Stopwatch.StartNew();
            BlockFilter.Instance.Block = true;
            ToggleSwitch.GlobalLocked = true;
            SegmentedModeSwitch.GlobalLocked = true;
            _isActionProcessing = true;
            Form hostForm = this.FindForm();
            try
            {
                if (action != null) action();
            }
            finally
            {
                while (sw.ElapsedMilliseconds < cooldownMs)
                {
                    Application.DoEvents();
                    if (hostForm != null && hostForm.IsHandleCreated)
                    {
                        BlockFilter.PurgeMouse(hostForm.Handle);
                    }
                    Thread.Sleep(30);
                }
                sw.Stop();
                if (syncAction != null)
                {
                    try { syncAction(); } catch { }
                }
                if (hostForm != null && hostForm.IsHandleCreated)
                {
                    BlockFilter.PurgeMouse(hostForm.Handle);
                }
                BlockFilter.Instance.Block = false;
                ToggleSwitch.GlobalLocked = false;
                SegmentedModeSwitch.GlobalLocked = false;
                _isActionProcessing = false;
            }
        }

        private void HandleModeChange()
        {
            bool isNative = ToggleMode.Checked;
            if (isNative)
            {
                string natPath = ConfigManager.OriginalYamlPath;
                if (!File.Exists(natPath) || new FileInfo(natPath).Length < 20)
                {
                    CenterMsgBox.Show(
                        this.FindForm(),
                        "未找到有效的原生配置文件 original.yaml！\n\n请先在右侧面板点击【下载原生配置】成功后再切换模式。\nOriginal config original.yaml not found, please fetch it first.",
                        "提示 / Notice",
                        MsgBoxButtonsType.OK,
                        MsgBoxIconType.Warning);
                    _suppressModeChange = true;
                    try
                    {
                        ToggleMode.Checked = false;
                        UpdatePanelStates();
                    }
                    finally
                    {
                        _suppressModeChange = false;
                    }
                    return;
                }

                ConfigManager.SetRunMode("native");
                UpdatePanelStates();
            }
            else
            {
                ConfigManager.SetRunMode("custom");
                UpdatePanelStates();
            }

            _cachedProxyPort = null;
            _cachedWebUiPort = null;
            try { ProxyPreloadHelper.ResetAllCache(); } catch { }

            if (CoreLifecycleEngine.IsCoreRunning())
            {
                RestartServiceAsync(true);
            }
            else
            {
                InvokeToggleSwitchAction(
                    null,
                    () =>
                    {
                        _suppressModeChange = true;
                        ToggleMode.Checked = (ConfigManager.GetRunMode() == "native");
                        UpdatePanelStates();
                        _suppressModeChange = false;
                        if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
                    },
                    250);
            }
        }

        private void GetCenteredPopupPos(int w, int h, out int posX, out int posY)
        {
            Form hostForm = this.FindForm();
            posX = 0;
            posY = 0;
            if (hostForm != null)
            {
                posX = hostForm.Location.X + (hostForm.Width - w) / 2;
                posY = hostForm.Location.Y + (hostForm.Height - h) / 2;
                try
                {
                    Rectangle wa = Screen.FromControl(hostForm).WorkingArea;
                    if (posX < wa.Left) posX = wa.Left;
                    if (posY < wa.Top) posY = wa.Top;
                    if ((posX + w) > wa.Right) posX = wa.Right - w;
                    if ((posY + h) > wa.Bottom) posY = wa.Bottom - h;
                }
                catch { }
            }
            else
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                posX = wa.Left + (wa.Width - w) / 2;
                posY = wa.Top + (wa.Height - h) / 2;
            }
        }

        private static void SetToggleCheckedSilent(ToggleSwitch toggle, ref bool suppressFlag, bool val)
        {
            if (toggle == null || toggle.Checked == val) return;
            suppressFlag = true;
            try { toggle.Checked = val; }
            finally { suppressFlag = false; }
        }
    }
}
