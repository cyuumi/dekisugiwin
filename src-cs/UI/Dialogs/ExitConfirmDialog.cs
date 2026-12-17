using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.UI.Dialogs
{
    public enum ExitConfirmAction
    {
        StopAndExit,
        KeepRunning,
        Cancel
    }

    public static class ExitConfirmDialog
    {
        public static ExitConfirmAction Show(IWin32Window owner = null)
        {
            Color cBg = Theme.ColorBg;
            Color cBorder = Theme.ColorPanelBorder;
            Color cStop = Theme.ColorStop;
            Color cStopHover = Theme.ColorStopHover;
            Color cKeep = Theme.ColorRestart;
            Color cKeepHover = Theme.ColorRestartHover;
            Color cStart = Theme.ColorStart;
            Color cStartHover = Theme.ColorStartHover;
            Color cText = Theme.ColorText;
            Color cSub = ColorTranslator.FromHtml("#7A828A");

            ExitConfirmAction result = ExitConfirmAction.Cancel;

            using (Form dlg = new Form())
            using (Font fontBase = DpiFont.Get("Segoe UI", 9f))
            using (Font fontTitle = DpiFont.Get("Segoe UI", 10f, FontStyle.Bold))
            using (Font fontDesc = DpiFont.Get("Segoe UI", 8.75f, FontStyle.Regular))
            using (Font fontBtn = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Bold))
            using (Font fontIconGlyph = DpiFont.Get("Segoe UI Symbol", 17f, FontStyle.Bold))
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
                dlg.Text = "退出确认 / Exit Confirmation";
                dlg.Font = fontBase;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.TopMost = false;
                dlg.ClientSize = new Size(460, 174);
                dlg.BackColor = cBg;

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

                Panel pnlContent = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = 118,
                    BackColor = cBg
                };
                dlg.Controls.Add(pnlContent);

                PictureBox pbIcon = new PictureBox
                {
                    Location = new Point(22, 24),
                    Size = new Size(46, 46),
                    BackColor = Color.Transparent
                };
                pbIcon.Paint += (s, e) =>
                {
                    Graphics gfx = e.Graphics;
                    gfx.SmoothingMode = SmoothingMode.AntiAlias;
                    gfx.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                    using (SolidBrush brush = new SolidBrush(ColorTranslator.FromHtml("#FBF2E9")))
                    using (Pen pen = new Pen(ColorTranslator.FromHtml("#ECD8C5"), 1.2f))
                    {
                        gfx.FillEllipse(brush, 2, 2, 42, 42);
                        gfx.DrawEllipse(pen, 2, 2, 42, 42);
                    }

                    Rectangle rectIcon = new Rectangle(0, -2, 46, 46);
                    TextRenderer.DrawText(
                        gfx,
                        "\u23FB",
                        fontIconGlyph,
                        rectIcon,
                        cKeep,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                };
                pnlContent.Controls.Add(pbIcon);

                Label lblTitle = new Label
                {
                    Location = new Point(82, 22),
                    Size = new Size(360, 22),
                    Font = fontTitle,
                    ForeColor = cText,
                    Text = "代理核心正在运行 / Proxy Core is Active"
                };
                pnlContent.Controls.Add(lblTitle);

                Label lblDesc = new Label
                {
                    Location = new Point(82, 48),
                    Size = new Size(360, 62),
                    Font = fontDesc,
                    ForeColor = cSub,
                    Text = "退出前是否停止代理服务，还是保持其在后台继续运行？\r\nStop the proxy service before exiting, or keep it running?"
                };
                pnlContent.Controls.Add(lblDesc);

                Panel bottomPanel = new Panel
                {
                    Dock = DockStyle.Bottom,
                    Height = 56,
                    BackColor = cBg
                };
                Panel bottomBorder = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = 1,
                    BackColor = cBorder
                };
                bottomPanel.Controls.Add(bottomBorder);
                dlg.Controls.Add(bottomPanel);

                CrispyButton btnStop = new CrispyButton
                {
                    Location = new Point(26, 9),
                    Size = new Size(134, 38),
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    CustomTextOffsetY = -1,
                    NormalColor = cStop,
                    HoverColor = cStopHover,
                    ForeColor = Color.White,
                    Font = fontBtn,
                    Text = "\u23F9 停止退出\nStop & Exit"
                };
                btnStop.Click += (s, e) =>
                {
                    result = ExitConfirmAction.StopAndExit;
                    dlg.Close();
                };
                bottomPanel.Controls.Add(btnStop);

                CrispyButton btnKeep = new CrispyButton
                {
                    Location = new Point(168, 9),
                    Size = new Size(136, 38),
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    CustomTextOffsetY = -1,
                    NormalColor = cStart,
                    HoverColor = cStartHover,
                    ForeColor = Color.White,
                    Font = fontBtn,
                    Text = "\u25B6 保持运行\nKeep Running"
                };
                btnKeep.Click += (s, e) =>
                {
                    result = ExitConfirmAction.KeepRunning;
                    dlg.Close();
                };
                bottomPanel.Controls.Add(btnKeep);

                CrispyButton btnCancel = new CrispyButton
                {
                    Location = new Point(312, 9),
                    Size = new Size(122, 38),
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    CustomTextOffsetY = -1,
                    NormalColor = cKeep,
                    HoverColor = cKeepHover,
                    ForeColor = Color.White,
                    Font = fontBtn,
                    Text = "\u274E 取消\nCancel"
                };
                btnCancel.Click += (s, e) =>
                {
                    result = ExitConfirmAction.Cancel;
                    dlg.Close();
                };
                bottomPanel.Controls.Add(btnCancel);

                dlg.CancelButton = btnCancel;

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

            return result;
        }
    }
}
