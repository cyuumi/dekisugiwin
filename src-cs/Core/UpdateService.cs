using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using dekisugiwin.Common;
using dekisugiwin.UI.Dialogs;
using dekisugiwin.UI.Controls;

namespace dekisugiwin.Core
{
    public class UpdateCheckResult
    {
        public bool Success { get; set; }
        public bool HasNewVersion { get; set; }
        public bool PreferCompatible { get; set; }
        public string LatestVersion { get; set; }
        public string Changelog { get; set; }
        public string DownloadUrl { get; set; }
        public string ExpectedSha256 { get; set; }
        public string ErrorMessage { get; set; }
        public int HttpStatusCode { get; set; }
    }

    public static class UpdateService
    {
        public const string CurrentVersion = "v1.0.1";
        private const string DefaultUpdateApiUrl = "https://api.github.com/repos/cyuumi/dekisugiwin/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/cyuumi/dekisugiwin/releases/latest";

        public static string GetUpdateApiUrl()
        {
            try
            {
                string envUrl = Environment.GetEnvironmentVariable("dekisugiwin_update_url");
                if (!string.IsNullOrEmpty(envUrl) && Regex.IsMatch(envUrl, @"^http://(127\.0\.0\.1|localhost)(:\d+)?/", RegexOptions.IgnoreCase))
                {
                    return envUrl;
                }
            }
            catch { }
            return DefaultUpdateApiUrl;
        }

        public static bool TestIsNewerVersion(string remote, string local)
        {
            if (string.IsNullOrWhiteSpace(remote)) return false;
            if (string.IsNullOrWhiteSpace(local)) return true;
            try
            {
                string r = Regex.Replace(remote.Trim(), @"^[vV]", "");
                string l = Regex.Replace(local.Trim(), @"^[vV]", "");
                Version rv = new Version(r);
                Version lv = new Version(l);
                return rv > lv;
            }
            catch
            {
                return !string.Equals(remote.Trim(), local.Trim(), StringComparison.OrdinalIgnoreCase);
            }
        }

        public static bool ShouldPreferCompatiblePackage()
        {
            try
            {
                if (!Win32.HasAvx2()) return true;
            }
            catch { }

            try
            {
                string clashPath = CoreLifecycleEngine.ClashPath;
                if (!string.IsNullOrEmpty(clashPath) && Win32.DetectCoreGoAmd64(clashPath) == "v1") return true;
            }
            catch { }

            try
            {
                CoreCompatibilityResult compat = CoreLifecycleEngine.CheckCoreCpuCompatibility(false);
                if (compat != null && !compat.IsCompatible) return true;
            }
            catch { }

            return false;
        }

        private static Dictionary<string, object> SelectReleaseZipAsset(ArrayList assets, bool preferCompatible)
        {
            if (assets == null || assets.Count == 0) return null;
            var compatZips = new List<Dictionary<string, object>>();
            var stdZips = new List<Dictionary<string, object>>();
            Regex compatRx = new Regex(@"(?:^|[-_.])(compatible|compat|no[-_]?avx\d*|win7)(?:[-_.]|$)", RegexOptions.IgnoreCase);

            foreach (object obj in assets)
            {
                var asset = obj as Dictionary<string, object>;
                if (asset == null || !asset.ContainsKey("name") || asset["name"] == null) continue;
                string name = asset["name"].ToString();
                if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;

                string baseName = Path.GetFileNameWithoutExtension(name);
                if (compatRx.IsMatch(baseName))
                {
                    compatZips.Add(asset);
                }
                else
                {
                    stdZips.Add(asset);
                }
            }

            if (preferCompatible)
            {
                return compatZips.Count > 0 ? compatZips[0] : null;
            }
            return stdZips.Count > 0 ? stdZips[0] : null;
        }

        private static void EnsureTls12()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
            }
            catch { }
        }

        private static string GetReleaseAssetSha256(ArrayList assets, Dictionary<string, object> targetAsset)
        {
            if (targetAsset == null) return "";
            EnsureTls12();
            try
            {
                if (targetAsset.ContainsKey("digest") && targetAsset["digest"] != null)
                {
                    string digest = targetAsset["digest"].ToString();
                    Match m = Regex.Match(digest, @"^sha256:([0-9a-fA-F]{64})$");
                    if (m.Success) return m.Groups[1].Value;
                }
            }
            catch { }

            try
            {
                string targetName = targetAsset.ContainsKey("name") && targetAsset["name"] != null ? targetAsset["name"].ToString() : "";
                if (assets != null && !string.IsNullOrEmpty(targetName))
                {
                    string expectedShaFile = targetName + ".sha256";
                    foreach (object obj in assets)
                    {
                        var shaAsset = obj as Dictionary<string, object>;
                        if (shaAsset == null || !shaAsset.ContainsKey("name") || shaAsset["name"] == null) continue;
                        if (string.Equals(shaAsset["name"].ToString(), expectedShaFile, StringComparison.OrdinalIgnoreCase))
                        {
                            string dlUrl = shaAsset.ContainsKey("browser_download_url") && shaAsset["browser_download_url"] != null
                                ? shaAsset["browser_download_url"].ToString()
                                : "";
                            if (!string.IsNullOrEmpty(dlUrl))
                            {
                                using (WebClient wc = new WebClient())
                                {
                                    wc.Headers.Add("User-Agent", "dekisugiwin-client");
                                    if (dlUrl.Contains("127.0.0.1") || dlUrl.Contains("localhost")) wc.Proxy = null;
                                    string txt = wc.DownloadString(dlUrl);
                                    Match m = Regex.Match(txt, @"\b([0-9a-f]{64})\b", RegexOptions.IgnoreCase);
                                    if (m.Success) return m.Groups[1].Value;
                                }
                            }
                            break;
                        }
                    }
                }
            }
            catch { }

            return "";
        }

        public static bool VerifyFileSha256(string path, string expected)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            string clean = (expected ?? "").Trim();
            if (!Regex.IsMatch(clean, @"^[0-9a-fA-F]{64}$")) return false;
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(fs);
                string actual = BitConverter.ToString(hash).Replace("-", "");
                return string.Equals(actual, clean, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static void CheckForUpdatesAsync(Control uiInvoker, Action<UpdateCheckResult> callback)
        {
            EnsureTls12();
            string apiUrl = GetUpdateApiUrl();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var res = new UpdateCheckResult();
                try
                {
                    using (WebClient wc = new WebClient())
                    {
                        wc.Headers.Add("User-Agent", "dekisugiwin-client");
                        wc.Encoding = Encoding.UTF8;
                        if (apiUrl.Contains("127.0.0.1") || apiUrl.Contains("localhost")) wc.Proxy = null;

                        string json = wc.DownloadString(apiUrl);
                        var jss = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                        var release = jss.Deserialize<Dictionary<string, object>>(json);

                        string tag = release != null && release.ContainsKey("tag_name") && release["tag_name"] != null
                            ? release["tag_name"].ToString()
                            : "";
                        string body = release != null && release.ContainsKey("body") && release["body"] != null
                            ? release["body"].ToString()
                            : "";
                        ArrayList assets = release != null && release.ContainsKey("assets")
                            ? (release["assets"] as ArrayList)
                            : null;

                        bool preferCompat = ShouldPreferCompatiblePackage();
                        var zipAsset = SelectReleaseZipAsset(assets, preferCompat);
                        string zipUrl = (zipAsset != null && zipAsset.ContainsKey("browser_download_url") && zipAsset["browser_download_url"] != null)
                            ? zipAsset["browser_download_url"].ToString()
                            : "";
                        string expectedSha = zipAsset != null ? GetReleaseAssetSha256(assets, zipAsset) : "";

                        res.Success = true;
                        res.LatestVersion = tag;
                        res.Changelog = body;
                        res.PreferCompatible = preferCompat;
                        res.DownloadUrl = zipUrl;
                        res.ExpectedSha256 = expectedSha;
                        res.HasNewVersion = TestIsNewerVersion(tag, CurrentVersion);
                    }
                }
                catch (WebException wex)
                {
                    res.Success = false;
                    res.ErrorMessage = wex.Message;
                    var httpResp = wex.Response as HttpWebResponse;
                    if (httpResp != null)
                    {
                        res.HttpStatusCode = (int)httpResp.StatusCode;
                    }
                }
                catch (Exception ex)
                {
                    res.Success = false;
                    res.ErrorMessage = ex.Message;
                }

                if (callback != null && uiInvoker != null && !uiInvoker.IsDisposed && uiInvoker.IsHandleCreated)
                {
                    try
                    {
                        uiInvoker.BeginInvoke((MethodInvoker)delegate { callback(res); });
                    }
                    catch { }
                }
            });
        }

        public static bool ShowChangelogDialog(Form owner, string latestVersion, string changelog)
        {
            Color cBg = Theme.ColorBg;
            Color cPanelBg = Theme.ColorPanelBg;
            Color cBorder = Theme.ColorPanelBorder;
            Color cStop = Theme.ColorStop;
            Color cStopHover = Theme.ColorStopHover;
            Color cRestart = Theme.ColorRestart;
            Color cRestartHover = Theme.ColorRestartHover;
            Color cText = Theme.ColorText;
            Color cSub = Theme.ColorTextDisabled;

            using (Form dlg = new Form())
            using (Font fontYahei = DpiFont.Get("Microsoft YaHei UI", 9f))
            using (Font fontTitle = DpiFont.Get("Microsoft YaHei UI", 11.5f, FontStyle.Bold))
            using (Font fontSub = DpiFont.Get("Microsoft YaHei UI", 8.5f))
            using (Font fontBold = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Bold))
            using (Font fontEmoji = DpiFont.Get("Segoe UI Emoji", 14f))
            {
                dlg.AutoScaleMode = AutoScaleMode.None;
                dlg.Text = "发现新版本 / Update Available - dekisugiwin";
                if (owner != null && owner.Icon != null) dlg.Icon = owner.Icon;
                dlg.Font = fontYahei;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.TopMost = false;
                dlg.BackColor = cBg;
                dlg.ClientSize = new Size(460, 420);
                dlg.KeyPreview = true;

                EventHandler applyTheme = (s, e) =>
                {
                    try
                    {
                        if (dlg.IsHandleCreated && dlg.Handle != IntPtr.Zero)
                        {
                            Win32.SetTitleBarColor(dlg.Handle, ColorTranslator.ToWin32(cBg), ColorTranslator.ToWin32(cText), ColorTranslator.ToWin32(cBorder));
                            if (dlg.Icon != null) Win32.SetWindowIcon(dlg.Handle, dlg.Icon.Handle);
                        }
                    }
                    catch { }
                };
                dlg.HandleCreated += applyTheme;
                dlg.Shown += applyTheme;

                Panel headerPanel = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = cBg };
                PictureBox badgePic = new PictureBox
                {
                    Size = new Size(44, 44),
                    Location = new Point(20, 15),
                    BackColor = Color.Transparent
                };
                badgePic.Paint += (s, e) =>
                {
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush bBg = new SolidBrush(ColorTranslator.FromHtml("#F5ECEE")))
                    using (Pen pBorder = new Pen(ColorTranslator.FromHtml("#E4CFD4"), 1.2f))
                    {
                        g.FillEllipse(bBg, 2, 2, 40, 40);
                        g.DrawEllipse(pBorder, 2, 2, 40, 40);
                    }
                    TextRenderer.DrawText(
                        g,
                        "\u26A1",
                        fontEmoji,
                        new Rectangle(0, 0, 44, 44),
                        cStop,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                };
                headerPanel.Controls.Add(badgePic);

                Label lblTitle = new Label
                {
                    Text = "发现新版本 / New Version " + latestVersion,
                    Font = fontTitle,
                    ForeColor = cText,
                    Location = new Point(72, 16),
                    AutoSize = true
                };
                headerPanel.Controls.Add(lblTitle);

                Label lblSub = new Label
                {
                    Text = "当前版本 / Installed: " + CurrentVersion + "  ·  建议更新 / Recommended",
                    Font = fontSub,
                    ForeColor = cSub,
                    Location = new Point(73, 44),
                    AutoSize = true
                };
                headerPanel.Controls.Add(lblSub);

                Panel headerBorder = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = cBorder };
                headerPanel.Controls.Add(headerBorder);
                dlg.Controls.Add(headerPanel);

                Panel bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 60, BackColor = cBg };
                Panel bottomBorder = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = cBorder };
                bottomPanel.Controls.Add(bottomBorder);

                CrispyButton btnLater = new CrispyButton
                {
                    Text = "⏳ 稍后\nRemind later",
                    DialogResult = DialogResult.Cancel,
                    Size = new Size(130, 38),
                    Location = new Point(142, 11),
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    IconBoxed = true,
                    NormalColor = cRestart,
                    HoverColor = cRestartHover,
                    ForeColor = Color.White,
                    Font = fontBold
                };
                btnLater.Click += (s, e) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
                bottomPanel.Controls.Add(btnLater);

                CrispyButton btnUpdate = new CrispyButton
                {
                    Text = "\u26A1 立即更新\nUpdate & Restart",
                    DialogResult = DialogResult.OK,
                    Size = new Size(168, 38),
                    Location = new Point(282, 11),
                    BorderRadius = 8,
                    LargeIconDualRow = true,
                    IconBoxed = true,
                    NormalColor = cStop,
                    HoverColor = cStopHover,
                    ForeColor = Color.White,
                    Font = fontBold
                };
                btnUpdate.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                bottomPanel.Controls.Add(btnUpdate);
                dlg.Controls.Add(bottomPanel);

                Label lblNotes = new Label
                {
                    Text = "更新日志 / Release Notes:",
                    Font = fontBold,
                    ForeColor = cText,
                    Location = new Point(20, 84),
                    AutoSize = true
                };
                dlg.Controls.Add(lblNotes);

                Panel cardPanel = new Panel
                {
                    Location = new Point(20, 108),
                    Size = new Size(420, 236),
                    BackColor = cPanelBg
                };
                cardPanel.Paint += (s, e) =>
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (Pen p = new Pen(cBorder, 1.2f))
                    {
                        e.Graphics.DrawRectangle(p, new Rectangle(0, 0, cardPanel.Width - 1, cardPanel.Height - 1));
                    }
                };

                string logText = string.IsNullOrWhiteSpace(changelog)
                    ? "• 问题修复与稳定性提升 / Bug fixes and stability improvements."
                    : changelog.Trim();
                logText = Regex.Replace(logText, @"\r?\n", "\r\n");

                TextBox tbLog = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical,
                    Location = new Point(8, 8),
                    Size = new Size(404, 220),
                    BackColor = cPanelBg,
                    ForeColor = cText,
                    Font = fontYahei,
                    BorderStyle = BorderStyle.None,
                    Text = logText
                };
                cardPanel.Controls.Add(tbLog);
                dlg.Controls.Add(cardPanel);

                dlg.AcceptButton = btnUpdate;
                dlg.CancelButton = btnLater;
                dlg.KeyDown += (s, e) =>
                {
                    if (e.KeyCode == Keys.Escape)
                    {
                        dlg.DialogResult = DialogResult.Cancel;
                        dlg.Close();
                    }
                };

                Form resolvedOwner;
                bool hasVisibleOwner = DialogOwnerHelper.AttachToOwner(dlg, owner, out resolvedOwner);
                DialogResult res = hasVisibleOwner ? dlg.ShowDialog(resolvedOwner) : dlg.ShowDialog();
                return res == DialogResult.OK;
            }
        }

        public static void InvokeAppSelfUpdate(Form owner, string downloadUrl, string newVersion, string expectedSha256)
        {
            Color cBg = Theme.ColorBg;
            Color cBorder = Theme.ColorPanelBorder;
            Color cStop = Theme.ColorStop;
            Color cText = Theme.ColorText;
            Color cSub = Theme.ColorTextDisabled;

            using (Form progDlg = new Form())
            using (Font fontYahei = DpiFont.Get("Microsoft YaHei UI", 9f))
            using (Font fontStatus = DpiFont.Get("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
            using (Font fontPercent = DpiFont.Get("Microsoft YaHei UI", 10.5f, FontStyle.Bold))
            using (Font fontSubNote = DpiFont.Get("Microsoft YaHei UI", 8.5f))
            {
                progDlg.AutoScaleMode = AutoScaleMode.None;
                progDlg.Text = "正在更新 / Updating...";
                if (owner != null && owner.Icon != null) progDlg.Icon = owner.Icon;
                progDlg.Font = fontYahei;
                progDlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                progDlg.MaximizeBox = false;
                progDlg.MinimizeBox = false;
                progDlg.ControlBox = false;
                progDlg.ShowInTaskbar = false;
                progDlg.TopMost = false;
                progDlg.BackColor = cBg;

                int dlgWidth = 440;
                int dlgHeight = 148;
                progDlg.ClientSize = new Size(dlgWidth, dlgHeight);

                EventHandler applyTitle = (s, e) =>
                {
                    try
                    {
                        if (progDlg.IsHandleCreated && progDlg.Handle != IntPtr.Zero)
                        {
                            Win32.SetTitleBarColor(progDlg.Handle, ColorTranslator.ToWin32(cBg), ColorTranslator.ToWin32(cText), ColorTranslator.ToWin32(cBorder));
                            if (progDlg.Icon != null) Win32.SetWindowIcon(progDlg.Handle, progDlg.Icon.Handle);
                        }
                    }
                    catch { }
                };
                progDlg.HandleCreated += applyTitle;
                progDlg.Shown += applyTitle;

                Form resolvedOwner;
                bool hasVisibleOwner = DialogOwnerHelper.AttachToOwner(progDlg, owner, out resolvedOwner);

                Label lblStatus = new Label
                {
                    Text = "正在准备更新环境... / Preparing update...",
                    Font = fontStatus,
                    ForeColor = cText,
                    Location = new Point(24, 18),
                    Size = new Size(316, 22)
                };
                progDlg.Controls.Add(lblStatus);

                Label lblPercent = new Label
                {
                    Font = fontPercent,
                    ForeColor = cStop,
                    Location = new Point(344, 16),
                    Size = new Size(72, 22),
                    TextAlign = ContentAlignment.MiddleRight,
                    Text = "0%"
                };
                progDlg.Controls.Add(lblPercent);

                int curPct = 0;
                Color cTrack = ColorTranslator.FromHtml("#DDD8CD");
                PictureBox barBox = new PictureBox
                {
                    Location = new Point(24, 49),
                    Size = new Size(392, 10),
                    BackColor = Color.Transparent
                };
                barBox.Paint += (s, e) =>
                {
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    int w = barBox.Width;
                    int h = barBox.Height;
                    double ratio = Math.Max(0, Math.Min(100, curPct)) / 100.0;
                    int rad = 4;
                    int diam = rad * 2;

                    using (SolidBrush bTrack = new SolidBrush(cTrack))
                    using (GraphicsPath pTrack = new GraphicsPath())
                    {
                        pTrack.AddArc(0, 0, diam, diam, 180, 90);
                        pTrack.AddArc(w - diam, 0, diam, diam, 270, 90);
                        pTrack.AddArc(w - diam, h - diam, diam, diam, 0, 90);
                        pTrack.AddArc(0, h - diam, diam, diam, 90, 90);
                        pTrack.CloseFigure();
                        g.FillPath(bTrack, pTrack);
                    }

                    if (ratio > 0.005)
                    {
                        int fillW = Math.Max(diam, (int)(w * ratio));
                        using (SolidBrush bFill = new SolidBrush(cStop))
                        using (GraphicsPath pFill = new GraphicsPath())
                        {
                            pFill.AddArc(0, 0, diam, diam, 180, 90);
                            pFill.AddArc(fillW - diam, 0, diam, diam, 270, 90);
                            pFill.AddArc(fillW - diam, h - diam, diam, diam, 0, 90);
                            pFill.AddArc(0, h - diam, diam, diam, 90, 90);
                            pFill.CloseFigure();
                            g.FillPath(bFill, pFill);
                        }
                    }
                };
                progDlg.Controls.Add(barBox);

                Label lblSubNote = new Label
                {
                    Text = "正在初始化更新资源，完成后将自动重启...\r\nInitializing update resources, will restart automatically...",
                    ForeColor = cSub,
                    Font = fontSubNote,
                    Location = new Point(24, 71),
                    Size = new Size(392, 44)
                };
                progDlg.Controls.Add(lblSubNote);

                Action<int, string, string> setProgress = (pct, mainTxt, subTxt) =>
                {
                    if (progDlg.IsDisposed || !progDlg.IsHandleCreated) return;
                    try
                    {
                        progDlg.BeginInvoke((MethodInvoker)delegate
                        {
                            if (progDlg.IsDisposed) return;
                            curPct = Math.Max(0, Math.Min(100, pct));
                            if (!string.IsNullOrEmpty(mainTxt)) lblStatus.Text = mainTxt;
                            if (!string.IsNullOrEmpty(subTxt)) lblSubNote.Text = subTxt;
                            lblPercent.Text = curPct + "%";
                            barBox.Invalidate();
                        });
                    }
                    catch { }
                };

                string failError = null;
                bool updateSucceeded = false;

                progDlg.Shown += (s, e) =>
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            RunSelfUpdatePipeline(downloadUrl, expectedSha256, setProgress);
                            updateSucceeded = true;
                        }
                        catch (Exception ex)
                        {
                            failError = ex.Message;
                        }

                        if (!progDlg.IsDisposed && progDlg.IsHandleCreated)
                        {
                            try
                            {
                                progDlg.BeginInvoke((MethodInvoker)delegate
                                {
                                    progDlg.Close();
                                });
                            }
                            catch { }
                        }
                    });
                };

                if (hasVisibleOwner) progDlg.ShowDialog(resolvedOwner);
                else progDlg.ShowDialog();

                if (updateSucceeded)
                {
                    string currentExe = Application.ExecutablePath;
                    try
                    {
                        int curPid = Process.GetCurrentProcess().Id;
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = currentExe,
                            Arguments = "-RestartWait " + curPid,
                            UseShellExecute = false
                        });
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error("SelfUpdate.Restart", ex);
                    }
                    Application.Exit();
                    Environment.Exit(0);
                }
                else if (!string.IsNullOrEmpty(failError))
                {
                    CenterMsgBox.Show(
                        owner,
                        "自动更新过程中发生错误：\nAn error occurred during self-update:\n\n" + failError,
                        "更新失败 / Update Failed",
                        MsgBoxButtonsType.OK,
                        MsgBoxIconType.Error);
                }
            }
        }

        private static void RunSelfUpdatePipeline(string downloadUrl, string expectedSha256, Action<int, string, string> setProgress)
        {
            EnsureTls12();
            if (!Regex.IsMatch((expectedSha256 ?? "").Trim(), @"^[0-9a-fA-F]{64}$"))
            {
                throw new Exception("未获取到官方 SHA-256 校验摘要，为确保安全已中止更新。\nOfficial SHA-256 checksum is missing; update aborted for security.");
            }
            setProgress(2, "正在连接更新服务器... / Connecting to server...", "正在初始化更新环境并准备下载...\r\nInitializing update environment and preparing download...");

            string baseDir = CoreLifecycleEngine.BaseDir;
            string configDir = CoreLifecycleEngine.ConfigDir;
            string tempDir = Path.Combine(baseDir, "temp_update");
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
            Directory.CreateDirectory(tempDir);
            string zipPath = Path.Combine(tempDir, "update.zip");

            var urlsToTry = new List<string> { downloadUrl };
            if (!string.IsNullOrWhiteSpace(expectedSha256)
                && !downloadUrl.Contains("ghfast.top")
                && !downloadUrl.Contains("127.0.0.1")
                && !downloadUrl.Contains("localhost"))
            {
                urlsToTry.Add("https://ghfast.top/" + downloadUrl);
            }

            bool downloaded = false;
            bool hashMismatch = false;

            foreach (string u in urlsToTry)
            {
                try
                {
                    setProgress(4, "正在下载最新更新包... / Downloading update package...", "正在建立高速网络连接...\r\nEstablishing high-speed network connection...");
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(u);
                    req.Method = "GET";
                    req.UserAgent = "dekisugiwin-client";
                    if (u.Contains("127.0.0.1") || u.Contains("localhost")) req.Proxy = null;
                    req.Timeout = 15000;
                    req.ReadWriteTimeout = 30000;

                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream respStream = resp.GetResponseStream())
                    using (FileStream fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        long totalBytes = resp.ContentLength;
                        byte[] buffer = new byte[65536];
                        long totalRead = 0;
                        DateTime lastUi = DateTime.UtcNow;
                        int bytesRead;

                        while ((bytesRead = respStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            fs.Write(buffer, 0, bytesRead);
                            totalRead += bytesRead;

                            DateTime now = DateTime.UtcNow;
                            if ((now - lastUi).TotalMilliseconds >= 50)
                            {
                                lastUi = now;
                                double mbRead = Math.Round(totalRead / (1024.0 * 1024.0), 1);
                                if (totalBytes > 0)
                                {
                                    int pct = Math.Max(4, Math.Min(65, (int)((totalRead * 65.0) / totalBytes)));
                                    double mbTotal = Math.Round(totalBytes / (1024.0 * 1024.0), 1);
                                    setProgress(pct, "正在下载最新更新包... / Downloading update package...", string.Format("已下载 / Downloaded: {0} MB / {1} MB · 正在传输 / Transferring...", mbRead, mbTotal));
                                }
                                else
                                {
                                    int pct = Math.Min(65, (int)(totalRead / (250 * 1024)));
                                    setProgress(pct, "正在下载最新更新包... / Downloading update package...", string.Format("已下载 / Downloaded: {0} MB · 正在传输 / Transferring...", mbRead));
                                }
                            }
                        }
                        fs.Flush();
                    }

                    if (File.Exists(zipPath) && new FileInfo(zipPath).Length > 1024)
                    {
                        setProgress(64, "正在校验更新包完整性... / Verifying integrity...", "正在核对 SHA-256 校验和...\r\nChecking SHA-256 checksum...");
                        if (!VerifyFileSha256(zipPath, expectedSha256))
                        {
                            hashMismatch = true;
                            try { File.Delete(zipPath); } catch { }
                            continue;
                        }
                        downloaded = true;
                        double finalMb = Math.Round(new FileInfo(zipPath).Length / (1024.0 * 1024.0), 1);
                        setProgress(65, "下载完成，校验通过 / Download verified", string.Format("校验通过 ({0} MB)，正在停止核心服务...\r\nPackage verified ({0} MB), stopping core engine...", finalMb));
                        break;
                    }
                }
                catch { }
            }

            if (!downloaded)
            {
                foreach (string u in urlsToTry)
                {
                    try
                    {
                        setProgress(15, "正在通过备用通道下载... / Downloading (fallback)...", "正在使用标准通道拉取更新包...\r\nFetching package via fallback channel...");
                        using (WebClient wc = new WebClient())
                        {
                            wc.Headers.Add("User-Agent", "dekisugiwin-client");
                            if (u.Contains("127.0.0.1") || u.Contains("localhost")) wc.Proxy = null;
                            wc.DownloadFile(u, zipPath);
                        }
                        if (File.Exists(zipPath) && new FileInfo(zipPath).Length > 1024)
                        {
                            if (!VerifyFileSha256(zipPath, expectedSha256))
                            {
                                hashMismatch = true;
                                try { File.Delete(zipPath); } catch { }
                                continue;
                            }
                            downloaded = true;
                            double finalMb = Math.Round(new FileInfo(zipPath).Length / (1024.0 * 1024.0), 1);
                            setProgress(65, "下载完成，校验通过 / Download verified", string.Format("校验通过 ({0} MB)，正在停止核心服务...\r\nPackage verified ({0} MB), stopping core engine...", finalMb));
                            break;
                        }
                    }
                    catch { }
                }
            }

            if (!downloaded)
            {
                if (hashMismatch) throw new Exception("下载的更新包未通过 SHA-256 完整性校验，已丢弃且未安装。\nThe downloaded update package failed the SHA-256 integrity check and was discarded.");
                throw new Exception("无法从服务器下载更新包，请检查网络连接。\nFailed to download the update package from the server.");
            }

            // 阶段 2: 停止核心进程与系统代理
            setProgress(70, "正在停止核心进程... / Stopping core engine...", "正在释放端口并恢复系统代理...\r\nReleasing ports and restoring system proxy...");
            try { CoreLifecycleEngine.SetSystemProxy(false); } catch { }
            try { CoreLifecycleEngine.StopCoreProcess(); } catch { }

            for (int k = 0; k < 15; k++)
            {
                if (!CoreLifecycleEngine.IsCoreRunning()) break;
                Thread.Sleep(200);
            }
            setProgress(78, "核心进程已安全停止 / Core engine stopped", "文件占用已释放，准备解压更新包...\r\nFile handles released, preparing extraction...");

            // 阶段 3: 防 Zip-Slip 解压
            setProgress(82, "正在解压更新包... / Extracting update package...", "正在解压核心组件与静态资源...\r\nExtracting core binaries and static resources...");
            string extractDir = Path.Combine(tempDir, "extracted");
            Directory.CreateDirectory(extractDir);
            string fullExtractRoot = Path.GetFullPath(extractDir).TrimEnd('\\') + "\\";

            using (ZipArchive arch = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry entry in arch.Entries)
                {
                    string relPath = entry.FullName.Replace('/', '\\').TrimStart('\\');
                    if (string.IsNullOrWhiteSpace(relPath)) continue;

                    string destPath = Path.GetFullPath(Path.Combine(fullExtractRoot, relPath));
                    if (!destPath.StartsWith(fullExtractRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new Exception("Unsafe archive entry path: " + entry.FullName);
                    }

                    if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\") || string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(destPath);
                    }
                    else
                    {
                        string parentDir = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                        {
                            Directory.CreateDirectory(parentDir);
                        }
                        entry.ExtractToFile(destPath, true);
                    }
                }
            }

            string sourceRoot = extractDir;
            string[] subDirs = Directory.GetDirectories(extractDir);
            if (subDirs.Length == 1 && (File.Exists(Path.Combine(subDirs[0], "dekisugiwin.exe")) || File.Exists(Path.Combine(subDirs[0], "dekisugiwin_cs.exe"))))
            {
                sourceRoot = subDirs[0];
            }
            setProgress(88, "更新包解压完成 / Package extracted", "核心组件已就绪，正在迁移用户配置...\r\nComponents extracted, migrating user configuration...");

            // 阶段 4: 迁移用户订阅与 TUN 设置
            setProgress(92, "正在迁移用户订阅与设置... / Migrating settings...", "正在保留订阅地址与 TUN 模式状态...\r\nPreserving subscription URLs and TUN mode state...");
            string localConfigPath = Path.Combine(configDir, "config.yaml");
            string[] savedUrls = new string[] { "", "", "" };
            bool savedTun = false;
            string savedSecret = "";
            string savedController = "";

            if (File.Exists(localConfigPath))
            {
                try
                {
                    File.Copy(localConfigPath, localConfigPath + ".bak", true);
                    string oldContent = File.ReadAllText(localConfigPath, Encoding.UTF8);
                    savedUrls = CoreLifecycleEngine.ExtractSubscriptionUrls(oldContent);
                    savedSecret = CoreLifecycleEngine.ExtractSecretFromYaml(oldContent);
                    savedController = CoreLifecycleEngine.ExtractExternalControllerFromYaml(oldContent);
                    Match mTun = Regex.Match(oldContent, @"(?m)^tun:\s*\r?\n((?:[ \t]+.*\r?\n?)*)");
                    if (mTun.Success)
                    {
                        Match mEn = Regex.Match(mTun.Groups[1].Value, @"(?im)^[ \t]*enable:\s*(true|false)\b");
                        if (mEn.Success) savedTun = mEn.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch { }
            }

            string pkgConfig = Path.Combine(sourceRoot, @"config\config.yaml");
            string pkgDefault = Path.Combine(sourceRoot, @"config\default.yaml");
            string tplPath = File.Exists(pkgConfig) ? pkgConfig : (File.Exists(pkgDefault) ? pkgDefault : "");
            if (!string.IsNullOrEmpty(tplPath) && File.Exists(tplPath))
            {
                try
                {
                    string newContent = File.ReadAllText(tplPath, Encoding.UTF8);
                    newContent = CoreLifecycleEngine.ApplySubscriptionSlotsState(newContent, savedUrls[0], savedUrls[1], savedUrls[2]);
                    newContent = CoreLifecycleEngine.UpdateYamlTunEnable(newContent, savedTun, CoreLifecycleEngine.SettingsPath);
                    if (!string.IsNullOrEmpty(savedSecret))
                    {
                        newContent = CoreLifecycleEngine.UpdateYamlSecret(newContent, savedSecret);
                    }
                    if (!string.IsNullOrEmpty(savedController))
                    {
                        newContent = CoreLifecycleEngine.UpdateYamlExternalController(newContent, savedController);
                    }
                    if (!string.IsNullOrWhiteSpace(newContent))
                    {
                        File.WriteAllText(localConfigPath, newContent, new UTF8Encoding(false));
                        string staleRuntime = Path.Combine(configDir, "runtime.yaml");
                        if (File.Exists(staleRuntime))
                        {
                            try { File.Delete(staleRuntime); } catch { }
                        }
                    }
                }
                catch { }
            }
            setProgress(94, "用户配置迁移完成 / Configuration migrated", "订阅地址与系统设置已合并...\r\nSubscriptions and system settings merged...");

            // 阶段 5: 覆盖静态资源与核心文件
            setProgress(96, "正在更新核心与静态组件... / Updating components...", "正在替换二进制文件与驱动资源...\r\nUpdating binary files and driver resources...");
            foreach (string dir in Directory.GetDirectories(sourceRoot, "*", SearchOption.AllDirectories))
            {
                string relDir = dir.Substring(sourceRoot.Length).TrimStart('\\', '/');
                Directory.CreateDirectory(Path.Combine(baseDir, relDir));
            }
            foreach (string file in Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                string relFile = file.Substring(sourceRoot.Length).TrimStart('\\', '/');
                if (relFile.Equals("dekisugiwin.exe", StringComparison.OrdinalIgnoreCase)
                    || relFile.Equals("dekisugiwin_cs.exe", StringComparison.OrdinalIgnoreCase)
                    || relFile.Equals(@"config\config.yaml", StringComparison.OrdinalIgnoreCase)
                    || relFile.Equals(@"config\settings.xml", StringComparison.OrdinalIgnoreCase)
                    || relFile.Equals(@"config\original.yaml", StringComparison.OrdinalIgnoreCase)
                    || relFile.Equals(@"config\override.yaml", StringComparison.OrdinalIgnoreCase)
                    || relFile.StartsWith(@"config\overrides\", StringComparison.OrdinalIgnoreCase)
                    || relFile.Equals(@"config\runtime.yaml", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string targetPath = Path.Combine(baseDir, relFile);
                string parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                try
                {
                    File.Copy(file, targetPath, true);
                }
                catch
                {
                    try
                    {
                        string oldPath = targetPath + ".old";
                        if (File.Exists(oldPath)) File.Delete(oldPath);
                        if (File.Exists(targetPath)) File.Move(targetPath, oldPath);
                        File.Copy(file, targetPath, true);
                    }
                    catch { }
                }
            }

            // 阶段 6: 原子替换主程序
            setProgress(98, "正在替换主程序并准备重启... / Replacing executable...", "正在备份旧版本并部署新客户端...\r\nBacking up old client and deploying new version...");
            string pkgExe = File.Exists(Path.Combine(sourceRoot, "dekisugiwin_cs.exe"))
                ? Path.Combine(sourceRoot, "dekisugiwin_cs.exe")
                : Path.Combine(sourceRoot, "dekisugiwin.exe");
            string currentExe = Application.ExecutablePath;
            if (File.Exists(pkgExe) && !string.IsNullOrEmpty(currentExe))
            {
                bool movedOld = false;
                string oldExe = currentExe + ".old";
                if (File.Exists(currentExe))
                {
                    if (File.Exists(oldExe))
                    {
                        try { File.Delete(oldExe); } catch { }
                    }
                    File.Move(currentExe, oldExe);
                    movedOld = true;
                }
                try
                {
                    File.Move(pkgExe, currentExe);
                }
                catch
                {
                    if (movedOld && !File.Exists(currentExe) && File.Exists(oldExe))
                    {
                        try { File.Move(oldExe, currentExe); } catch { }
                    }
                    throw;
                }
            }

            setProgress(100, "更新完成，正在启动新版本... / Update complete!", "全部就绪，即将自动重启应用...\r\nAll set, restarting application now...");
            Thread.Sleep(450);
        }
    }
}
