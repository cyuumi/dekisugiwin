using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.Core;
using dekisugiwin.UI.Dialogs;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.UI
{
    public class TrayManager : IDisposable
    {
        private FormMain _mainForm;
        private NotifyIcon _notifyIcon;
        private CompactContextMenuStrip _contextMenu;
        private StatusMenuItem _menuStatus;
        private ToolStripItem _menuPanel;
        private ToolStripItem _menuWebUi;
        private ToolStripItem _menuStart;
        private ToolStripItem _menuRestart;
        private ToolStripItem _menuStop;
        private ToolStripItem _menuExit;
        private string _savedNotifyText = "Dekisugiwin Control Panel";

        public TrayManager(FormMain form)
        {
            _mainForm = form;
            InitializeTray();
        }

        private void InitializeTray()
        {
            _contextMenu = new CompactContextMenuStrip();
            _contextMenu.ShowImageMargin = false;
            _contextMenu.ShowCheckMargin = false;
            _contextMenu.Padding = new Padding(0);

            _menuStatus = new StatusMenuItem("\u2B24  Stopped");
            _menuStatus.Tag = "Status";
            _menuStatus.Padding = new Padding(12, 4, 12, 4);
            _menuStatus.Margin = new Padding(0);
            _menuStatus.Font = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Bold);
            _menuStatus.ForeColor = Theme.ColorStop;
            _contextMenu.Items.Add(_menuStatus);

            _contextMenu.Items.Add("-");
            _menuPanel = _contextMenu.Items.Add("Panel");
            _menuWebUi = _contextMenu.Items.Add("WebUI");
            _contextMenu.Items.Add("-");
            _menuStart = _contextMenu.Items.Add("Start");
            _menuRestart = _contextMenu.Items.Add("Restart");
            _menuStop = _contextMenu.Items.Add("Stop");
            _contextMenu.Items.Add("-");
            _menuExit = _contextMenu.Items.Add("Exit");

            Font menuFontNormal = DpiFont.Get("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            foreach (ToolStripItem item in _contextMenu.Items)
            {
                ToolStripMenuItem mi = item as ToolStripMenuItem;
                if (mi != null)
                {
                    if (mi != _menuStatus) mi.Font = menuFontNormal;
                    mi.Padding = new Padding(12, 4, 12, 4);
                    mi.Margin = new Padding(0);
                    mi.AutoSize = true;
                }
            }

            _menuPanel.Click += (s, e) => ShowMainForm();
            _menuWebUi.Click += (s, e) => _mainForm.OpenWebUi();
            _menuStart.Click += (s, e) =>
            {
                if (BlockFilter.Instance.Block) return;
                if (!CoreLifecycleEngine.IsCoreRunning()) _mainForm.StartServiceFromTray();
            };
            _menuRestart.Click += (s, e) =>
            {
                if (BlockFilter.Instance.Block) return;
                _mainForm.RestartServiceFromTray();
            };
            _menuStop.Click += (s, e) =>
            {
                if (BlockFilter.Instance.Block) return;
                if (CoreLifecycleEngine.IsCoreRunning()) _mainForm.StopServiceFromTray();
            };
            _menuExit.Click += (s, e) =>
            {
                bool coreRunning = CoreLifecycleEngine.IsCoreRunning();
                if (coreRunning)
                {
                    Form owner = (_mainForm != null && !_mainForm.IsDisposed && _mainForm.Visible && _mainForm.WindowState != FormWindowState.Minimized)
                        ? _mainForm
                        : null;
                    ExitConfirmAction action = ExitConfirmDialog.Show(owner);
                    if (action == ExitConfirmAction.Cancel)
                    {
                        return;
                    }
                    if (action == ExitConfirmAction.StopAndExit)
                    {
                        _mainForm.StopCoreSilentForExit();
                    }
                }
                else
                {
                    try { CoreLifecycleEngine.SetSystemProxy(false); } catch { }
                }

                if (_notifyIcon != null) _notifyIcon.Visible = false;
                if (_mainForm != null)
                {
                    _mainForm.AllowAndExitApplication();
                }
                else
                {
                    Application.Exit();
                }
            };

            _contextMenu.Opening += (s, e) =>
            {
                if (_notifyIcon != null)
                {
                    _savedNotifyText = _notifyIcon.Text;
                    _notifyIcon.Text = "";
                }
                UpdateStatus(CoreLifecycleEngine.IsCoreRunning());
            };
            _contextMenu.Closed += (s, e) =>
            {
                if (_notifyIcon != null)
                {
                    _notifyIcon.Text = string.IsNullOrEmpty(_savedNotifyText) ? "Dekisugiwin Control Panel" : _savedNotifyText;
                }
            };

            _notifyIcon = new NotifyIcon
            {
                Text = "Dekisugiwin Control Panel",
                ContextMenuStrip = _contextMenu,
                Visible = true
            };

            Icon trayIcon = LoadSmallAppIcon();
            if (trayIcon != null)
            {
                _notifyIcon.Icon = trayIcon;
            }

            _notifyIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) ShowMainForm();
            };
            _notifyIcon.DoubleClick += (s, e) => ShowMainForm();
            _notifyIcon.BalloonTipClicked += (s, e) => ShowMainForm();
            UpdateStatus(CoreLifecycleEngine.IsCoreRunning());
        }

        public void ShowWarningBalloon(string title, string text, int timeoutMs = 8000)
        {
            if (_notifyIcon == null) return;
            try
            {
                _notifyIcon.ShowBalloonTip(timeoutMs, title ?? "Dekisugiwin", text ?? "", ToolTipIcon.Warning);
            }
            catch { }
        }

        public void SyncTrayIconVisual(bool recreate)
        {
            if (_notifyIcon == null) return;
            try
            {
                Icon oldIcon = _notifyIcon.Icon;
                Icon fresh = LoadSmallAppIcon();
                if (recreate)
                {
                    _notifyIcon.Visible = false;
                    if (fresh != null) _notifyIcon.Icon = fresh;
                    _notifyIcon.Visible = true;
                }
                else
                {
                    if (fresh != null) _notifyIcon.Icon = fresh;
                    if (!_notifyIcon.Visible) _notifyIcon.Visible = true;
                }
                if (oldIcon != null && fresh != null && !ReferenceEquals(oldIcon, fresh))
                {
                    try { oldIcon.Dispose(); } catch { }
                }
            }
            catch { }
        }

        public static Icon LoadSmallAppIcon()
        {
            Size smSize = SystemInformation.SmallIconSize;
            int w = Math.Max(16, smSize.Width);
            int h = Math.Max(16, smSize.Height);
            string icoPath = Path.Combine(ConfigManager.AppBaseDir, "app_icon.ico");
            if (File.Exists(icoPath))
            {
                try { return new Icon(icoPath, w, h); } catch {}
            }
            try
            {
                using (Icon assoc = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                {
                    if (assoc != null) return new Icon(assoc, w, h);
                }
            }
            catch {}
            return SystemIcons.Application;
        }

        private void ShowMainForm()
        {
            if (_mainForm != null && !_mainForm.IsDisposed)
            {
                _mainForm.ShowForegroundForm(false);
            }
        }

        public void UpdateStatus(bool running)
        {
            if (running)
            {
                _menuStatus.Text = "\u2B24  Running";
                _menuStatus.ForeColor = Theme.ColorStart;
                _menuStart.Visible = false;
                _menuRestart.Visible = true;
                _menuStop.Visible = true;
            }
            else
            {
                _menuStatus.Text = "\u2B24  Stopped";
                _menuStatus.ForeColor = Theme.ColorStop;
                _menuStart.Visible = true;
                _menuRestart.Visible = false;
                _menuStop.Visible = false;
            }
        }

        public void Dispose()
        {
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
                _notifyIcon = null;
            }
            if (_contextMenu != null)
            {
                _contextMenu.Dispose();
                _contextMenu = null;
            }
        }
    }
}
