using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.UI.Dialogs
{
    public enum MsgBoxButtonsType
    {
        OK,
        YesNo,
        OKCancel
    }

    public enum MsgBoxIconType
    {
        Information,
        Warning,
        Error,
        Question
    }

    public static class CenterMsgBox
    {
        public static DialogResult Show(
            IWin32Window owner,
            string message,
            string title = "Notice",
            MsgBoxButtonsType buttons = MsgBoxButtonsType.OK,
            MsgBoxIconType iconType = MsgBoxIconType.Information)
        {
            Color cBg = Theme.ColorBg;
            Color cBorder = Theme.ColorPanelBorder;
            Color cStop = Theme.ColorStop;
            Color cStopHover = Theme.ColorStopHover;
            Color cRestart = Theme.ColorRestart;
            Color cRestartHover = Theme.ColorRestartHover;
            Color cText = Theme.ColorText;

            using (Form dlg = new Form())
            using (Font fontYahei = DpiFont.Get("Microsoft YaHei UI", 9f))
            using (Font fontMsg = DpiFont.Get("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
            using (Font fontBtn = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Bold))
            {
                dlg.AutoScaleMode = AutoScaleMode.None;
                dlg.Text = title;
                Form ownerForm = owner as Form;
                if (ownerForm != null && ownerForm.Icon != null)
                {
                    dlg.Icon = ownerForm.Icon;
                }
                dlg.Font = fontYahei;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.BackColor = cBg;
                dlg.TopMost = false;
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

                int dlgWidth = 430;
                int maxTextW = 325;
                int textH = 38;
                try
                {
                    Size measureSize = TextRenderer.MeasureText(
                        message ?? "",
                        fontMsg,
                        new Size(maxTextW, 1000),
                        TextFormatFlags.WordBreak);
                    textH = Math.Max(24, measureSize.Height + 6);
                }
                catch { }

                int contentH = Math.Max(112, textH + 48);
                int dlgHeight = contentH + 56;
                dlg.ClientSize = new Size(dlgWidth, dlgHeight);
                int centerY = contentH / 2;

                PictureBox pic = new PictureBox
                {
                    Size = new Size(44, 44),
                    Location = new Point(24, centerY - 22),
                    BackColor = Color.Transparent
                };
                pic.Paint += (s, e) =>
                {
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                    string badgeBgHex = "#EBF3EE";
                    string badgeBorderHex = "#D2E4D8";
                    Color iconColor = ColorTranslator.FromHtml("#348A5D");

                    switch (iconType)
                    {
                        case MsgBoxIconType.Error:
                            badgeBgHex = "#F8EBEB";
                            badgeBorderHex = "#E5D0D0";
                            iconColor = ColorTranslator.FromHtml("#A33D4F");
                            break;
                        case MsgBoxIconType.Warning:
                            badgeBgHex = "#FBF2E9";
                            badgeBorderHex = "#ECD8C5";
                            iconColor = ColorTranslator.FromHtml("#B87B3B");
                            break;
                        case MsgBoxIconType.Question:
                            badgeBgHex = "#EEF2F6";
                            badgeBorderHex = "#D5DFE8";
                            iconColor = ColorTranslator.FromHtml("#465463");
                            break;
                    }

                    using (SolidBrush bBg = new SolidBrush(ColorTranslator.FromHtml(badgeBgHex)))
                    using (Pen pBorder = new Pen(ColorTranslator.FromHtml(badgeBorderHex), 1.2f))
                    {
                        g.FillEllipse(bBg, 2, 2, 40, 40);
                        g.DrawEllipse(pBorder, 2, 2, 40, 40);
                    }

                    float cx = 22.0f;
                    switch (iconType)
                    {
                        case MsgBoxIconType.Warning:
                            using (Pen pTri = new Pen(iconColor, 2.0f) { LineJoin = LineJoin.Round })
                            using (GraphicsPath pathTri = new GraphicsPath())
                            using (Pen pLine = new Pen(iconColor, 2.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            using (SolidBrush bDot = new SolidBrush(iconColor))
                            {
                                pathTri.AddLine(cx, 11.5f, cx - 10.5f, 30.0f);
                                pathTri.AddLine(cx - 10.5f, 30.0f, cx + 10.5f, 30.0f);
                                pathTri.CloseFigure();
                                g.DrawPath(pTri, pathTri);
                                g.DrawLine(pLine, cx, 17.5f, cx, 23.0f);
                                g.FillEllipse(bDot, cx - 1.15f, 26.0f, 2.3f, 2.3f);
                            }
                            break;

                        case MsgBoxIconType.Error:
                            using (Pen pCross = new Pen(iconColor, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            {
                                g.DrawLine(pCross, 16.0f, 16.0f, 28.0f, 28.0f);
                                g.DrawLine(pCross, 28.0f, 16.0f, 16.0f, 28.0f);
                            }
                            break;

                        case MsgBoxIconType.Question:
                            using (Pen pQ = new Pen(iconColor, 2.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            using (GraphicsPath pathQ = new GraphicsPath())
                            using (SolidBrush bDot = new SolidBrush(iconColor))
                            {
                                pathQ.AddArc(16.5f, 12.0f, 11.0f, 10.0f, 180, 180);
                                pathQ.AddLine(27.5f, 17.0f, 22.0f, 20.5f);
                                pathQ.AddLine(22.0f, 20.5f, 22.0f, 23.0f);
                                g.DrawPath(pQ, pathQ);
                                g.FillEllipse(bDot, cx - 1.15f, 26.2f, 2.3f, 2.3f);
                            }
                            break;

                        default:
                            using (Pen pCheck = new Pen(iconColor, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            using (GraphicsPath pathCheck = new GraphicsPath())
                            {
                                pathCheck.AddLine(15.0f, 22.5f, 19.5f, 27.0f);
                                pathCheck.AddLine(19.5f, 27.0f, 29.0f, 16.5f);
                                g.DrawPath(pCheck, pathCheck);
                            }
                            break;
                    }
                };
                dlg.Controls.Add(pic);

                int lblY = centerY - (textH / 2);
                Label lbl = new Label
                {
                    Text = message ?? "",
                    ForeColor = cText,
                    Font = fontMsg,
                    Location = new Point(82, lblY),
                    Size = new Size(maxTextW, textH),
                    TextAlign = ContentAlignment.MiddleLeft
                };
                dlg.Controls.Add(lbl);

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

                Control focusTarget = null;

                if (buttons == MsgBoxButtonsType.YesNo)
                {
                    CrispyButton btnYes = new CrispyButton
                    {
                        Text = "✅ 是\nYes",
                        DialogResult = DialogResult.Yes,
                        Size = new Size(105, 38),
                        Location = new Point(205, 9),
                        BorderRadius = 8,
                        LargeIconDualRow = true,
                        NormalColor = cStop,
                        HoverColor = cStopHover,
                        ForeColor = Color.White,
                        Font = fontBtn
                    };
                    btnYes.Click += (s, e) => { dlg.DialogResult = DialogResult.Yes; dlg.Close(); };

                    CrispyButton btnNo = new CrispyButton
                    {
                        Text = "✕ 否\nNo",
                        DialogResult = DialogResult.No,
                        Size = new Size(105, 38),
                        Location = new Point(315, 9),
                        BorderRadius = 8,
                        LargeIconDualRow = true,
                        IconBoxed = true,
                        NormalColor = cRestart,
                        HoverColor = cRestartHover,
                        ForeColor = Color.White,
                        Font = fontBtn
                    };
                    btnNo.Click += (s, e) => { dlg.DialogResult = DialogResult.No; dlg.Close(); };

                    bottomPanel.Controls.Add(btnYes);
                    bottomPanel.Controls.Add(btnNo);
                    dlg.AcceptButton = btnYes;
                    dlg.CancelButton = btnNo;
                    focusTarget = btnYes;
                }
                else if (buttons == MsgBoxButtonsType.OKCancel)
                {
                    CrispyButton btnOk = new CrispyButton
                    {
                        Text = "✅ 确定\nConfirm",
                        DialogResult = DialogResult.OK,
                        Size = new Size(116, 38),
                        Location = new Point(185, 9),
                        BorderRadius = 8,
                        LargeIconDualRow = true,
                        NormalColor = cStop,
                        HoverColor = cStopHover,
                        ForeColor = Color.White,
                        Font = fontBtn
                    };
                    btnOk.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };

                    CrispyButton btnCancel = new CrispyButton
                    {
                        Text = "✕ 取消\nCancel",
                        DialogResult = DialogResult.Cancel,
                        Size = new Size(116, 38),
                        Location = new Point(305, 9),
                        BorderRadius = 8,
                        LargeIconDualRow = true,
                        IconBoxed = true,
                        NormalColor = cRestart,
                        HoverColor = cRestartHover,
                        ForeColor = Color.White,
                        Font = fontBtn
                    };
                    btnCancel.Click += (s, e) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };

                    bottomPanel.Controls.Add(btnOk);
                    bottomPanel.Controls.Add(btnCancel);
                    dlg.AcceptButton = btnOk;
                    dlg.CancelButton = btnCancel;
                    focusTarget = btnOk;
                }
                else
                {
                    CrispyButton btnOk = new CrispyButton
                    {
                        Text = "✅ 确定\nConfirm",
                        DialogResult = DialogResult.OK,
                        Size = new Size(116, 38),
                        Location = new Point(298, 9),
                        BorderRadius = 8,
                        LargeIconDualRow = true,
                        NormalColor = cStop,
                        HoverColor = cStopHover,
                        ForeColor = Color.White,
                        Font = fontBtn
                    };
                    btnOk.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                    bottomPanel.Controls.Add(btnOk);
                    dlg.AcceptButton = btnOk;
                    dlg.CancelButton = btnOk;
                    focusTarget = btnOk;
                }

                dlg.KeyDown += (s, e) =>
                {
                    if (e.KeyCode == Keys.Escape)
                    {
                        dlg.Close();
                    }
                };

                dlg.Shown += (s, e) =>
                {
                    try
                    {
                        dlg.Activate();
                        dlg.BringToFront();
                        if (focusTarget != null) focusTarget.Focus();
                    }
                    catch { }
                };

                Form resolvedOwner;
                bool hasVisibleOwner = DialogOwnerHelper.AttachToOwner(dlg, owner, out resolvedOwner);
                return hasVisibleOwner ? dlg.ShowDialog(resolvedOwner) : dlg.ShowDialog();
            }
        }
    }
}
