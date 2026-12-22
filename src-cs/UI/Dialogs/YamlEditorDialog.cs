using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.UI.Dialogs
{
    public delegate bool YamlSaveValidator(string content, out string errorMessage);

    public static class YamlEditorDialog
    {
        public static bool Show(
            IWin32Window owner,
            string title,
            string subtitle,
            string initialContent,
            string templateContent,
            YamlSaveValidator onValidateAndSave,
            bool isWholeBlockMode = false)
        {
            Color cBg = Theme.ColorBg;
            Color cBorder = Theme.ColorPanelBorder;
            Color cText = Theme.ColorText;
            Color cSub = ColorTranslator.FromHtml("#6B727A");

            bool saved = false;
            bool isSaving = false;

            using (Form dlg = new Form())
            using (Font fontBase = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Regular))
            using (Font fontTitle = DpiFont.Get("Microsoft YaHei UI", 10f, FontStyle.Bold))
            using (Font fontHint = DpiFont.Get("Microsoft YaHei UI", 8.25f, FontStyle.Regular))
            using (Font fontBtn = DpiFont.Get("Microsoft YaHei UI", 8.5f, FontStyle.Bold))
            using (Font fontCode = DpiFont.Get("Consolas", 10f, FontStyle.Regular))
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
                dlg.Text = string.IsNullOrEmpty(title) ? "YAML 覆写编辑 / YAML Override Editor" : title;
                dlg.Font = fontBase;
                dlg.FormBorderStyle = FormBorderStyle.Sizable;
                dlg.MaximizeBox = true;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.BackColor = cBg;
                dlg.ClientSize = new Size(680, 470);
                dlg.MinimumSize = new Size(560, 380);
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

                bool hasSubtitle = !string.IsNullOrWhiteSpace(subtitle);
                Panel pnlTop = new Panel
                {
                    Dock = DockStyle.Top,
                    Width = 680,
                    Height = hasSubtitle ? 60 : 42,
                    BackColor = cBg
                };
                Panel topDivider = new Panel
                {
                    Dock = DockStyle.Bottom,
                    Height = 1,
                    BackColor = cBorder
                };
                pnlTop.Controls.Add(topDivider);

                Label lblTitle = new Label
                {
                    Location = new Point(16, hasSubtitle ? 8 : 10),
                    Size = new Size(648, 22),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Font = fontTitle,
                    ForeColor = cText,
                    Text = string.IsNullOrEmpty(title) ? "编辑覆写配置 / Edit Override" : title
                };
                pnlTop.Controls.Add(lblTitle);

                if (hasSubtitle)
                {
                    Label lblHint = new Label
                    {
                        Location = new Point(16, 32),
                        Size = new Size(648, 22),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                        Font = fontHint,
                        ForeColor = cSub,
                        Text = subtitle
                    };
                    pnlTop.Controls.Add(lblHint);
                }

                Panel pnlBottom = new Panel
                {
                    Dock = DockStyle.Bottom,
                    Width = 680,
                    Height = 56,
                    BackColor = cBg
                };
                Panel botDivider = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = 1,
                    BackColor = cBorder
                };
                pnlBottom.Controls.Add(botDivider);

                CrispyButton btnPrimaryLeft = new CrispyButton
                {
                    Text = isWholeBlockMode ? "↺ 重置\nReset" : "📄 模板\nTemplate",
                    Location = new Point(16, 9),
                    Size = new Size(104, 38),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left,
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    NormalColor = isWholeBlockMode ? Theme.ColorStop : Theme.ColorPrimary,
                    HoverColor = isWholeBlockMode ? Theme.ColorStopHover : Theme.ColorPrimaryHover,
                    ForeColor = Color.White,
                    Font = fontBtn
                };
                pnlBottom.Controls.Add(btnPrimaryLeft);

                CrispyButton btnClear = null;
                if (!isWholeBlockMode)
                {
                    btnClear = new CrispyButton
                    {
                        Text = "✕ 清空\nClear",
                        Location = new Point(128, 9),
                        Size = new Size(104, 38),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left,
                        BorderRadius = 8,
                        LargeIconDualRow = true,
                        NormalColor = Theme.ColorStop,
                        HoverColor = Theme.ColorStopHover,
                        ForeColor = Color.White,
                        Font = fontBtn
                    };
                    pnlBottom.Controls.Add(btnClear);
                }

                CrispyButton btnSave = new CrispyButton
                {
                    Text = "✅ 保存\nSave",
                    Location = new Point(isWholeBlockMode ? 128 : 240, 9),
                    Size = new Size(104, 38),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left,
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    NormalColor = Theme.ColorStart,
                    HoverColor = Theme.ColorStartHover,
                    ForeColor = Color.White,
                    Font = fontBtn
                };
                pnlBottom.Controls.Add(btnSave);

                Panel pnlBody = new Panel
                {
                    Dock = DockStyle.Fill,
                    Padding = new Padding(16, 10, 16, 10),
                    BackColor = cBg
                };

                Panel pnlEditorFrame = new Panel
                {
                    Dock = DockStyle.Fill,
                    Padding = new Padding(6),
                    BackColor = Theme.ColorInputBg
                };
                pnlEditorFrame.Paint += (s, e) =>
                {
                    using (Pen p = new Pen(Theme.ColorInputBorder, 1f))
                    {
                        e.Graphics.DrawRectangle(p, 0, 0, pnlEditorFrame.Width - 1, pnlEditorFrame.Height - 1);
                    }
                };

                string normInit = (initialContent ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
                TextBox txtEditor = new TextBox
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    AcceptsReturn = true,
                    AcceptsTab = true,
                    WordWrap = false,
                    ScrollBars = ScrollBars.Both,
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.ColorInputBg,
                    ForeColor = cText,
                    Font = fontCode,
                    MaxLength = 0,
                    Text = normInit
                };
                pnlEditorFrame.Controls.Add(txtEditor);
                pnlBody.Controls.Add(pnlEditorFrame);

                // Dock order: Fill first, then Top & Bottom
                dlg.Controls.Add(pnlBody);
                dlg.Controls.Add(pnlTop);
                dlg.Controls.Add(pnlBottom);

                Action<bool> setBusy = (busy) =>
                {
                    isSaving = busy;
                    txtEditor.ReadOnly = busy;
                    btnPrimaryLeft.Enabled = !busy;
                    if (btnClear != null) btnClear.Enabled = !busy;
                    btnSave.Enabled = !busy;
                    btnSave.Text = busy ? "⏳ 校验中\nValidating" : "✅ 保存\nSave";
                    btnSave.Invalidate();
                };

                Action triggerSave = () =>
                {
                    if (isSaving) return;
                    if (onValidateAndSave == null)
                    {
                        saved = true;
                        dlg.DialogResult = DialogResult.OK;
                        dlg.Close();
                        return;
                    }

                    string draft = txtEditor.Text ?? "";
                    setBusy(true);

                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string errMsg = "";
                        bool ok = false;
                        try
                        {
                            ok = onValidateAndSave(draft, out errMsg);
                        }
                        catch (Exception ex)
                        {
                            ok = false;
                            errMsg = ex.Message;
                        }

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
                                        string.IsNullOrEmpty(errMsg) ? "保存或校验失败。\nValidation or save failed." : errMsg,
                                        "校验失败 / Validation Failed",
                                        MsgBoxButtonsType.OK,
                                        MsgBoxIconType.Error);
                                    txtEditor.Focus();
                                }
                            });
                        }
                        catch { }
                    });
                };

                btnPrimaryLeft.Click += (s, e) =>
                {
                    if (isSaving) return;
                    string tpl = (templateContent ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
                    if (string.IsNullOrEmpty(tpl)) return;
                    if (!string.IsNullOrWhiteSpace(txtEditor.Text) && !string.Equals(txtEditor.Text.Trim(), tpl.Trim(), StringComparison.Ordinal))
                    {
                        DialogResult r = CenterMsgBox.Show(
                            dlg,
                            isWholeBlockMode
                                ? "当前编辑器已有修改，是否重置为默认配置块？\nReset current editor content to the default block?"
                                : "当前编辑器已有内容，是否用示例模板替换？\nReplace current editor content with template?",
                            isWholeBlockMode ? "重置确认 / Confirm Reset" : "插入模板 / Insert Template",
                            MsgBoxButtonsType.YesNo,
                            MsgBoxIconType.Question);
                        if (r != DialogResult.Yes) return;
                    }
                    txtEditor.Text = tpl;
                    txtEditor.SelectionStart = txtEditor.Text.Length;
                    txtEditor.SelectionLength = 0;
                    txtEditor.Focus();
                };

                if (btnClear != null)
                {
                    btnClear.Click += (s, e) =>
                    {
                        if (isSaving) return;
                        txtEditor.Text = "";
                        txtEditor.Focus();
                    };
                }

                btnSave.Click += (s, e) => triggerSave();

                txtEditor.KeyDown += (s, e) =>
                {
                    if (isSaving) return;
                    if (e.KeyCode == Keys.Tab && !e.Control && !e.Alt)
                    {
                        e.SuppressKeyPress = true;
                        e.Handled = true;
                        txtEditor.SelectedText = "  ";
                    }
                    else if (e.Control && e.KeyCode == Keys.A)
                    {
                        e.SuppressKeyPress = true;
                        e.Handled = true;
                        txtEditor.SelectAll();
                    }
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
                    if (isSaving) e.Cancel = true;
                };

                dlg.Shown += (s, e) =>
                {
                    try
                    {
                        dlg.Activate();
                        txtEditor.SelectionStart = txtEditor.Text.Length;
                        txtEditor.SelectionLength = 0;
                        txtEditor.Focus();
                    }
                    catch { }
                };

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

            return saved;
        }
    }
}
