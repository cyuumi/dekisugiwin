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
        private void InitConfigFileWatcher()
        {
            try
            {
                string cfgPath = ConfigManager.ConfigYamlPath;
                string cfgDir = Path.GetDirectoryName(cfgPath);
                if (string.IsNullOrEmpty(cfgDir) || !Directory.Exists(cfgDir)) return;

                string cfgName = Path.GetFileName(cfgPath);
                string settingsName = Path.GetFileName(ConfigManager.SettingsPath);

                _configDebounceTimer = new System.Windows.Forms.Timer { Interval = 120 };
                _configDebounceTimer.Tick += (s, e) =>
                {
                    try { _configDebounceTimer.Stop(); } catch { }
                    SyncAllFilesFromDisk(false);
                };

                _configWatcher = new FileSystemWatcher(cfgDir);
                _configWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime;
                Func<string, bool> isWatchedFile = (fileName) =>
                {
                    if (string.IsNullOrEmpty(fileName)) return false;
                    string fn = Path.GetFileName(fileName);
                    return string.Equals(fn, cfgName, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(fn, settingsName, StringComparison.OrdinalIgnoreCase);
                };
                FileSystemEventHandler onChanged = (s, e) =>
                {
                    if (this.IsDisposed || !this.IsHandleCreated) return;
                    if (e != null && !isWatchedFile(e.Name)) return;
                    try
                    {
                        this.BeginInvoke((MethodInvoker)delegate
                        {
                            if (_configDebounceTimer != null)
                            {
                                _configDebounceTimer.Stop();
                                _configDebounceTimer.Start();
                            }
                        });
                    }
                    catch { }
                };
                RenamedEventHandler onRenamed = (s, e) =>
                {
                    if (e == null || isWatchedFile(e.Name) || isWatchedFile(e.OldName))
                    {
                        onChanged(s, null);
                    }
                };
                _configWatcher.Changed += onChanged;
                _configWatcher.Created += onChanged;
                _configWatcher.Deleted += onChanged;
                _configWatcher.Renamed += onRenamed;
                _configWatcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        private static string ReadFileSharedUtf8(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true))
            {
                return sr.ReadToEnd();
            }
        }

        private void ApplyDiskUrlToTextBox(ModernTextBox tb, string newDiskUrl, ref string syncedSnapshot, string cueBanner, bool forceOverwrite)
        {
            if (tb == null) return;
            string safeNew = newDiskUrl ?? "";
            string curText = CleanPlaceholder(tb.Text, cueBanner);
            bool userEditingDraft = tb.ContainsFocus && !string.Equals(curText, syncedSnapshot, StringComparison.Ordinal);

            if (forceOverwrite || !userEditingDraft)
            {
                if (!string.Equals(curText, safeNew, StringComparison.Ordinal))
                {
                    tb.Text = safeNew;
                }
                syncedSnapshot = safeNew;
            }
        }

        public void SyncSubscriptionUrlsFromDisk(bool forceOverwrite)
        {
            try
            {
                string cfgPath = ConfigManager.ConfigYamlPath;
                if (!File.Exists(cfgPath)) return;

                var fi = new FileInfo(cfgPath);
                if (!forceOverwrite &&
                    fi.LastWriteTimeUtc == _lastConfigYamlWriteUtc &&
                    fi.Length == _lastConfigYamlLength)
                {
                    return;
                }

                string content = ReadFileSharedUtf8(cfgPath);
                if (!forceOverwrite && string.IsNullOrWhiteSpace(content))
                {
                    return;
                }
                _lastConfigYamlWriteUtc = fi.LastWriteTimeUtc;
                _lastConfigYamlLength = fi.Length;

                string[] urls = CoreLifecycleEngine.ExtractSubscriptionUrls(content);
                string u1 = urls[0];
                string u2 = urls[1];
                string u3 = urls[2];

                ApplyDiskUrlToTextBox(TxtUrl1, u1, ref _syncedUrl1, PlaceholderMainUrl, forceOverwrite);
                ApplyDiskUrlToTextBox(TxtUrl2, u2, ref _syncedUrl2, PlaceholderBackUrl, forceOverwrite);
                ApplyDiskUrlToTextBox(TxtUrl3, u3, ref _syncedUrl3, PlaceholderExtraUrl, forceOverwrite);
            }
            catch { }
        }

        public void SyncNativeSettingsFromDisk(bool forceOverwrite)
        {
            try
            {
                string settingsPath = ConfigManager.SettingsPath;
                string xmlContent = null;
                DateTime writeUtc = DateTime.MinValue;
                long fileLen = 0;
                lock (CoreLifecycleEngine.SettingsXmlLock)
                {
                    if (!File.Exists(settingsPath)) return;

                    var fi = new FileInfo(settingsPath);
                    if (!forceOverwrite &&
                        fi.LastWriteTimeUtc == _lastSettingsXmlWriteUtc &&
                        fi.Length == _lastSettingsXmlLength)
                    {
                        return;
                    }

                    writeUtc = fi.LastWriteTimeUtc;
                    fileLen = fi.Length;
                    xmlContent = ReadFileSharedUtf8(settingsPath);
                }
                if (string.IsNullOrWhiteSpace(xmlContent)) return;

                var doc = CoreLifecycleEngine.CreateSafeXmlDocument();
                doc.LoadXml(xmlContent);
                _lastSettingsXmlWriteUtc = writeUtc;
                _lastSettingsXmlLength = fileLen;

                XmlNode node = (doc.DocumentElement != null) ? doc.DocumentElement.SelectSingleNode("NativeUrl") : null;
                string natUrl = (node != null) ? (node.InnerText ?? "").Trim() : "";
                ApplyDiskUrlToTextBox(TxtNativeUrl, natUrl, ref _syncedNativeUrl, PlaceholderNativeUrl, forceOverwrite);
            }
            catch { }
        }

        public void SyncAllFilesFromDisk(bool forceOverwrite)
        {
            SyncSubscriptionUrlsFromDisk(forceOverwrite);
            SyncNativeSettingsFromDisk(forceOverwrite);
            RefreshCustomNodesBadge();
        }

        public void InvalidatePortCache()
        {
            _cachedProxyPort = null;
            _cachedWebUiPort = null;
        }

        public void SyncAllSystemToggles()
        {
            if (!_uiInitialized) return;
            if (ToggleTun != null)
            {
                try { SetToggleCheckedSilent(ToggleTun, ref _suppressTunChange, CoreLifecycleEngine.GetRealTunStatus()); }
                catch { }
            }
            if (ToggleAuto != null)
            {
                try
                {
                    SetToggleCheckedSilent(ToggleAuto, ref _suppressAutoChange, CoreLifecycleEngine.GetAutoStartStatus(true));
                    _lastAutoStartPollUtc = DateTime.UtcNow;
                }
                catch { }
            }
            if (ToggleUwp != null && Environment.OSVersion.Version >= new Version(6, 2))
            {
                try
                {
                    SetToggleCheckedSilent(ToggleUwp, ref _suppressUwpChange, CoreLifecycleEngine.GetUwpExemptStatus());
                    _lastUwpPollUtc = DateTime.UtcNow;
                }
                catch { }
            }
        }

        public void PollLiveStateAsync()
        {
            if (!_uiInitialized || _isActionProcessing || BlockFilter.Instance.Block) return;
            SyncAllFilesFromDisk(false);

            if (!this.Visible || Interlocked.CompareExchange(ref _livePollInFlight, 1, 0) != 0) return;

            bool checkUwp = (ToggleUwp != null && Environment.OSVersion.Version >= new Version(6, 2));
            DateTime nowUtc = DateTime.UtcNow;
            bool shouldPollAuto = (nowUtc - _lastAutoStartPollUtc).TotalSeconds >= 15.0;
            bool shouldPollUwp = checkUwp && (nowUtc - _lastUwpPollUtc).TotalSeconds >= 6.0;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    bool realAuto = false;
                    if (shouldPollAuto)
                    {
                        realAuto = CoreLifecycleEngine.GetAutoStartStatus(true);
                        _lastAutoStartPollUtc = DateTime.UtcNow;
                    }
                    bool realUwp = false;
                    if (shouldPollUwp)
                    {
                        realUwp = CoreLifecycleEngine.GetUwpExemptStatus();
                        _lastUwpPollUtc = DateTime.UtcNow;
                    }
                    bool realTun = CoreLifecycleEngine.GetRealTunStatus();

                    if (this.IsDisposed || !this.IsHandleCreated) return;
                    this.BeginInvoke((MethodInvoker)delegate
                    {
                        if (this.IsDisposed || !_uiInitialized || _isActionProcessing || BlockFilter.Instance.Block) return;
                        if (shouldPollAuto) SetToggleCheckedSilent(ToggleAuto, ref _suppressAutoChange, realAuto);
                        if (shouldPollUwp) SetToggleCheckedSilent(ToggleUwp, ref _suppressUwpChange, realUwp);
                        SetToggleCheckedSilent(ToggleTun, ref _suppressTunChange, realTun);
                    });
                }
                catch { }
                finally
                {
                    _livePollInFlight = 0;
                }
            });
        }

        private void LoadConfigData()
        {
            try
            {
                CoreLifecycleEngine.EnsureSettingsXml();
                SyncAllFilesFromDisk(true);
            }
            catch {}
        }

        private string CleanPlaceholder(string raw, string placeholder)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string trimmed = raw.Trim();
            if (trimmed == placeholder) return "";
            return trimmed;
        }

        private void SaveCustomSubscription()
        {
            if (string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase)) return;
            if (_isActionProcessing) return;
            _isActionProcessing = true;
            BtnSaveCustom.Text = "⏳ 保存生效中...\nSaving & Applying...";
            BtnSaveCustom.Enabled = false;
            BtnRestoreCustom.Enabled = false;
            Application.DoEvents();
            try
            {
                string v1 = CleanPlaceholder(TxtUrl1.Text, PlaceholderMainUrl);
                string v2 = CleanPlaceholder(TxtUrl2.Text, PlaceholderBackUrl);
                string v3 = CleanPlaceholder(TxtUrl3.Text, PlaceholderExtraUrl);

                bool needsReload;
                bool ok = CoreLifecycleEngine.SaveSubscriptionConfig(v1, v2, v3, out needsReload);
                if (ok)
                {
                    SyncSubscriptionUrlsFromDisk(true);
                    if (needsReload)
                    {
                        try { ProxyPreloadHelper.ResetAllCache(); } catch { }
                        if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
                        CenterMsgBox.Show(
                            this.FindForm(),
                            "增强订阅地址已保存并即时生效！\n\nURLs saved and applied successfully!",
                            "成功 / Success",
                            MsgBoxButtonsType.OK,
                            MsgBoxIconType.Information);
                    }
                    else
                    {
                        CenterMsgBox.Show(
                            this.FindForm(),
                            "订阅地址已保存，将在启动代理时生效。\n\nConfiguration saved successfully!",
                            "成功 / Success",
                            MsgBoxButtonsType.OK,
                            MsgBoxIconType.Information);
                    }
                }
                else
                {
                    CenterMsgBox.Show(
                        this.FindForm(),
                        "保存订阅配置失败，请检查 config.yaml 是否存在。\nFailed to save subscription URLs; please check whether config.yaml exists.",
                        "错误 / Error",
                        MsgBoxButtonsType.OK,
                        MsgBoxIconType.Error);
                }
            }
            catch (Exception ex)
            {
                CenterMsgBox.Show(
                    this.FindForm(),
                    "保存配置失败：\nFailed to save configuration:\n\n" + ex.Message,
                    "错误 / Error",
                    MsgBoxButtonsType.OK,
                    MsgBoxIconType.Error);
            }
            finally
            {
                BtnSaveCustom.Text = "✅ 保存地址\nSave URLs";
                BtnSaveCustom.Enabled = true;
                BtnRestoreCustom.Enabled = true;
                _isActionProcessing = false;
                UpdatePanelStates();
            }
        }

        private void RestoreDefaultConfig()
        {
            if (string.Equals(ConfigManager.GetRunMode(), "native", StringComparison.OrdinalIgnoreCase)) return;
            if (_isActionProcessing) return;
            DialogResult res = CenterMsgBox.Show(
                this.FindForm(),
                "确定要将 config.yaml 恢复为初始默认配置吗？\n当前的自定义配置将被覆盖！\n\nAre you sure you want to restore config.yaml to default?\nYour current custom configuration will be overwritten!",
                "恢复默认配置 / Restore Default Config",
                MsgBoxButtonsType.OKCancel,
                MsgBoxIconType.Warning);

            if (res == DialogResult.OK)
            {
                _isActionProcessing = true;
                BtnRestoreCustom.Text = "⏳ 恢复中...\nRestoring...";
                BtnRestoreCustom.Enabled = false;
                BtnSaveCustom.Enabled = false;
                Application.DoEvents();
                try
                {
                    string defPath = Path.Combine(ConfigManager.AppBaseDir, @"config\default.yaml");
                    if (File.Exists(defPath))
                    {
                        File.Copy(defPath, ConfigManager.ConfigYamlPath, true);
                        LoadConfigData();
                        bool tunEnabled = CoreLifecycleEngine.GetRealTunStatus();
                        _suppressTunChange = true;
                        ToggleTun.Checked = tunEnabled;
                        _suppressTunChange = false;

                        if (CoreLifecycleEngine.IsCoreRunning() && ConfigManager.GetRunMode() != "native")
                        {
                            CoreLifecycleEngine.SetSystemProxy(!tunEnabled);
                            string err;
                            CoreLifecycleEngine.ReloadCoreConfig(ConfigManager.ConfigYamlPath, out err);
                            try { ProxyPreloadHelper.ResetAllCache(); } catch { }
                            if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
                        }
                        CenterMsgBox.Show(
                            this.FindForm(),
                            "已成功恢复初始默认配置！\n\nConfiguration restored to default successfully!",
                            "成功 / Success",
                            MsgBoxButtonsType.OK,
                            MsgBoxIconType.Information);
                    }
                    else
                    {
                        CenterMsgBox.Show(
                            this.FindForm(),
                            "未找到初始默认配置文件 (default.yaml)！\n\nDefault configuration file (default.yaml) not found!",
                            "错误 / Error",
                            MsgBoxButtonsType.OK,
                            MsgBoxIconType.Error);
                    }
                }
                finally
                {
                    BtnRestoreCustom.Text = "↩ 还原\nRestore";
                    BtnRestoreCustom.Enabled = true;
                    BtnSaveCustom.Enabled = true;
                    _isActionProcessing = false;
                    UpdatePanelStates();
                }
            }
        }

        private byte[] DownloadWithStrategy(string url, WebProxy proxy)
        {
            using (WebClient wc = new WebClient())
            {
                wc.Proxy = proxy;
                wc.Headers.Add("User-Agent", "FlClash/v1.0.0 clash-verge clash-meta/alpha");
                return wc.DownloadData(url);
            }
        }

        private static bool IsValidHttpUrl(string url)
        {
            Uri parsed;
            return Uri.TryCreate(url, UriKind.Absolute, out parsed) &&
                   (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps);
        }

        private string GetCleanNativeUrlInput()
        {
            string raw = (TxtNativeUrl != null) ? TxtNativeUrl.Text : "";
            string url = CleanPlaceholder(raw, PlaceholderNativeUrl);
            if (url == "请输入原生订阅地址（Enter Original URL）" ||
                url == "请输入原生订阅链接 (Enter Native URL)" ||
                url == "请输入订阅地址")
            {
                return "";
            }
            return url;
        }

        private void PullNativeConfig()
        {
            string url = GetCleanNativeUrlInput();
            if (string.IsNullOrEmpty(url))
            {
                CenterMsgBox.Show(
                    this.FindForm(),
                    "原生订阅地址不能为空！\n\nURL cannot be empty!",
                    "提示 / Notice",
                    MsgBoxButtonsType.OK,
                    MsgBoxIconType.Warning);
                return;
            }
            if (!IsValidHttpUrl(url))
            {
                CenterMsgBox.Show(
                    this.FindForm(),
                    "请输入有效的 http:// 或 https:// 订阅地址！\n\nPlease enter a valid http/https URL!",
                    "提示 / Notice",
                    MsgBoxButtonsType.OK,
                    MsgBoxIconType.Warning);
                return;
            }
            if (_isActionProcessing) return;
            _isActionProcessing = true;
            BtnNatPull.Text = "⏳ 下载并校验中...\nDownloading...";
            BtnNatPull.Enabled = false;
            bool currentTun = (ToggleTun != null && ToggleTun.Checked);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = false;
                string errMsg = "";
                string stagingPath = ConfigManager.OriginalYamlPath + ".staging.tmp";
                try
                {
                    int proxyPort = CoreLifecycleEngine.GetConfiguredProxyPort();
                    if (proxyPort <= 0) proxyPort = 7890;
                    WebProxy localProxy = new WebProxy("127.0.0.1", proxyPort);
                    WebProxy[] strategies = CoreLifecycleEngine.IsCoreRunning()
                        ? new WebProxy[] { localProxy, null }
                        : new WebProxy[] { null, localProxy };

                    byte[] rawBytes = null;
                    Exception lastEx = null;
                    for (int i = 0; i < strategies.Length; i++)
                    {
                        try
                        {
                            byte[] candidate = DownloadWithStrategy(url, strategies[i]);
                            if (candidate != null && candidate.Length >= 20)
                            {
                                rawBytes = candidate;
                                lastEx = null;
                                break;
                            }
                        }
                        catch (Exception ex)
                        {
                            lastEx = ex;
                        }
                    }

                    if (rawBytes == null || rawBytes.Length < 20)
                    {
                        throw (lastEx != null ? lastEx : new Exception("下载的配置内容为空或无效。\nDownloaded configuration content is empty or invalid."));
                    }

                    string rawText = Encoding.UTF8.GetString(rawBytes).TrimStart('\uFEFF');
                    string valErr;
                    if (!CoreLifecycleEngine.ValidateNativeClashYaml(rawText, out valErr))
                    {
                        throw new Exception(valErr);
                    }
                    string natContent = CoreLifecycleEngine.SanitizeNativeClashYaml(rawText);

                    string uiHeader = CoreLifecycleEngine.GetOriginalUiBlock();
                    string merged = uiHeader + "\r\n" + natContent.TrimEnd();
                    merged = CoreLifecycleEngine.UpdateYamlTunEnable(merged, currentTun, ConfigManager.SettingsPath);

                    // Stage and validate with `clash-amd64 -t` before replacing existing original.yaml.
                    File.WriteAllText(stagingPath, merged, new UTF8Encoding(false));
                    string coreTestErr;
                    if (!CoreLifecycleEngine.TestYamlConfigWithCore(stagingPath, out coreTestErr))
                    {
                        throw new Exception("配置未能通过 mihomo -t 内核校验：\nConfiguration failed mihomo -t validation:\n\n" + coreTestErr);
                    }

                    File.Copy(stagingPath, ConfigManager.OriginalYamlPath, true);
                    CoreLifecycleEngine.SetNativeUrl(url);
                    ok = true;
                }
                catch (Exception ex)
                {
                    errMsg = CoreLifecycleEngine.FormatHttpError(ex);
                }
                finally
                {
                    try { if (File.Exists(stagingPath)) File.Delete(stagingPath); } catch { }
                }

                if (this.IsDisposed || !this.IsHandleCreated) return;
                this.BeginInvoke((MethodInvoker)delegate
                {
                    BtnNatPull.Text = "⬇ 下载原生配置\nDownload Config";
                    BtnNatPull.Enabled = true;
                    _isActionProcessing = false;
                    if (ok)
                    {
                        _cachedProxyPort = null;
                        _cachedWebUiPort = null;
                        SyncAllFilesFromDisk(false);
                        if (CoreLifecycleEngine.IsCoreRunning() && ConfigManager.GetRunMode() == "native")
                        {
                            string err;
                            CoreLifecycleEngine.ReloadCoreConfig(ConfigManager.OriginalYamlPath, out err);
                            try { ProxyPreloadHelper.ResetAllCache(); } catch { }
                            if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
                        }
                        CenterMsgBox.Show(
                            this.FindForm(),
                            "原生配置已下载并通过 mihomo -t 校验，已保存至 original.yaml！\n切换至原生模式时即可直接使用。\n\nOriginal configuration downloaded, verified, and saved!",
                            "下载成功 / Download Succeeded",
                            MsgBoxButtonsType.OK,
                            MsgBoxIconType.Information);
                    }
                    else
                    {
                        CenterMsgBox.Show(
                            this.FindForm(),
                            "下载或校验原生配置失败：\nFailed to download or verify original config:\n\n" + errMsg,
                            "下载失败 / Download Failed",
                            MsgBoxButtonsType.OK,
                            MsgBoxIconType.Error);
                    }
                });
            });
        }

        private bool EnsureNoIpv4ForwardingConflictForTun()
        {
            var conflicts = CoreLifecycleEngine.DetectConflictingIpv4ForwardingInterfaces();
            if (conflicts == null || conflicts.Count == 0)
            {
                return true;
            }

            var nameList = new System.Collections.Generic.List<string>();
            for (int i = 0; i < conflicts.Count; i++)
            {
                nameList.Add(conflicts[i].Value);
            }
            string ifaceText = string.Join(", ", nameList.ToArray());

            bool prevProcessing = _isActionProcessing;
            _isActionProcessing = true;
            try
            {
                Form host = this.FindForm();
                if (host != null && !host.Visible)
                {
                    host.Show();
                    host.WindowState = FormWindowState.Normal;
                    host.Activate();
                }

                DialogResult res = CenterMsgBox.Show(
                    host,
                    "检测到以下网络接口开启了 IPv4 转发（Forwarding）：\n" + ifaceText +
                    "\n\n该状态常见于 OPPO O+ 互联、移动热点或虚拟网卡残留。直接开启 TUN 会触发路由自环，导致全网断流及控制面板卡顿。\n\n是否立即自动关闭这些接口的 IPv4 转发并继续开启 TUN？\n\n" +
                    "Detected IPv4 Forwarding enabled on:\n" + ifaceText +
                    "\n\nEnabling TUN now will cause a routing loop. Disable IPv4 Forwarding on these interfaces automatically and continue?",
                    "TUN 路由冲突提醒 / TUN Forwarding Conflict",
                    MsgBoxButtonsType.OKCancel,
                    MsgBoxIconType.Warning);

                if (res != DialogResult.OK)
                {
                    return false;
                }

                string errDetail;
                if (!CoreLifecycleEngine.DisableIpv4Forwarding(conflicts, out errDetail))
                {
                    CenterMsgBox.Show(
                        host,
                        "自动关闭 IPv4 转发失败（请确认以管理员身份运行）：\nFailed to disable IPv4 Forwarding:\n\n" + errDetail,
                        "操作失败 / Operation Failed",
                        MsgBoxButtonsType.OK,
                        MsgBoxIconType.Error);
                    return false;
                }

                return true;
            }
            finally
            {
                _isActionProcessing = prevProcessing;
            }
        }

        public void StartService()
        {
            if (_isActionProcessing) return;
            if (CoreLifecycleEngine.IsTunConfiguredForNextStart() && !EnsureNoIpv4ForwardingConflictForTun())
            {
                return;
            }
            _isActionProcessing = true;
            BtnGlobalStart.Enabled = false;
            LblServiceStatus.StatusColor = Theme.ColorRestart;
            LblServiceStatus.Text = "正在启动 (Starting)";
            try { ProxyPreloadHelper.ResetAllCache(); } catch { }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                string startErr;
                bool started = CoreLifecycleEngine.StartCoreProcess(out startErr);
                if (started)
                {
                    CoreLifecycleEngine.SetSystemProxy(!CoreLifecycleEngine.GetRealTunStatus());
                    try { ProxyPreloadHelper.ResetAllCache(); } catch { }
                }
                if (this.IsDisposed || !this.IsHandleCreated) return;
                this.BeginInvoke((MethodInvoker)delegate
                {
                    BtnGlobalStart.Enabled = true;
                    _isActionProcessing = false;
                    if (!started && !string.IsNullOrEmpty(startErr))
                    {
                        CoreCompatibilityResult compat = CoreLifecycleEngine.CheckCoreCpuCompatibility(false);
                        if (compat != null && !compat.IsCompatible)
                        {
                            FormMain.ShowCoreIncompatibleDialog(this.FindForm(), compat);
                        }
                        else
                        {
                            CenterMsgBox.Show(
                                this.FindForm(),
                                "代理核心未能成功启动：\nFailed to start proxy core:\n\n" + startErr,
                                "启动失败 / Start Failed",
                                MsgBoxButtonsType.OK,
                                MsgBoxIconType.Error);
                        }
                    }
                    UpdateCoreStatusUI();
                    if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
                });
            });
        }

        public void StopServiceSilent()
        {
            string unusedErr;
            StopServiceSilent(out unusedErr);
        }

        public bool StopServiceSilent(out string errorDetail)
        {
            errorDetail = "";
            bool ok = true;
            try { CoreLifecycleEngine.SetSystemProxy(false); } catch { }
            try { ok = CoreLifecycleEngine.TryStopCoreProcess(out errorDetail); }
            catch (Exception ex) { ok = false; errorDetail = ex.Message; }
            try { ProxyPreloadHelper.ResetAllCache(); } catch { }
            return ok;
        }

        public void StopService()
        {
            if (_isActionProcessing) return;
            _isActionProcessing = true;
            BtnGlobalStop.Enabled = false;
            LblServiceStatus.StatusColor = Theme.ColorRestart;
            LblServiceStatus.Text = "正在停止 (Stopping)";

            ThreadPool.QueueUserWorkItem(_ =>
            {
                string stopErr;
                bool stopped = StopServiceSilent(out stopErr);
                if (this.IsDisposed || !this.IsHandleCreated) return;
                this.BeginInvoke((MethodInvoker)delegate
                {
                    BtnGlobalStop.Enabled = true;
                    _isActionProcessing = false;
                    if (!stopped)
                    {
                        CenterMsgBox.Show(
                            this.FindForm(),
                            "未能完全停止代理核心进程：\nFailed to fully stop proxy core:\n\n" +
                            (string.IsNullOrEmpty(stopErr) ? "Core process did not confirm exit." : stopErr) +
                            "\n\n请检查任务管理器中是否仍有残留的 clash-amd64.exe。",
                            "停止警告 / Stop Warning",
                            MsgBoxButtonsType.OK,
                            MsgBoxIconType.Warning);
                    }
                    UpdateCoreStatusUI();
                    if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
                });
            });
        }

        public void RestartService()
        {
            RestartServiceAsync(false);
        }

        private void RestartServiceAsync(bool lockModeAndTunSwitches)
        {
            if (_isActionProcessing) return;
            _isActionProcessing = true;
            if (lockModeAndTunSwitches)
            {
                ToggleSwitch.GlobalLocked = true;
                SegmentedModeSwitch.GlobalLocked = true;
            }
            BtnGlobalRestart.Enabled = false;
            BtnGlobalStop.Enabled = false;
            LblServiceStatus.StatusColor = Theme.ColorRestart;
            LblServiceStatus.Text = "正在重启 (Restarting)";
            try { ProxyPreloadHelper.ResetAllCache(); } catch { }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                CoreLifecycleEngine.SetSystemProxy(false);
                CoreLifecycleEngine.StopCoreProcess(true);
                Thread.Sleep(250);
                string startErr;
                bool started = CoreLifecycleEngine.StartCoreProcess(out startErr);
                if (started)
                {
                    CoreLifecycleEngine.SetSystemProxy(!CoreLifecycleEngine.GetRealTunStatus());
                    try { ProxyPreloadHelper.ResetAllCache(); } catch { }
                }
                if (this.IsDisposed || !this.IsHandleCreated) return;
                this.BeginInvoke((MethodInvoker)delegate
                {
                    BtnGlobalRestart.Enabled = true;
                    BtnGlobalStop.Enabled = true;
                    if (lockModeAndTunSwitches)
                    {
                        _suppressModeChange = true;
                        ToggleMode.Checked = (ConfigManager.GetRunMode() == "native");
                        UpdatePanelStates();
                        _suppressModeChange = false;
                        ToggleSwitch.GlobalLocked = false;
                        SegmentedModeSwitch.GlobalLocked = false;
                    }
                    _isActionProcessing = false;
                    if (!started && !string.IsNullOrEmpty(startErr))
                    {
                        CoreCompatibilityResult compat = CoreLifecycleEngine.CheckCoreCpuCompatibility(false);
                        if (compat != null && !compat.IsCompatible)
                        {
                            FormMain.ShowCoreIncompatibleDialog(this.FindForm(), compat);
                        }
                        else
                        {
                            CenterMsgBox.Show(
                                this.FindForm(),
                                (lockModeAndTunSwitches ? "代理核心未能成功启动：\nFailed to start proxy core:\n\n" : "代理核心未能成功重启：\nFailed to restart proxy core:\n\n") + startErr,
                                lockModeAndTunSwitches ? "启动失败 / Start Failed" : "重启失败 / Restart Failed",
                                MsgBoxButtonsType.OK,
                                MsgBoxIconType.Error);
                        }
                    }
                    UpdateCoreStatusUI();
                    if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
                });
            });
        }

        public void UpdateCoreStatusUI()
        {
            if (_isActionProcessing) return;

            int ownCorePid;
            long ownCoreWorkingSet;
            bool running = CoreLifecycleEngine.TryGetOwnCoreMetrics(out ownCorePid, out ownCoreWorkingSet);

            if (running)
            {
                LblServiceStatus.StatusColor = Theme.ColorStart;
                LblServiceStatus.Text = "已启动 (Started)";
                PnlGlobalSS.StatusColor = Theme.ColorStart;
                PnlGlobalSS.StatusText = "● 已启动 (Started)";
                BtnGlobalStart.Visible = false;
                BtnGlobalRestart.Visible = true;
                BtnGlobalStop.Visible = true;
            }
            else
            {
                LblServiceStatus.StatusColor = Theme.ColorStop;
                LblServiceStatus.Text = "已停止 (Stopped)";
                PnlGlobalSS.StatusColor = Theme.ColorStop;
                PnlGlobalSS.StatusText = "● 已停止 (Stopped)";
                BtnGlobalStart.Visible = true;
                BtnGlobalRestart.Visible = false;
                BtnGlobalStop.Visible = false;
            }

            // 端口解析与进程实时监控数据更新
            string proxyPort = "--";
            string webuiPort = "--";
            if (running)
            {
                if (string.IsNullOrEmpty(_cachedProxyPort) || string.IsNullOrEmpty(_cachedWebUiPort))
                {
                    _cachedProxyPort = CoreLifecycleEngine.GetConfiguredProxyPort().ToString();
                    _cachedWebUiPort = CoreLifecycleEngine.GetConfiguredControllerPort().ToString();
                    if (string.IsNullOrEmpty(_cachedProxyPort) || _cachedProxyPort == "0") _cachedProxyPort = "7890";
                    if (string.IsNullOrEmpty(_cachedWebUiPort) || _cachedWebUiPort == "0") _cachedWebUiPort = "9090";
                }
                proxyPort = _cachedProxyPort;
                webuiPort = _cachedWebUiPort;
            }
            else
            {
                _cachedProxyPort = null;
                _cachedWebUiPort = null;
            }

            string panelPid = "--";
            string panelMem = "--";
            try
            {
                using (Process cur = Process.GetCurrentProcess())
                {
                    panelPid = cur.Id.ToString();
                    long mb = (long)Math.Round(cur.WorkingSet64 / 1048576.0);
                    if (mb > 65 && (DateTime.UtcNow - _lastMemTrimTime).TotalSeconds >= 15)
                    {
                        _lastMemTrimTime = DateTime.UtcNow;
                        Win32.TrimMemory();
                        cur.Refresh();
                        mb = (long)Math.Round(cur.WorkingSet64 / 1048576.0);
                    }
                    panelMem = mb + "MB";
                }
            }
            catch {}

            string corePid = "--";
            string coreMem = "--";
            if (running && ownCorePid > 0)
            {
                corePid = ownCorePid.ToString();
                if (ownCoreWorkingSet > 0)
                {
                    long cmb = (long)Math.Round(ownCoreWorkingSet / 1048576.0);
                    coreMem = cmb + "MB";
                }
            }

            bool changed = (LblServiceStatus.ProxyPort != proxyPort) ||
                           (LblServiceStatus.WebUiPort != webuiPort) ||
                           (LblServiceStatus.PanelPid != panelPid) ||
                           (LblServiceStatus.PanelMem != panelMem) ||
                           (LblServiceStatus.CorePid != corePid) ||
                           (LblServiceStatus.CoreMem != coreMem);

            if (changed || running != LblServiceStatus.ShowMetrics)
            {
                LblServiceStatus.ProxyPort = proxyPort;
                LblServiceStatus.WebUiPort = webuiPort;
                LblServiceStatus.PanelPid = panelPid;
                LblServiceStatus.PanelMem = panelMem;
                LblServiceStatus.CorePid = corePid;
                LblServiceStatus.CoreMem = coreMem;
                LblServiceStatus.Invalidate();
            }
        }
    }
}
