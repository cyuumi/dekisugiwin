using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.Core;
using dekisugiwin.UI.Dialogs;
using dekisugiwin.UI.Views;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.UI
{
    public class FormMain : CompositedForm
    {
        private CompositedPanel _pnlSidebar;
        private NavRailButton _btnNavDashboard;
        private NavRailButton _btnNavNodes;
        private NavRailButton _btnNavAdvanced;
        private NavRailButton _btnNavWebUi;
        private NavRailButton _btnNavUpdate;

        private DashboardView _viewDashboard;
        private NodesView _viewNodes;
        private AdvancedView _viewAdvanced;

        private const int StatusIntervalForegroundMs = 1500;
        private const int StatusIntervalBackgroundMs = 5000;

        private System.Windows.Forms.Timer _statusTimer;
        private System.Windows.Forms.Timer _trayRefreshTimer;
        private System.Windows.Forms.Timer _autoHealTimer;
        private System.Windows.Forms.Timer _trayHealTimer;
        private System.Windows.Forms.Timer _startupTrimTimer;
        private TrayManager _trayManager;

        private Icon _smallIcon;
        private Icon _bigIcon;
        private bool _lastCoreRunning = false;
        private readonly ApplicationContext _appContext;
        private bool _allowExit = false;
        private EventWaitHandle _showEvent;
        private RegisteredWaitHandle _showEventWaitHandle;
        private TaskbarTracker _taskbarTracker;
        private bool _taskbarEventHooked = false;
        private bool _powerEventsHooked = false;
        private int _resumeRecoveryInFlight = 0;
        private int _unexpectedExitHealInFlight = 0;
        private readonly Stopwatch _showDebounceSw = new Stopwatch();
        private int _trayRefreshMask = 0;
        private long _trayRefreshOriginTicks = 0;
        private int _trayHealCount = 0;
        private int _startupTrimCount = 0;
        private long _lastPreloadVersion = -1;
        private readonly object _coreCompatLock = new object();
        private bool _coreCompatWarningShown = false;
        private bool _coreCompatBalloonShown = false;
        private CoreCompatibilityResult _pendingCoreCompatResult = null;
        private readonly bool _startedMinimized;

        private const string SvgDashboard = @"<svg xmlns=""http://www.w3.org/2000/svg"" width=""1em"" height=""1em"" viewBox=""0 0 24 24""><path fill=""none"" stroke=""{COLOR}"" stroke-linecap=""round"" stroke-linejoin=""round"" stroke-width=""2"" d=""M2 5a2 2 0 0 1 2-2h6v18H4a2 2 0 0 1-2-2zm12-2h6a2 2 0 0 1 2 2v5h-8zm0 11h8v5a2 2 0 0 1-2 2h-6z""/></svg>";
        private const string SvgNodes = @"<svg xmlns=""http://www.w3.org/2000/svg"" width=""1em"" height=""1em"" viewBox=""0 0 36 36""><path fill=""{COLOR}"" d=""M10.5 34.29L2 29.39v-9.81l8.5-4.9l8.5 4.9v9.81ZM4 28.23L10.5 32l6.5-3.77v-7.49L10.5 17L4 20.74Z""/><path fill=""{COLOR}"" d=""m25.5 34.29l-8.5-4.9v-9.81l8.5-4.9l8.5 4.9v9.81ZM19 28.23L25.5 32l6.5-3.77v-7.49L25.5 17L19 20.74Z""/><path fill=""{COLOR}"" d=""m18 21.32l-8.5-4.9V6.61l8.5-4.9l8.5 4.9v9.81Zm-6.5-6.06L18 19l6.5-3.75V7.77L18 4l-6.5 3.77Z""/><path fill=""none"" d=""M0 0h36v36H0z""/></svg>";
        private const string SvgAdvanced = @"<svg xmlns=""http://www.w3.org/2000/svg"" width=""1em"" height=""1em"" viewBox=""0 0 24 24""><path fill=""none"" stroke=""{COLOR}"" stroke-linecap=""round"" stroke-linejoin=""round"" stroke-width=""2"" d=""M10.325 4.317c.426-1.756 2.924-1.756 3.35 0a1.724 1.724 0 0 0 2.573 1.066c1.543-.94 3.31.826 2.37 2.37a1.724 1.724 0 0 0 1.065 2.572c1.756.426 1.756 2.924 0 3.35a1.724 1.724 0 0 0-1.066 2.573c.94 1.543-.826 3.31-2.37 2.37a1.724 1.724 0 0 0-2.572 1.065c-.426 1.756-2.924 1.756-3.35 0a1.724 1.724 0 0 0-2.573-1.066c-1.543.94-3.31-.826-2.37-2.37a1.724 1.724 0 0 0-1.065-2.572c-1.756-.426-1.756-2.924 0-3.35a1.724 1.724 0 0 0 1.066-2.573c-.94-1.543.826-3.31 2.37-2.37c1 .608 2.296.07 2.572-1.065""/><path fill=""none"" stroke=""{COLOR}"" stroke-linecap=""round"" stroke-linejoin=""round"" stroke-width=""2"" d=""M9 12a3 3 0 1 0 6 0a3 3 0 0 0-6 0""/></svg>";
        private const string SvgWebUI = @"<svg xmlns=""http://www.w3.org/2000/svg"" width=""1em"" height=""1em"" viewBox=""0 0 24 24""><path fill=""none"" stroke=""{COLOR}"" stroke-linecap=""round"" stroke-linejoin=""round"" stroke-width=""2"" d=""M12 6H6a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-6m-7 1l9-9m-5 0h5v5""/></svg>";
        private const string SvgUpdate = @"<svg xmlns=""http://www.w3.org/2000/svg"" width=""1em"" height=""1em"" viewBox=""0 0 24 24""><path fill=""none"" stroke=""{COLOR}"" stroke-linecap=""round"" stroke-linejoin=""round"" stroke-width=""2"" d=""M20 11A8.1 8.1 0 0 0 4.5 9M4 5v4h4m-4 4a8.1 8.1 0 0 0 15.5 2m.5 4v-4h-4""/></svg>";

        public FormMain() : this(null, false)
        {
        }

        public FormMain(ApplicationContext appContext, bool startMinimized)
        {
            _appContext = appContext;
            _startedMinimized = startMinimized;
            this.Name = "dekisugiwinMainForm";
            DialogOwnerHelper.RegisterMainOwner(this);
            this.AutoScaleMode = AutoScaleMode.None;
            this.ClientSize = new Size(820, 366);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.ShowIcon = true;
            this.MaximizeBox = false;
            this.Text = "Dekisugiwin Control Panel";
            this.BackColor = Theme.ColorBg;
            this.Font = Theme.FontMain;

            try { GroupIconHelper.Init(ConfigManager.AppBaseDir); } catch { }

            LoadWindowIcons();
            InitializeLayout();
            InitializeTray();
            InitializeTimer();
            BindWindowEvents();
            InitializeLifecycleServices(startMinimized);

            UpdateStatusMetrics();
            StartCoreCompatibilityCheckAsync();
        }

        private Icon LoadSizedIcon(int w, int h)
        {
            w = Math.Max(16, w);
            h = Math.Max(16, h);

            string icoPath = Path.Combine(ConfigManager.AppBaseDir, "app_icon.ico");
            if (File.Exists(icoPath))
            {
                try { return new Icon(icoPath, w, h); } catch { }
            }

            try
            {
                string exePath = Application.ExecutablePath;
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    using (Icon assoc = Icon.ExtractAssociatedIcon(exePath))
                    {
                        if (assoc != null)
                        {
                            try { return new Icon(assoc, w, h); }
                            catch { return (Icon)assoc.Clone(); }
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private void LoadWindowIcons()
        {
            Size sm = SystemInformation.SmallIconSize;
            Size lg = SystemInformation.IconSize;

            _smallIcon = LoadSizedIcon(sm.Width, sm.Height);
            _bigIcon = LoadSizedIcon(lg.Width, lg.Height);

            if (_bigIcon == null && _smallIcon != null) _bigIcon = (Icon)_smallIcon.Clone();
            if (_smallIcon == null && _bigIcon != null) _smallIcon = (Icon)_bigIcon.Clone();

            ApplyWindowIcons();
        }

        private void ApplyWindowIcons()
        {
            try
            {
                if (_bigIcon != null)
                {
                    this.Icon = _bigIcon;
                }
                IntPtr smHnd = _smallIcon != null ? _smallIcon.Handle : (_bigIcon != null ? _bigIcon.Handle : IntPtr.Zero);
                IntPtr lgHnd = _bigIcon != null ? _bigIcon.Handle : smHnd;

                if (smHnd != IntPtr.Zero || lgHnd != IntPtr.Zero)
                {
                    try { this.SetPersistentWindowIcons(smHnd, lgHnd); } catch { }
                    if (this.IsHandleCreated && this.Handle != IntPtr.Zero)
                    {
                        Win32.SetWindowIcon(this.Handle, smHnd, lgHnd);
                    }
                }
            }
            catch { }
        }

        private void ApplyTitleBarTheme()
        {
            if (this.IsHandleCreated && this.Handle != IntPtr.Zero)
            {
                try
                {
                    int bgRef = ColorTranslator.ToWin32(Theme.ColorBg);
                    int textRef = ColorTranslator.ToWin32(Theme.ColorText);
                    int borderRef = ColorTranslator.ToWin32(Theme.ColorPanelBorder);
                    Win32.SetTitleBarColor(this.Handle, bgRef, textRef, borderRef);
                }
                catch { }
            }
        }

        private void InitializeLayout()
        {
            // 1. 左侧导航栏 (绝对定位 60x366，严禁使用 Dock 导致右侧被挤压/裁剪)
            _pnlSidebar = new CompositedPanel
            {
                Location = new Point(0, 0),
                Size = new Size(60, 366),
                BackColor = Color.FromArgb(238, 236, 230)
            };
            _pnlSidebar.Paint += (s, e) =>
            {
                using (Pen pen = new Pen(Theme.ColorPanelBorder, 1))
                {
                    e.Graphics.DrawLine(pen, _pnlSidebar.Width - 1, 0, _pnlSidebar.Width - 1, _pnlSidebar.Height);
                }
            };
            this.Controls.Add(_pnlSidebar);

            _btnNavDashboard = new NavRailButton
            {
                Location = new Point(6, 10),
                Size = new Size(48, 60),
                IconSvgTemplate = SvgDashboard,
                IconSize = 21,
                Title = "面板",
                SubTitle = "Panel",
                ActiveColor = Theme.ColorPrimary,
                NormalColor = Theme.ColorTextDisabled,
                ActiveBgColor = Theme.ColorStop,
                Active = true,
                IsActionOnly = false
            };
            _btnNavDashboard.Click += (s, e) => SwitchNav(0);
            _pnlSidebar.Controls.Add(_btnNavDashboard);

            _btnNavNodes = new NavRailButton
            {
                Location = new Point(6, 76),
                Size = new Size(48, 60),
                IconSvgTemplate = SvgNodes,
                IconSize = 21,
                Title = "节点",
                SubTitle = "Nodes",
                ActiveColor = Theme.ColorPrimary,
                NormalColor = Theme.ColorTextDisabled,
                ActiveBgColor = Theme.ColorStop,
                Active = false,
                IsActionOnly = false
            };
            _btnNavNodes.Click += (s, e) => SwitchNav(1);
            _pnlSidebar.Controls.Add(_btnNavNodes);

            _btnNavAdvanced = new NavRailButton
            {
                Location = new Point(6, 142),
                Size = new Size(48, 60),
                IconSvgTemplate = SvgAdvanced,
                IconSize = 21,
                Title = "高级",
                SubTitle = "Advanced",
                ActiveColor = Theme.ColorPrimary,
                NormalColor = Theme.ColorTextDisabled,
                ActiveBgColor = Theme.ColorStop,
                Active = false,
                IsActionOnly = false
            };
            _btnNavAdvanced.Click += (s, e) => SwitchNav(2);
            _pnlSidebar.Controls.Add(_btnNavAdvanced);

            _btnNavWebUi = new NavRailButton
            {
                Location = new Point(6, 230),
                Size = new Size(48, 60),
                IconSvgTemplate = SvgWebUI,
                IconSize = 21,
                Title = "网页",
                SubTitle = "WebUI",
                ActiveColor = Theme.ColorPrimary,
                NormalColor = Theme.ColorTextDisabled,
                ActiveBgColor = Theme.ColorStop,
                IsActionOnly = true
            };
            _btnNavWebUi.Click += (s, e) => OpenWebUi();
            _pnlSidebar.Controls.Add(_btnNavWebUi);

            _btnNavUpdate = new NavRailButton
            {
                Location = new Point(6, 296),
                Size = new Size(48, 60),
                IconSvgTemplate = SvgUpdate,
                IconSize = 21,
                Title = "更新",
                SubTitle = "Update",
                ActiveColor = Theme.ColorPrimary,
                NormalColor = Theme.ColorTextDisabled,
                ActiveBgColor = Theme.ColorStop,
                IsActionOnly = true
            };
            _btnNavUpdate.Click += (s, e) => CheckUpdate();
            _pnlSidebar.Controls.Add(_btnNavUpdate);

            // 2. 右侧主内容区：绝对坐标 (60, 0, 760, 366) 与左侧栏完全对齐不重叠
            _viewDashboard = new DashboardView
            {
                Location = new Point(60, 0),
                Size = new Size(760, 366),
                Visible = true
            };
            _viewDashboard.ServiceStateChanged += (s, e) =>
            {
                _viewNodes.ResetViews();
                UpdateStatusMetrics();
                if (_viewNodes.Visible || CoreLifecycleEngine.IsCoreRunning())
                {
                    _viewNodes.RefreshData();
                }
                if (_viewAdvanced != null && _viewAdvanced.Visible)
                {
                    _viewAdvanced.RefreshView();
                }
            };
            this.Controls.Add(_viewDashboard);

            _viewNodes = new NodesView
            {
                Location = new Point(60, 0),
                Size = new Size(760, 366),
                Visible = false
            };
            this.Controls.Add(_viewNodes);

            _viewAdvanced = new AdvancedView
            {
                Location = new Point(60, 0),
                Size = new Size(760, 366),
                Visible = false
            };
            _viewAdvanced.AdvancedApplied += (s, e) =>
            {
                try { ProxyPreloadHelper.ResetAllCache(); } catch { }
                _lastPreloadVersion = ProxyPreloadHelper.GetPreloadVersion();
                try { _viewDashboard.InvalidatePortCache(); } catch { }
                try { _viewDashboard.SyncAllSystemToggles(); } catch { }
                _viewNodes.ResetViews();
                UpdateStatusMetrics();
                if (CoreLifecycleEngine.IsCoreRunning())
                {
                    int port = CoreLifecycleEngine.GetConfiguredControllerPort();
                    string baseUrl = "http://127.0.0.1:" + (port > 0 ? port : 9090);
                    try { ProxyPreloadHelper.StartPreload(baseUrl); } catch { }
                }
            };
            this.Controls.Add(_viewAdvanced);
        }

        private void BindWindowEvents()
        {
            this.Load += (s, e) =>
            {
                ApplyTitleBarTheme();
                ApplyWindowIcons();
            };

            this.Move += (s, e) => { try { NodeBubbleToolTip.Instance.HideTip(); } catch { } };
            this.Deactivate += (s, e) => { try { NodeBubbleToolTip.Instance.HideTip(); } catch { } };
            this.SizeChanged += (s, e) =>
            {
                if (this.WindowState == FormWindowState.Minimized)
                {
                    try { NodeBubbleToolTip.Instance.HideTip(); } catch { }
                    try { GC.Collect(1, GCCollectionMode.Optimized); } catch { }
                }
                UpdateStatusTimerCadence();
            };
            this.VisibleChanged += (s, e) =>
            {
                if (!this.Visible)
                {
                    try { NodeBubbleToolTip.Instance.HideTip(); } catch { }
                }
                else
                {
                    ApplyTitleBarTheme();
                    ApplyWindowIcons();
                }
                UpdateStatusTimerCadence();
            };

            this.FormClosing += (s, e) =>
            {
                if (e.CloseReason == CloseReason.WindowsShutDown)
                {
                    _allowExit = true;
                    try { CoreLifecycleEngine.ShutdownCleanupFast(1500); } catch { }
                }
                if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    this.Hide();
                }
                if (!e.Cancel)
                {
                    if (_appContext != null)
                    {
                        try { _appContext.ExitThread(); } catch { }
                    }
                    Application.Exit();
                }
            };

            this.FormClosed += (s, e) =>
            {
                try { FloatingToastControl.CloseToast(); } catch { }
                try { NodeBubbleToolTip.CloseTip(); } catch { }
                try { ProxyNodeCard.StopHoverTimer(); } catch { }
            };
        }

        private void SwitchNav(int index)
        {
            try { NodeBubbleToolTip.Instance.HideTip(); } catch { }

            _btnNavDashboard.Active = (index == 0);
            _btnNavNodes.Active = (index == 1);
            if (_btnNavAdvanced != null) _btnNavAdvanced.Active = (index == 2);

            if (index == 0)
            {
                _viewNodes.Visible = false;
                if (_viewAdvanced != null) _viewAdvanced.Visible = false;
                _viewDashboard.Visible = true;
                _viewDashboard.BringToFront();
                _viewDashboard.PollLiveStateAsync();
            }
            else if (index == 1)
            {
                _viewDashboard.Visible = false;
                if (_viewAdvanced != null) _viewAdvanced.Visible = false;
                _viewNodes.Visible = true;
                _viewNodes.BringToFront();
                _viewNodes.RefreshData();
            }
            else
            {
                _viewDashboard.Visible = false;
                _viewNodes.Visible = false;
                if (_viewAdvanced != null)
                {
                    _viewAdvanced.Visible = true;
                    _viewAdvanced.BringToFront();
                    _viewAdvanced.RefreshView();
                }
            }
        }

        public void OpenWebUi()
        {
            try
            {
                string url = CoreLifecycleEngine.GetActiveWebUiUrl();
                if (string.IsNullOrEmpty(url))
                {
                    int port = CoreLifecycleEngine.GetConfiguredControllerPort();
                    url = string.Format("http://127.0.0.1:{0}/ui/", port > 0 ? port : 9090);
                }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                CenterMsgBox.Show(this, "打开控制面板网页失败：\nFailed to open WebUI:\n\n" + ex.Message, "网页错误 / WebUI Error", MsgBoxButtonsType.OK, MsgBoxIconType.Error);
            }
        }

        public void StartServiceFromTray()
        {
            _viewDashboard.StartService();
        }

        public void RestartServiceFromTray()
        {
            _viewDashboard.RestartService();
        }

        public void StopServiceFromTray()
        {
            _viewDashboard.StopService();
        }

        private bool _isCheckingUpdate = false;

        private void CheckUpdate()
        {
            if (_isCheckingUpdate) return;
            _isCheckingUpdate = true;
            _btnNavUpdate.Enabled = false;
            _btnNavUpdate.Title = "检查中";
            _btnNavUpdate.SubTitle = "Checking";
            _btnNavUpdate.Invalidate();
            _btnNavUpdate.Update();

            UpdateService.CheckForUpdatesAsync(this, result =>
            {
                try
                {
                    if (result.Success)
                    {
                        if (result.HasNewVersion && (!string.IsNullOrEmpty(result.DownloadUrl) || result.CanUsePanelUpdate))
                        {
                            UpdateInstallMode mode = UpdateService.ShowChangelogDialog(this, result);
                            if (mode == UpdateInstallMode.PanelOnly && result.CanUsePanelUpdate)
                            {
                                _btnNavUpdate.ShowRedDot = false;
                                UpdateService.InvokeAppSelfUpdate(this, result.PanelDownloadUrl, result.LatestVersion, result.PanelExpectedSha256, true);
                            }
                            else if (mode == UpdateInstallMode.FullBundle && !string.IsNullOrEmpty(result.DownloadUrl))
                            {
                                _btnNavUpdate.ShowRedDot = false;
                                UpdateService.InvokeAppSelfUpdate(this, result.DownloadUrl, result.LatestVersion, result.ExpectedSha256, false);
                            }
                            else if (mode == UpdateInstallMode.Cancel)
                            {
                                _btnNavUpdate.ShowRedDot = true;
                            }
                        }
                        else if (result.HasNewVersion)
                        {
                            string missingMsg;
                            if (result.TargetVariant == ReleaseArchVariant.Arm64)
                            {
                                missingMsg = string.Format("检测到新版本 ({0})，但暂未找到原生 ARM64 安装包 (*_arm64.zip)，请稍后查看发布页。\n\nNew version ({0}) is available, but no native ARM64 release package (*_arm64.zip) was found. Please check the release page later.", result.LatestVersion);
                            }
                            else if (result.PreferCompatible)
                            {
                                missingMsg = string.Format("检测到新版本 ({0})，但暂未找到兼容版 (无 AVX2 CPU) 安装包，请稍后查看发布页。\n\nNew version ({0}) is available, but no compatible (non-AVX2 CPU) release package was found. Please check the release page later.", result.LatestVersion);
                            }
                            else
                            {
                                missingMsg = string.Format("检测到新版本 ({0})，但暂未找到发布安装包资产，请稍后查看发布页。\n\nNew version ({0}) is available, but no standard release package asset was found. Please check the release page later.", result.LatestVersion);
                            }
                            CenterMsgBox.Show(this, missingMsg, "检查更新 / Check for Updates", MsgBoxButtonsType.OK, MsgBoxIconType.Warning);
                        }
                        else
                        {
                            _btnNavUpdate.ShowRedDot = false;
                            CenterMsgBox.Show(
                                this,
                                string.Format("当前已是最新版本 ({0})！\n\nYou are already running the latest version ({0})!", UpdateService.CurrentVersion),
                                "检查更新 / Check for Updates",
                                MsgBoxButtonsType.OK,
                                MsgBoxIconType.Information);
                        }
                    }
                    else
                    {
                        string apiUrl = UpdateService.GetUpdateApiUrl();
                        string msg;
                        if (result.HttpStatusCode == 404 || (!string.IsNullOrEmpty(result.ErrorMessage) && result.ErrorMessage.Contains("404")))
                        {
                            msg = "无法连接更新服务器或未找到发布版本 (404 Not Found)。\r\nUnable to connect to the update server or no release found (404 Not Found).\r\n\r\nRequest URL: " + apiUrl;
                        }
                        else if (result.HttpStatusCode == 403 || (!string.IsNullOrEmpty(result.ErrorMessage) && result.ErrorMessage.Contains("403")))
                        {
                            msg = "GitHub API 访问频率受限 (403 Forbidden)，请稍后再试。\r\nGitHub API rate limit exceeded (403 Forbidden). Please try again later.";
                        }
                        else
                        {
                            msg = "无法连接更新服务器，请检查网络连接或稍后再试。\r\nUnable to connect to the update server. Please check your network connection or try again later.\r\n\r\nDetails: " + result.ErrorMessage;
                        }
                        CenterMsgBox.Show(this, msg, "检查更新 / Check for Updates", MsgBoxButtonsType.OK, MsgBoxIconType.Warning);
                    }
                }
                finally
                {
                    _isCheckingUpdate = false;
                    _btnNavUpdate.Enabled = true;
                    _btnNavUpdate.Title = "更新";
                    _btnNavUpdate.SubTitle = "Update";
                    _btnNavUpdate.Invalidate();
                }
            });
        }

        private void InitializeTray()
        {
            _trayManager = new TrayManager(this);
        }

        private void InitializeTimer()
        {
            _statusTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            _statusTimer.Tick += (s, e) => UpdateStatusMetrics();
            _statusTimer.Start();
        }

        private void InitializeLifecycleServices(bool startMinimized)
        {
            try
            {
                EventWaitHandleSecurity evtSec = new EventWaitHandleSecurity();
                SecurityIdentifier worldSid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
                evtSec.AddAccessRule(new EventWaitHandleAccessRule(worldSid, EventWaitHandleRights.FullControl, AccessControlType.Allow));
                bool createdNew = false;
                try
                {
                    _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Global\dekisugiwinShowEvent", out createdNew, evtSec);
                }
                catch
                {
                    _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "dekisugiwinShowEvent", out createdNew, evtSec);
                }
            }
            catch { }

            try
            {
                _taskbarTracker = new TaskbarTracker();
                _taskbarTracker.Init();
            }
            catch { }

            _trayRefreshTimer = new System.Windows.Forms.Timer { Interval = 350 };
            _trayRefreshTimer.Tick += TrayRefreshTimer_Tick;

            if (!_taskbarEventHooked)
            {
                TaskbarTracker.RefreshRequested += OnTaskbarRefreshRequested;
                _taskbarEventHooked = true;
            }
            if (TaskbarTracker.TaskbarCreatedSignal)
            {
                TaskbarTracker.TaskbarCreatedSignal = false;
                ScheduleTrayRefreshSequence();
            }

            if (_showEvent != null)
            {
                try
                {
                    _showEventWaitHandle = ThreadPool.RegisterWaitForSingleObject(_showEvent, OnShowEventSignaled, null, -1, false);
                }
                catch { }
            }

            if (!_powerEventsHooked)
            {
                try
                {
                    Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
                    Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
                    _powerEventsHooked = true;
                }
                catch { }
            }

            _autoHealTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            _autoHealTimer.Tick += (s, e) =>
            {
                try { _autoHealTimer.Stop(); _autoHealTimer.Dispose(); _autoHealTimer = null; } catch { }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { CoreLifecycleEngine.RunStartupAutoHealCleanup(); } catch { }
                    try { CoreLifecycleEngine.GetAutoStartStatus(true); } catch { }
                    if (!this.IsDisposed && this.IsHandleCreated)
                    {
                        try
                        {
                            this.BeginInvoke((MethodInvoker)delegate
                            {
                                if (!this.IsDisposed)
                                {
                                    try { _viewDashboard.SyncAllSystemToggles(); } catch { }
                                }
                            });
                        }
                        catch { }
                    }
                });
            };
            _autoHealTimer.Start();

            _startupTrimTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            _startupTrimTimer.Tick += (s, e) =>
            {
                _startupTrimCount++;
                if (_startupTrimCount >= 2)
                {
                    try { _startupTrimTimer.Stop(); _startupTrimTimer.Dispose(); _startupTrimTimer = null; } catch { }
                }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Win32.TrimMemory(); } catch { }
                    if (!this.IsDisposed && this.IsHandleCreated)
                    {
                        try
                        {
                            this.BeginInvoke((MethodInvoker)delegate
                            {
                                if (!this.IsDisposed)
                                {
                                    try { UpdateStatusMetrics(); } catch { }
                                }
                            });
                        }
                        catch { }
                    }
                });
            };
            _startupTrimTimer.Start();

            if (startMinimized)
            {
                try
                {
                    this.WindowState = FormWindowState.Normal;
                    this.ShowInTaskbar = false;
                    IntPtr unused = this.Handle;
                    this.StartPosition = FormStartPosition.Manual;
                    this.Location = new Point(-32000, -32000);
                    this.Opacity = 0;
                    this.Show();
                    this.Refresh();
                    Application.DoEvents();
                    this.Hide();
                    this.Opacity = 1;
                    this.StartPosition = FormStartPosition.CenterScreen;
                    this.Visible = false;
                }
                catch { }

                _trayHealTimer = new System.Windows.Forms.Timer { Interval = 2500 };
                _trayHealTimer.Tick += (s, e) =>
                {
                    _trayHealCount++;
                    try
                    {
                        if (_trayManager != null) _trayManager.SyncTrayIconVisual(true);
                    }
                    catch { }
                    if (_trayHealCount >= 8)
                    {
                        try { _trayHealTimer.Stop(); _trayHealTimer.Dispose(); _trayHealTimer = null; } catch { }
                    }
                };
                _trayHealTimer.Start();
            }
            else
            {
                this.Opacity = 1;
                this.ShowInTaskbar = true;
                this.WindowState = FormWindowState.Normal;
            }
            UpdateStatusTimerCadence();
        }

        public static void ShowCoreIncompatibleDialog(IWin32Window owner, CoreCompatibilityResult compat)
        {
            FormMain mainOwner = (owner as FormMain) ?? (DialogOwnerHelper.ResolveOwnerForm(owner) as FormMain);
            if (mainOwner != null)
            {
                lock (mainOwner._coreCompatLock)
                {
                    mainOwner._coreCompatWarningShown = true;
                    mainOwner._pendingCoreCompatResult = null;
                }
            }
            string msg = CoreLifecycleEngine.BuildCoreIncompatibleDialogMessage(compat);
            DialogResult res = CenterMsgBox.Show(
                owner,
                msg,
                "CPU 不兼容 / Incompatible CPU",
                MsgBoxButtonsType.YesNo,
                MsgBoxIconType.Warning);

            if (res == DialogResult.Yes)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(UpdateService.ReleasesPageUrl) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    string pkgHint = "dekisugiwin-*-compatible.zip";
                    if (compat != null && string.Equals(compat.ReasonCode, "arm64_on_x64", StringComparison.OrdinalIgnoreCase))
                    {
                        pkgHint = "dekisugiwin-*.zip / dekisugiwin-*-compatible.zip";
                    }
                    else if (Win32.IsHostArm64())
                    {
                        pkgHint = "dekisugiwin-*_arm64.zip";
                    }
                    CenterMsgBox.Show(
                        owner,
                        "无法自动打开浏览器，请手动访问发布页下载对应版本（" + pkgHint + "）：\n" +
                        UpdateService.ReleasesPageUrl +
                        "\n\nFailed to open browser automatically:\n" + ex.Message,
                        "打开链接失败 / Open URL Failed",
                        MsgBoxButtonsType.OK,
                        MsgBoxIconType.Information);
                }
            }
        }

        private void StartCoreCompatibilityCheckAsync()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    CoreCompatibilityResult compat = CoreLifecycleEngine.CheckCoreCpuCompatibility(false);
                    if (compat == null || compat.IsCompatible) return;

                    AppLogger.Error(
                        "StartupCoreCompatCheck",
                        "Reason=" + compat.ReasonCode + " Arch=" + compat.CoreGoAmd64 + " Detail=" + compat.DetailMessage);

                    lock (_coreCompatLock)
                    {
                        if (_coreCompatWarningShown) return;
                        _pendingCoreCompatResult = compat;
                    }

                    if (this.IsDisposed) return;
                    if (this.IsHandleCreated)
                    {
                        try
                        {
                            this.BeginInvoke((MethodInvoker)delegate
                            {
                                TryPresentPendingCoreCompatibilityWarning(false);
                            });
                        }
                        catch { }
                    }
                }
                catch { }
            });
        }

        private void TryPresentPendingCoreCompatibilityWarning(bool fromForegroundShow)
        {
            if (this.IsDisposed) return;

            bool isForegroundReady = this.Visible &&
                                     this.WindowState != FormWindowState.Minimized &&
                                     this.Location.X > -1000 &&
                                     this.Location.Y > -1000;

            if (!isForegroundReady && !fromForegroundShow)
            {
                bool showBalloon = false;
                lock (_coreCompatLock)
                {
                    if (_startedMinimized && !_coreCompatWarningShown && !_coreCompatBalloonShown && _pendingCoreCompatResult != null)
                    {
                        _coreCompatBalloonShown = true;
                        showBalloon = true;
                    }
                }
                if (showBalloon && _trayManager != null)
                {
                    _trayManager.ShowWarningBalloon(
                        "CPU 不支持标准版内核 / Incompatible CPU",
                        "当前 CPU 不支持标准版 (GOAMD64=v3 / AVX2)，请下载兼容版 (compatible.zip)。点击此处查看详情。",
                        8000);
                }
                return;
            }

            CoreCompatibilityResult pending = null;
            lock (_coreCompatLock)
            {
                if (_coreCompatWarningShown || _pendingCoreCompatResult == null) return;
                pending = _pendingCoreCompatResult;
                _pendingCoreCompatResult = null;
                _coreCompatWarningShown = true;
            }

            if (pending != null)
            {
                this.BeginInvoke((MethodInvoker)delegate
                {
                    if (!this.IsDisposed && this.Visible)
                    {
                        ShowCoreIncompatibleDialog(this, pending);
                    }
                });
            }
        }

        private bool IsForegroundActive()
        {
            return this.Visible &&
                   this.WindowState != FormWindowState.Minimized &&
                   this.Location.X > -1000 &&
                   this.Location.Y > -1000;
        }

        private void UpdateStatusTimerCadence()
        {
            if (_statusTimer == null) return;
            int targetInterval = IsForegroundActive() ? StatusIntervalForegroundMs : StatusIntervalBackgroundMs;
            if (_statusTimer.Interval != targetInterval)
            {
                _statusTimer.Interval = targetInterval;
            }
        }

        private void OnShowEventSignaled(object state, bool timedOut)
        {
            if (timedOut || this.IsDisposed || !this.IsHandleCreated) return;
            try
            {
                this.BeginInvoke((MethodInvoker)delegate
                {
                    if (!this.IsDisposed) ShowForegroundForm(true);
                });
            }
            catch { }
        }

        private void ScheduleTrayRefreshSequence()
        {
            TaskbarTracker.TaskbarCreatedSignal = false;
            long evtTicks = Interlocked.Read(ref TaskbarTracker.LastEventUtcTicks);
            _trayRefreshOriginTicks = evtTicks > 0 ? evtTicks : DateTime.UtcNow.Ticks;
            _trayRefreshMask = 7;
            if (_trayRefreshTimer != null && !_trayRefreshTimer.Enabled)
            {
                _trayRefreshTimer.Start();
            }
        }

        private void OnTaskbarRefreshRequested(object sender, EventArgs e)
        {
            if (this.IsDisposed) return;
            if (this.IsHandleCreated && this.InvokeRequired)
            {
                try
                {
                    this.BeginInvoke((MethodInvoker)delegate
                    {
                        if (!this.IsDisposed) ScheduleTrayRefreshSequence();
                    });
                }
                catch { }
            }
            else if (this.IsHandleCreated)
            {
                ScheduleTrayRefreshSequence();
            }
        }

        private void TrayRefreshTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                if (TaskbarTracker.TaskbarCreatedSignal)
                {
                    ScheduleTrayRefreshSequence();
                }

                if (_trayRefreshMask > 0)
                {
                    double elapsedMs = (DateTime.UtcNow.Ticks - _trayRefreshOriginTicks) / 10000.0;
                    if ((_trayRefreshMask & 1) != 0 && elapsedMs >= 350)
                    {
                        _trayRefreshMask &= ~1;
                        if (_trayManager != null) _trayManager.SyncTrayIconVisual(true);
                        ApplyWindowIcons();
                    }
                    else if ((_trayRefreshMask & 2) != 0 && elapsedMs >= 1200)
                    {
                        _trayRefreshMask &= ~2;
                        if (_trayManager != null) _trayManager.SyncTrayIconVisual(true);
                        ApplyWindowIcons();
                    }
                    else if ((_trayRefreshMask & 4) != 0 && elapsedMs >= 2800)
                    {
                        _trayRefreshMask &= ~4;
                        if (_trayManager != null) _trayManager.SyncTrayIconVisual(false);
                        ApplyWindowIcons();
                    }
                }

                if (_trayRefreshMask == 0 && _trayRefreshTimer != null)
                {
                    _trayRefreshTimer.Stop();
                }
            }
            catch { }
        }

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e == null || e.Mode != Microsoft.Win32.PowerModes.Resume || this.IsDisposed) return;
            if (Interlocked.CompareExchange(ref _resumeRecoveryInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    Thread.Sleep(1500);
                    CoreLifecycleEngine.RecoverAfterSystemResume();
                    if (!this.IsDisposed && this.IsHandleCreated)
                    {
                        try
                        {
                            this.BeginInvoke((MethodInvoker)delegate
                            {
                                if (!this.IsDisposed)
                                {
                                    TaskbarTracker.SignalRefresh();
                                    UpdateStatusMetrics();
                                }
                            });
                        }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("OnPowerModeChanged", ex);
                }
                finally
                {
                    _resumeRecoveryInFlight = 0;
                }
            });
        }

        private void OnSessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs e)
        {
            _allowExit = true;
            try { CoreLifecycleEngine.ShutdownCleanupFast(1500); } catch { }
        }

        public void ShowForegroundForm(bool force)
        {
            if (!force && _showDebounceSw.IsRunning && _showDebounceSw.ElapsedMilliseconds < 300)
            {
                return;
            }
            _showDebounceSw.Restart();

            try { _viewDashboard.SyncAllSystemToggles(); } catch { }
            if (_viewNodes != null && _viewNodes.Visible && CoreLifecycleEngine.IsCoreRunning())
            {
                try { _viewNodes.RefreshData(); } catch { }
            }
            if (_viewAdvanced != null && _viewAdvanced.Visible)
            {
                try { _viewAdvanced.RefreshView(); } catch { }
            }
            if (!this.ShowInTaskbar)
            {
                this.ShowInTaskbar = true;
            }
            ApplyWindowIcons();

            if (CoreLifecycleEngine.IsCoreRunning() &&
                (string.IsNullOrEmpty(ProxyPreloadHelper.CachedProxiesJson) || !ProxyPreloadHelper.ProvidersFetchCompleted))
            {
                int port = CoreLifecycleEngine.GetConfiguredControllerPort();
                string baseUrl = "http://127.0.0.1:" + (port > 0 ? port : 9090);
                try { ProxyPreloadHelper.StartPreload(baseUrl); } catch { }
            }

            if (this.WindowState == FormWindowState.Minimized)
            {
                this.WindowState = FormWindowState.Normal;
            }
            if (this.ClientSize.Width != 820 || this.ClientSize.Height != 366)
            {
                this.ClientSize = new Size(820, 366);
            }
            if (this.Location.X < -1000 || this.Location.Y < -1000)
            {
                this.StartPosition = FormStartPosition.CenterScreen;
                Rectangle screen = Screen.PrimaryScreen.WorkingArea;
                this.Location = new Point(
                    screen.X + (screen.Width - this.Width) / 2,
                    screen.Y + (screen.Height - this.Height) / 2
                );
            }
            if (!this.Visible)
            {
                this.Visible = true;
            }

            ApplyTitleBarTheme();
            try { Win32.ShowWindow(this.Handle, 9); } catch { }
            this.Refresh();
            try { Win32.ForceForegroundWindow(this.Handle); } catch { }
            this.BringToFront();
            this.Activate();
            this.Focus();
            UpdateStatusTimerCadence();
            UpdateStatusMetrics();
            TryPresentPendingCoreCompatibilityWarning(true);
        }

        public void StopCoreSilentForExit()
        {
            try { _viewDashboard.StopServiceSilent(); } catch { }
        }

        public void AllowAndExitApplication()
        {
            _allowExit = true;
            try
            {
                if (_trayManager != null) _trayManager.Dispose();
            }
            catch { }
            try { this.Close(); } catch { }
            if (_appContext != null)
            {
                try { _appContext.ExitThread(); } catch { }
            }
            Application.Exit();
        }

        private void UpdateStatusMetrics()
        {
            bool running = CoreLifecycleEngine.IsCoreRunning();
            if (running && !_lastCoreRunning)
            {
                int port = CoreLifecycleEngine.GetConfiguredControllerPort();
                string baseUrl = "http://127.0.0.1:" + (port > 0 ? port : 9090);
                try { ProxyPreloadHelper.StartPreload(baseUrl); } catch { }
            }
            else if (!running && _lastCoreRunning)
            {
                try { ProxyPreloadHelper.ResetAllCache(); } catch { }
                _lastPreloadVersion = ProxyPreloadHelper.GetPreloadVersion();

                bool unexpected = CoreLifecycleEngine.IsCoreExitUnexpected(
                    true,
                    false,
                    _viewDashboard != null && _viewDashboard.IsActionProcessing,
                    _allowExit,
                    CoreLifecycleEngine.WasRecentIntentionalStop(6000));
                if (unexpected && Interlocked.CompareExchange(ref _unexpectedExitHealInFlight, 1, 0) == 0)
                {
                    bool coreFileExists = false;
                    try { coreFileExists = File.Exists(CoreLifecycleEngine.ClashPath); } catch { }
                    AppLogger.Error("CoreUnexpectedExit", coreFileExists ? "Core process exited unexpectedly; healing system proxy." : "Core binary missing after exit; healing system proxy.");
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            CoreLifecycleEngine.HealOrphanSystemProxy();
                            CoreLifecycleEngine.FlushDns();
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Error("CoreUnexpectedExit.Heal", ex);
                        }
                        finally
                        {
                            _unexpectedExitHealInFlight = 0;
                        }
                    });
                    if (_trayManager != null)
                    {
                        string warnMsg = coreFileExists
                            ? "代理核心意外退出，已自动清理系统代理防止断网，请查看 logs 目录排查原因。\nCore exited unexpectedly; system proxy cleaned up."
                            : "核心文件已丢失（可能被安全软件隔离）并已自动清理系统代理，请检查杀软隔离区。\nCore binary missing (possibly quarantined); system proxy cleaned up.";
                        _trayManager.ShowWarningBalloon("代理核心异常停止 / Core Stopped Unexpectedly", warnMsg, 8000);
                    }
                }
            }
            _lastCoreRunning = running;

            if (running)
            {
                long curPreloadVer = ProxyPreloadHelper.GetPreloadVersion();
                if (curPreloadVer != _lastPreloadVersion)
                {
                    _lastPreloadVersion = curPreloadVer;
                    if (_viewNodes != null && (_viewNodes.Visible || _viewNodes.HasRenderedAny))
                    {
                        try { _viewNodes.SyncFromPreloadCache(); } catch { }
                    }
                }
            }

            if (IsForegroundActive())
            {
                _viewDashboard.UpdateCoreStatusUI();
                if (_viewDashboard.Visible)
                {
                    _viewDashboard.PollLiveStateAsync();
                }
            }
            if (_trayManager != null)
            {
                _trayManager.UpdateStatus(running);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyTitleBarTheme();
            ApplyWindowIcons();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_taskbarEventHooked)
                {
                    try { TaskbarTracker.RefreshRequested -= OnTaskbarRefreshRequested; } catch { }
                    _taskbarEventHooked = false;
                }
                if (_powerEventsHooked)
                {
                    try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
                    try { Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding; } catch { }
                    _powerEventsHooked = false;
                }
                if (_showEventWaitHandle != null)
                {
                    try { _showEventWaitHandle.Unregister(null); } catch { }
                    _showEventWaitHandle = null;
                }
                if (_statusTimer != null) { try { _statusTimer.Stop(); _statusTimer.Dispose(); } catch { } }
                if (_trayRefreshTimer != null) { try { _trayRefreshTimer.Stop(); _trayRefreshTimer.Dispose(); } catch { } }
                if (_autoHealTimer != null) { try { _autoHealTimer.Stop(); _autoHealTimer.Dispose(); } catch { } }
                if (_trayHealTimer != null) { try { _trayHealTimer.Stop(); _trayHealTimer.Dispose(); } catch { } }
                if (_startupTrimTimer != null) { try { _startupTrimTimer.Stop(); _startupTrimTimer.Dispose(); } catch { } }
                if (_showEvent != null) { try { _showEvent.Dispose(); } catch { } }
                if (_taskbarTracker != null) { try { _taskbarTracker.Cleanup(); } catch { } }
                if (_trayManager != null) { try { _trayManager.Dispose(); } catch { } }
                if (_smallIcon != null) { try { _smallIcon.Dispose(); } catch { } }
                if (_bigIcon != null) { try { _bigIcon.Dispose(); } catch { } }
            }
            base.Dispose(disposing);
        }
    }
}
