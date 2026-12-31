using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
    public enum UpdateInstallMode
    {
        Cancel = 0,
        PanelOnly = 1,
        FullBundle = 2
    }

    public sealed class DownloadRoute
    {
        public string Url { get; set; }
        public string Label { get; set; }
        public string ProxyAddress { get; set; }
        public bool ForceDirect { get; set; }
    }

    public enum ReleaseArchVariant
    {
        StandardX64 = 0,
        CompatibleX64 = 1,
        Arm64 = 2
    }

    public sealed class ChangelogInlineRun
    {
        public string Kind { get; set; }
        public string Text { get; set; }
    }

    public sealed class ChangelogBlock
    {
        public string Type { get; set; }
        public int Level { get; set; }
        public List<ChangelogInlineRun> Runs { get; set; }
    }

    public class UpdateCheckResult
    {
        public bool Success { get; set; }
        public bool HasNewVersion { get; set; }
        public bool PreferCompatible { get; set; }
        public ReleaseArchVariant TargetVariant { get; set; }
        public string LatestVersion { get; set; }
        public string Changelog { get; set; }
        public string DownloadUrl { get; set; }
        public string ExpectedSha256 { get; set; }
        public long AssetSize { get; set; }
        public string PanelDownloadUrl { get; set; }
        public string PanelExpectedSha256 { get; set; }
        public long PanelAssetSize { get; set; }
        public bool CanUsePanelUpdate { get; set; }
        public string ErrorMessage { get; set; }
        public int HttpStatusCode { get; set; }
    }

    public static class UpdateService
    {
        public const string CurrentVersion = "v1.0.7";
        private const string DefaultUpdateApiUrl = "https://api.github.com/repos/cyuumi/dekisugiwin/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/cyuumi/dekisugiwin/releases/latest";

        private const double SlowSwitchWarmupSec = 6.0;
        private const double SlowSwitchMinBytesPerSec = 81920.0; // 80 KB/s
        private const double SlowSwitchSkipRatio = 0.85;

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
                if (Win32.IsHostArm64()) return false;
            }
            catch { }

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

        public static ReleaseArchVariant ResolvePreferredPackageVariant()
        {
            try
            {
                if (Win32.IsHostArm64()) return ReleaseArchVariant.Arm64;
            }
            catch { }

            if (ShouldPreferCompatiblePackage()) return ReleaseArchVariant.CompatibleX64;
            return ReleaseArchVariant.StandardX64;
        }

        public static void SelectReleaseAssetsForVariant(
            ArrayList assets,
            ReleaseArchVariant targetVariant,
            out Dictionary<string, object> fullAsset,
            out Dictionary<string, object> panelAsset)
        {
            fullAsset = null;
            panelAsset = null;
            if (assets == null || assets.Count == 0) return;

            var panelZips = new List<Dictionary<string, object>>();
            var arm64Zips = new List<Dictionary<string, object>>();
            var compatZips = new List<Dictionary<string, object>>();
            var stdZips = new List<Dictionary<string, object>>();
            Regex panelRx = new Regex(@"(?:^|[-_.])(panel|lite|light)(?:[-_.]|$)", RegexOptions.IgnoreCase);
            Regex arm64Rx = new Regex(@"(?:^|[-_.])(arm64|aarch64)(?:[-_.]|$)", RegexOptions.IgnoreCase);
            Regex compatRx = new Regex(@"(?:^|[-_.])(compatible|compat|no[-_]?avx\d*|win7)(?:[-_.]|$)", RegexOptions.IgnoreCase);

            foreach (object obj in assets)
            {
                var asset = obj as Dictionary<string, object>;
                if (asset == null || !asset.ContainsKey("name") || asset["name"] == null) continue;
                string name = asset["name"].ToString();
                if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;

                string baseName = Path.GetFileNameWithoutExtension(name);
                if (panelRx.IsMatch(baseName))
                {
                    panelZips.Add(asset);
                }
                else if (arm64Rx.IsMatch(baseName))
                {
                    arm64Zips.Add(asset);
                }
                else if (compatRx.IsMatch(baseName))
                {
                    compatZips.Add(asset);
                }
                else
                {
                    stdZips.Add(asset);
                }
            }

            if (panelZips.Count > 0) panelAsset = panelZips[0];
            if (targetVariant == ReleaseArchVariant.Arm64)
            {
                fullAsset = arm64Zips.Count > 0 ? arm64Zips[0] : null;
            }
            else if (targetVariant == ReleaseArchVariant.CompatibleX64)
            {
                fullAsset = compatZips.Count > 0 ? compatZips[0] : null;
            }
            else
            {
                fullAsset = stdZips.Count > 0 ? stdZips[0] : null;
            }
        }

        public static void SelectReleaseAssets(
            ArrayList assets,
            bool preferCompatible,
            out Dictionary<string, object> fullAsset,
            out Dictionary<string, object> panelAsset)
        {
            SelectReleaseAssetsForVariant(
                assets,
                preferCompatible ? ReleaseArchVariant.CompatibleX64 : ReleaseArchVariant.StandardX64,
                out fullAsset,
                out panelAsset);
        }

        private static Dictionary<string, object> SelectReleaseZipAsset(ArrayList assets, bool preferCompatible)
        {
            Dictionary<string, object> fullAsset;
            Dictionary<string, object> panelAsset;
            SelectReleaseAssets(assets, preferCompatible, out fullAsset, out panelAsset);
            return fullAsset;
        }

        private static long ParseAssetSize(Dictionary<string, object> asset)
        {
            if (asset == null || !asset.ContainsKey("size") || asset["size"] == null) return 0;
            try
            {
                return Convert.ToInt64(asset["size"]);
            }
            catch
            {
                long val;
                if (long.TryParse(asset["size"].ToString(), out val)) return val;
                return 0;
            }
        }

        private static string GetAssetDownloadUrl(Dictionary<string, object> asset)
        {
            if (asset != null && asset.ContainsKey("browser_download_url") && asset["browser_download_url"] != null)
            {
                return asset["browser_download_url"].ToString();
            }
            return "";
        }

        private static bool CanUseLocalPanelUpdate(string panelUrl, string panelSha)
        {
            if (string.IsNullOrEmpty(panelUrl)) return false;
            if (!Regex.IsMatch((panelSha ?? "").Trim(), @"^[0-9a-fA-F]{64}$")) return false;
            try
            {
                string clashPath = CoreLifecycleEngine.ClashPath;
                if (string.IsNullOrEmpty(clashPath) || !File.Exists(clashPath)) return false;
                if (new FileInfo(clashPath).Length <= 102400) return false;

                string zashIndex = Path.Combine(CoreLifecycleEngine.ConfigDir, @"Web\Zash\index.html");
                if (!File.Exists(zashIndex)) return false;

                CoreCompatibilityResult compat = CoreLifecycleEngine.CheckCoreCpuCompatibility(false);
                if (compat != null && !compat.IsCompatible) return false;

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void EnsureTls12()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
            }
            catch (Exception ex)
            {
                AppLogger.Error("UpdateService.EnsureTls12", ex);
            }
        }

        private static string ResolveActiveLocalProxyAddress()
        {
            try
            {
                if (!CoreLifecycleEngine.IsCoreRunning()) return "";
                int port = CoreLifecycleEngine.GetConfiguredProxyPort();
                if (port <= 0 || port > 65535) return "";

                using (TcpClient tcp = new TcpClient())
                {
                    IAsyncResult ar = tcp.BeginConnect("127.0.0.1", port, null, null);
                    bool connected = ar.AsyncWaitHandle.WaitOne(250, false);
                    if (connected && tcp.Connected)
                    {
                        try { tcp.EndConnect(ar); } catch { }
                        return "http://127.0.0.1:" + port;
                    }
                    try { tcp.Close(); } catch { }
                }
            }
            catch { }
            return "";
        }

        private static string ExtractProxyHostPort(string proxyAddress)
        {
            if (string.IsNullOrWhiteSpace(proxyAddress)) return "";
            try
            {
                Uri uri = new Uri(proxyAddress);
                return uri.Host + ":" + uri.Port;
            }
            catch
            {
                return proxyAddress;
            }
        }

        public static List<DownloadRoute> BuildDownloadRoutes(string downloadUrl, string expectedSha256, string localProxyAddress)
        {
            var routes = new List<DownloadRoute>();
            if (string.IsNullOrWhiteSpace(downloadUrl)) return routes;

            if (downloadUrl.Contains("127.0.0.1") || downloadUrl.Contains("localhost"))
            {
                routes.Add(new DownloadRoute
                {
                    Url = downloadUrl,
                    Label = "本地直连 / Local Direct",
                    ProxyAddress = "",
                    ForceDirect = true
                });
                return routes;
            }

            bool hasLocalProxy = !string.IsNullOrWhiteSpace(localProxyAddress);
            string proxyHostPort = hasLocalProxy ? ExtractProxyHostPort(localProxyAddress) : "";

            if (hasLocalProxy)
            {
                routes.Add(new DownloadRoute
                {
                    Url = downloadUrl,
                    Label = "本地代理 / Proxy " + proxyHostPort,
                    ProxyAddress = localProxyAddress,
                    ForceDirect = false
                });
            }

            routes.Add(new DownloadRoute
            {
                Url = downloadUrl,
                Label = "直连或系统代理 / Direct / SysProxy",
                ProxyAddress = "",
                ForceDirect = false
            });

            if (!string.IsNullOrWhiteSpace(expectedSha256) && !downloadUrl.Contains("ghfast.top"))
            {
                string mirrorUrl = "https://ghfast.top/" + downloadUrl;
                routes.Add(new DownloadRoute
                {
                    Url = mirrorUrl,
                    Label = "镜像直连 / Mirror Direct",
                    ProxyAddress = "",
                    ForceDirect = true
                });
                if (hasLocalProxy)
                {
                    routes.Add(new DownloadRoute
                    {
                        Url = mirrorUrl,
                        Label = "镜像代理 / Mirror Proxy " + proxyHostPort,
                        ProxyAddress = localProxyAddress,
                        ForceDirect = false
                    });
                }
            }

            return routes;
        }

        public static bool ShouldTriggerSlowSpeedSwitch(
            double elapsedSec,
            double windowBytesPerSec,
            long totalRead,
            long totalBytes,
            bool hasMoreRoutes)
        {
            if (!hasMoreRoutes) return false;
            if (elapsedSec < SlowSwitchWarmupSec) return false;
            if (totalBytes > 0 && ((double)totalRead / (double)totalBytes) >= SlowSwitchSkipRatio) return false;
            return windowBytesPerSec < SlowSwitchMinBytesPerSec;
        }

        private static string TryDownloadStringWithFallback(string url, int timeoutMs)
        {
            EnsureTls12();
            bool isLoopback = url.Contains("127.0.0.1") || url.Contains("localhost");
            var candidates = new List<DownloadRoute>();
            if (isLoopback)
            {
                candidates.Add(new DownloadRoute { Url = url, ForceDirect = true, ProxyAddress = "" });
            }
            else
            {
                string localProxy = ResolveActiveLocalProxyAddress();
                if (!string.IsNullOrEmpty(localProxy))
                {
                    candidates.Add(new DownloadRoute { Url = url, ForceDirect = false, ProxyAddress = localProxy });
                }
                candidates.Add(new DownloadRoute { Url = url, ForceDirect = false, ProxyAddress = "" });
            }

            Exception lastEx = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                DownloadRoute rt = candidates[i];
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(rt.Url);
                    req.Method = "GET";
                    req.UserAgent = "dekisugiwin-client";
                    req.Timeout = timeoutMs;
                    req.ReadWriteTimeout = timeoutMs;
                    req.KeepAlive = true;
                    if (rt.ForceDirect)
                    {
                        req.Proxy = null;
                    }
                    else if (!string.IsNullOrEmpty(rt.ProxyAddress))
                    {
                        req.Proxy = new WebProxy(rt.ProxyAddress);
                    }

                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream st = resp.GetResponseStream())
                    using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                    {
                        return sr.ReadToEnd();
                    }
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    // HTTP error responses (403/404) come from origin itself; retrying won't help
                    WebException wex = ex as WebException;
                    if (wex != null && wex.Response != null)
                    {
                        throw;
                    }
                }
            }

            if (lastEx != null) throw lastEx;
            throw new WebException("Request failed: " + url);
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
            catch (Exception ex)
            {
                AppLogger.Error("UpdateService.ParseAssetDigest", ex);
            }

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
                            string dlUrl = GetAssetDownloadUrl(shaAsset);
                            if (!string.IsNullOrEmpty(dlUrl))
                            {
                                string txt = TryDownloadStringWithFallback(dlUrl, 12000);
                                Match m = Regex.Match(txt, @"\b([0-9a-f]{64})\b", RegexOptions.IgnoreCase);
                                if (m.Success) return m.Groups[1].Value;
                            }
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("UpdateService.FetchSha256Asset", ex);
            }

            return "";
        }

        private static string ComputeFileSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(fs);
                return BitConverter.ToString(hash).Replace("-", "");
            }
        }

        public static bool VerifyFileSha256(string path, string expected)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            string clean = (expected ?? "").Trim();
            if (!Regex.IsMatch(clean, @"^[0-9a-fA-F]{64}$")) return false;
            string actual = ComputeFileSha256(path);
            return string.Equals(actual, clean, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsValidPeFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            try
            {
                FileInfo fi = new FileInfo(path);
                if (fi.Length <= 102400) return false;
                byte[] hdr = new byte[2];
                using (FileStream fs = File.OpenRead(path))
                {
                    if (fs.Read(hdr, 0, 2) < 2) return false;
                }
                return hdr[0] == 0x4D && hdr[1] == 0x5A;
            }
            catch
            {
                return false;
            }
        }

        public static bool ReplaceFileSafelyWithRollback(string srcFile, string targetPath, bool isCritical, out string errorMsg)
        {
            errorMsg = "";
            if (string.IsNullOrWhiteSpace(srcFile) || !File.Exists(srcFile))
            {
                errorMsg = "源文件不存在 / Source file missing: " + (srcFile ?? "");
                return false;
            }
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                errorMsg = "目标路径为空 / Target path is empty.";
                return false;
            }

            string targetName = Path.GetFileName(targetPath);
            bool isKernelExe = string.Equals(targetName, "clash-amd64.exe", StringComparison.OrdinalIgnoreCase);
            if (isKernelExe && !IsValidPeFile(srcFile))
            {
                errorMsg = "更新包中的内核文件无效或损坏 / Core binary in package is invalid or corrupted: " + srcFile;
                return false;
            }

            long srcLen;
            string srcHash;
            try
            {
                srcLen = new FileInfo(srcFile).Length;
                srcHash = ComputeFileSha256(srcFile);
            }
            catch (Exception ex)
            {
                errorMsg = "读取源文件失败 / Failed to read source file: " + ex.Message;
                return false;
            }

            // Skip touching target if identical bytes are already in place
            if (File.Exists(targetPath))
            {
                try
                {
                    if (new FileInfo(targetPath).Length == srcLen)
                    {
                        string dstHash = ComputeFileSha256(targetPath);
                        if (string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
                catch { }
            }

            try
            {
                string parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                }
            }
            catch (Exception ex)
            {
                errorMsg = "创建目录失败 / Failed to create directory: " + ex.Message;
                return false;
            }

            string newPath = targetPath + ".new";
            string oldPath = targetPath + ".old";

            // Step 1: stage copy to .new with retries (handles transient AV scanning locks)
            Exception lastCopyEx = null;
            bool staged = false;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (File.Exists(newPath)) File.Delete(newPath);
                    File.Copy(srcFile, newPath, true);
                    if (new FileInfo(newPath).Length != srcLen)
                    {
                        throw new IOException("Staged file length mismatch.");
                    }
                    staged = true;
                    break;
                }
                catch (Exception ex)
                {
                    lastCopyEx = ex;
                    if (attempt < 4) Thread.Sleep(300);
                }
            }
            if (!staged)
            {
                try { if (File.Exists(newPath)) File.Delete(newPath); } catch { }
                errorMsg = "暂存新文件失败 / Failed to stage file (" + targetName + "): " + (lastCopyEx != null ? lastCopyEx.Message : "unknown");
                return false;
            }

            // Step 2: move existing target to .old (with retries)
            bool movedOld = false;
            if (File.Exists(targetPath))
            {
                Exception lastMoveOldEx = null;
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        if (File.Exists(oldPath)) File.Delete(oldPath);
                        File.Move(targetPath, oldPath);
                        movedOld = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        lastMoveOldEx = ex;
                        if (attempt < 4) Thread.Sleep(300);
                    }
                }
                if (!movedOld)
                {
                    try { if (File.Exists(newPath)) File.Delete(newPath); } catch { }
                    errorMsg = "备份旧文件失败 / Failed to backup existing file (" + targetName + "): " + (lastMoveOldEx != null ? lastMoveOldEx.Message : "unknown");
                    return false;
                }
            }

            // Step 3: promote .new to target, rolling back .old on ANY failure
            Exception lastPromoteEx = null;
            bool promoted = false;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    File.Move(newPath, targetPath);
                    promoted = true;
                    break;
                }
                catch (Exception ex)
                {
                    lastPromoteEx = ex;
                    if (attempt < 4) Thread.Sleep(300);
                }
            }

            if (!promoted)
            {
                try
                {
                    if (movedOld && !File.Exists(targetPath) && File.Exists(oldPath))
                    {
                        File.Move(oldPath, targetPath);
                    }
                }
                catch (Exception rbEx)
                {
                    AppLogger.Error("SelfUpdate.Rollback(" + targetName + ")", rbEx);
                }
                try { if (File.Exists(newPath)) File.Delete(newPath); } catch { }
                errorMsg = "替换目标文件失败（已尝试回滚） / Failed to replace file (rollback attempted) (" + targetName + "): " + (lastPromoteEx != null ? lastPromoteEx.Message : "unknown");
                return false;
            }

            // Note: keep non-critical/locked .old until next healthy startup cleanup;
            // delete .old immediately if unlocked and not critical exe
            if (movedOld && !isCritical)
            {
                try { if (File.Exists(oldPath)) File.Delete(oldPath); } catch { }
            }
            return true;
        }

        private static string FormatSizeMb(long bytes)
        {
            if (bytes <= 0) return "";
            double mb = bytes / (1024.0 * 1024.0);
            if (mb >= 10.0) return Math.Round(mb, 0).ToString("0") + " MB";
            if (mb >= 1.0) return Math.Round(mb, 1).ToString("0.0") + " MB";
            double kb = Math.Max(1.0, bytes / 1024.0);
            return Math.Round(kb, 0).ToString("0") + " KB";
        }

        private static string FormatSpeed(double bytesPerSec)
        {
            if (bytesPerSec <= 0) return "0 KB/s";
            if (bytesPerSec >= 1024.0 * 1024.0)
            {
                return (bytesPerSec / (1024.0 * 1024.0)).ToString("0.00") + " MB/s";
            }
            return Math.Max(1.0, bytesPerSec / 1024.0).ToString("0") + " KB/s";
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
                    string json = TryDownloadStringWithFallback(apiUrl, 12000);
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

                    ReleaseArchVariant targetVariant = ResolvePreferredPackageVariant();
                    Dictionary<string, object> fullAsset;
                    Dictionary<string, object> panelAsset;
                    SelectReleaseAssetsForVariant(assets, targetVariant, out fullAsset, out panelAsset);

                    res.Success = true;
                    res.LatestVersion = tag;
                    res.Changelog = body;
                    res.TargetVariant = targetVariant;
                    res.PreferCompatible = (targetVariant == ReleaseArchVariant.CompatibleX64);
                    res.DownloadUrl = GetAssetDownloadUrl(fullAsset);
                    res.ExpectedSha256 = fullAsset != null ? GetReleaseAssetSha256(assets, fullAsset) : "";
                    res.AssetSize = ParseAssetSize(fullAsset);

                    res.PanelDownloadUrl = GetAssetDownloadUrl(panelAsset);
                    res.PanelExpectedSha256 = panelAsset != null ? GetReleaseAssetSha256(assets, panelAsset) : "";
                    res.PanelAssetSize = ParseAssetSize(panelAsset);
                    res.CanUsePanelUpdate = CanUseLocalPanelUpdate(res.PanelDownloadUrl, res.PanelExpectedSha256);

                    res.HasNewVersion = TestIsNewerVersion(tag, CurrentVersion);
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

        private sealed class UpdateModeSwitch : Control
        {
            private int _selectedIndex = 0; // 0: PanelOnly, 1: FullBundle
            private int _hoverIndex = -1;
            private readonly string _leftText;
            private readonly string _rightText;
            private Font _font;

            public UpdateInstallMode SelectedMode
            {
                get { return _selectedIndex == 0 ? UpdateInstallMode.PanelOnly : UpdateInstallMode.FullBundle; }
            }

            public UpdateModeSwitch(string leftText, string rightText)
            {
                _leftText = leftText ?? "";
                _rightText = rightText ?? "";
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();
                this.Cursor = Cursors.Hand;
                this.Size = new Size(420, 32);
                _font = DpiFont.Get("Microsoft YaHei UI", 8.0f, FontStyle.Bold);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _font != null) { try { _font.Dispose(); } catch { } _font = null; }
                base.Dispose(disposing);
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
                int idx = e.X < (this.Width / 2) ? 0 : 1;
                if (idx != _hoverIndex) { _hoverIndex = idx; this.Invalidate(); }
                base.OnMouseMove(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                if (_hoverIndex != -1) { _hoverIndex = -1; this.Invalidate(); }
                base.OnMouseLeave(e);
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                if (this.Enabled && e.Button == MouseButtons.Left)
                {
                    int idx = e.X < (this.Width / 2) ? 0 : 1;
                    if (idx != _selectedIndex)
                    {
                        _selectedIndex = idx;
                        this.Invalidate();
                    }
                }
                base.OnMouseClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color parentBg = this.Parent != null ? this.Parent.BackColor : Theme.ColorBg;
                g.Clear(parentBg);

                RectangleF outer = new RectangleF(0.5f, 0.5f, this.Width - 2f, this.Height - 2f);
                using (GraphicsPath op = CreateRoundedRect(outer, 7f))
                using (SolidBrush bg = new SolidBrush(ColorTranslator.FromHtml("#EFECE4")))
                using (Pen bd = new Pen(ColorTranslator.FromHtml("#D5D0C3"), 1f))
                {
                    g.FillPath(bg, op);
                    g.DrawPath(bd, op);
                }

                float segW = (this.Width - 6f) / 2f;
                string[] labels = new string[] { _leftText, _rightText };
                for (int i = 0; i < 2; i++)
                {
                    float sx = 3f + i * segW;
                    RectangleF sr = new RectangleF(sx, 3f, segW, this.Height - 7f);
                    bool isSel = (_selectedIndex == i);
                    bool isHov = (_hoverIndex == i && !isSel);

                    if (isSel && sr.Width > 0f && sr.Height > 0f)
                    {
                        using (GraphicsPath sp = CreateRoundedRect(sr, 5f))
                        using (LinearGradientBrush sb = new LinearGradientBrush(sr, Theme.ColorSwitchTop, Theme.ColorSwitchBottom, LinearGradientMode.Vertical))
                        {
                            g.FillPath(sb, sp);
                        }
                    }
                    else if (isHov)
                    {
                        using (GraphicsPath sp = CreateRoundedRect(sr, 5f))
                        using (SolidBrush sb = new SolidBrush(ColorTranslator.FromHtml("#E3DFD4")))
                        {
                            g.FillPath(sb, sp);
                        }
                    }

                    Color fg = isSel ? Color.White : ColorTranslator.FromHtml("#52585E");
                    TextRenderer.DrawText(
                        g,
                        labels[i],
                        _font,
                        new Rectangle((int)sr.X, (int)sr.Y, (int)sr.Width, (int)sr.Height + 1),
                        fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                }
            }
        }

        private static readonly Regex ProvenanceSplitRx = new Regex(
            @"(?:(?:^|\n)[ \t]*---+[ \t]*\n+[ \t\n]*|(?<=\n)|^)#{1,6}[ \t]*Open-Source Build Provenance\b[\s\S]*$",
            RegexOptions.IgnoreCase);
        private static readonly Regex MdLinkRx = new Regex(@"\[([^\[\]]+)\]\([^)\s]+(?:\s+""[^""]*"")?\)");
        private static readonly Regex MdInlineRx = new Regex(@"\*\*(.+?)\*\*|`([^`]+)`");
        private static readonly Regex MdCodeRx = new Regex(@"`([^`]+)`");
        private static readonly Regex MdHeadingRx = new Regex(@"^#{1,6}[ \t]+(.*)$");
        private static readonly Regex MdBulletRx = new Regex(@"^([ \t]*)[-*•][ \t]+(.*)$");
        private static readonly Regex MdQuoteRx = new Regex(@"^>[ \t]?(.*)$");

        public static string ExtractDisplayChangelog(string rawNotes)
        {
            string text = (rawNotes ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
            text = ProvenanceSplitRx.Replace(text, "").Trim();
            if (string.IsNullOrEmpty(text))
            {
                return "- 问题修复与稳定性提升 / Bug fixes and stability improvements.";
            }
            return text;
        }

        public static List<ChangelogInlineRun> ParseChangelogInline(string text)
        {
            string cleaned = MdLinkRx.Replace(text ?? "", "$1");
            var runs = new List<ChangelogInlineRun>();
            int pos = 0;
            MatchCollection matches = MdInlineRx.Matches(cleaned);
            for (int i = 0; i < matches.Count; i++)
            {
                Match m = matches[i];
                if (m.Index > pos)
                {
                    runs.Add(new ChangelogInlineRun { Kind = "text", Text = cleaned.Substring(pos, m.Index - pos) });
                }
                if (m.Groups[1].Success)
                {
                    string inner = m.Groups[1].Value;
                    int ipos = 0;
                    MatchCollection codeMatches = MdCodeRx.Matches(inner);
                    for (int j = 0; j < codeMatches.Count; j++)
                    {
                        Match cm = codeMatches[j];
                        if (cm.Index > ipos)
                        {
                            runs.Add(new ChangelogInlineRun { Kind = "bold", Text = inner.Substring(ipos, cm.Index - ipos) });
                        }
                        runs.Add(new ChangelogInlineRun { Kind = "bold_code", Text = cm.Groups[1].Value });
                        ipos = cm.Index + cm.Length;
                    }
                    if (ipos < inner.Length)
                    {
                        runs.Add(new ChangelogInlineRun { Kind = "bold", Text = inner.Substring(ipos) });
                    }
                }
                else
                {
                    runs.Add(new ChangelogInlineRun { Kind = "code", Text = m.Groups[2].Value });
                }
                pos = m.Index + m.Length;
            }
            if (pos < cleaned.Length)
            {
                runs.Add(new ChangelogInlineRun { Kind = "text", Text = cleaned.Substring(pos) });
            }
            return runs;
        }

        public static List<ChangelogBlock> ParseChangelogBlocks(string rawNotes)
        {
            string text = ExtractDisplayChangelog(rawNotes);
            var blocks = new List<ChangelogBlock>();
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string rawLine = lines[i];
                string trimmed = rawLine.Trim();
                if (trimmed.Length == 0)
                {
                    if (blocks.Count > 0 && blocks[blocks.Count - 1].Type != "blank")
                    {
                        blocks.Add(new ChangelogBlock { Type = "blank", Level = 0, Runs = new List<ChangelogInlineRun>() });
                    }
                    continue;
                }
                Match hm = MdHeadingRx.Match(trimmed);
                if (hm.Success)
                {
                    int level = 0;
                    while (level < trimmed.Length && trimmed[level] == '#') level++;
                    blocks.Add(new ChangelogBlock { Type = "heading", Level = level, Runs = ParseChangelogInline(hm.Groups[1].Value.Trim()) });
                    continue;
                }
                Match bm = MdBulletRx.Match(rawLine);
                if (bm.Success)
                {
                    int indentLen = bm.Groups[1].Value.Replace("\t", "  ").Length;
                    int level = indentLen >= 2 ? 1 : 0;
                    blocks.Add(new ChangelogBlock { Type = "bullet", Level = level, Runs = ParseChangelogInline(bm.Groups[2].Value.Trim()) });
                    continue;
                }
                Match qm = MdQuoteRx.Match(rawLine.TrimStart());
                if (qm.Success)
                {
                    blocks.Add(new ChangelogBlock { Type = "quote", Level = 0, Runs = ParseChangelogInline(qm.Groups[1].Value.Trim()) });
                    continue;
                }
                blocks.Add(new ChangelogBlock { Type = "paragraph", Level = 0, Runs = ParseChangelogInline(trimmed) });
            }
            while (blocks.Count > 0 && blocks[blocks.Count - 1].Type == "blank")
            {
                blocks.RemoveAt(blocks.Count - 1);
            }
            return blocks;
        }

        private sealed class ChangelogRichView : Control
        {
            private sealed class Atom
            {
                public string Text;
                public string Kind;
                public int RunId;
                public bool IsSpace;
                public int Width;
                public int Height;
                public Font Font;
                public Color ForeColor;
            }

            private sealed class PlacedSegment
            {
                public string Text;
                public bool IsCode;
                public int RunId;
                public int X;
                public int Width;
                public int Height;
                public Font Font;
                public Color ForeColor;
            }

            private sealed class VisualLine
            {
                public int Y;
                public int LineStep;
                public string BulletGlyph;
                public int BulletX;
                public Color BulletColor;
                public Font BulletFont;
                public List<PlacedSegment> Segments = new List<PlacedSegment>();
            }

            private readonly Color _bgColor;
            private readonly List<ChangelogBlock> _blocks;
            private readonly List<VisualLine> _lines = new List<VisualLine>();
            private int _lastLayoutWidth = -1;
            private int _scrollY = 0;
            private int _contentHeight = 0;
            private int _maxScroll = 0;
            private bool _thumbHover = false;
            private bool _draggingThumb = false;
            private int _dragStartMouseY = 0;
            private int _dragStartScrollY = 0;

            private const int PadLeft = 14;
            private const int PadRight = 18;
            private const int PadTop = 10;
            private const int PadBottom = 10;
            private const int ScrollBarWidth = 5;
            private const int ScrollBarMarginRight = 4;
            private const TextFormatFlags MeasureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

            private static readonly Color ColorHeading = ColorTranslator.FromHtml("#923D4D");
            private static readonly Color ColorBullet0 = ColorTranslator.FromHtml("#923D4D");
            private static readonly Color ColorBullet1 = ColorTranslator.FromHtml("#9E5968");
            private static readonly Color ColorBody = ColorTranslator.FromHtml("#2C3238");
            private static readonly Color ColorBodyBold = ColorTranslator.FromHtml("#201C30");
            private static readonly Color ColorSubBody = ColorTranslator.FromHtml("#464C54");
            private static readonly Color ColorSubBold = ColorTranslator.FromHtml("#242930");
            private static readonly Color ColorCodeFg = ColorTranslator.FromHtml("#6E3342");
            private static readonly Color ColorSubCodeFg = ColorTranslator.FromHtml("#723B48");
            private static readonly Color ColorCodeBg = ColorTranslator.FromHtml("#ECE8DF");
            private static readonly Color ColorQuote = ColorTranslator.FromHtml("#6E747C");
            private static readonly Color ColorThumb = ColorTranslator.FromHtml("#CEC8BC");
            private static readonly Color ColorThumbHover = ColorTranslator.FromHtml("#ABA294");

            private Font _fHeading;
            private Font _fBody;
            private Font _fBodyBold;
            private Font _fSubBody;
            private Font _fSubBold;
            private Font _fCode;
            private Font _fCodeBold;
            private Font _fSubCode;
            private Font _fSubCodeBold;
            private Font _fQuote;

            public ChangelogRichView(string rawNotes, Color bgColor)
            {
                _bgColor = bgColor;
                _blocks = ParseChangelogBlocks(rawNotes);
                this.BackColor = bgColor;
                this.Cursor = Cursors.Arrow;
                this.TabStop = false;
                this.SetStyle(
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                this.UpdateStyles();

                string codeFamily = DpiFont.HasFontFamily("Consolas") ? "Consolas" : "Courier New";
                _fHeading = DpiFont.Get("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
                _fBody = DpiFont.Get("Microsoft YaHei UI", 8.8f, FontStyle.Regular);
                _fBodyBold = DpiFont.Get("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
                _fSubBody = DpiFont.Get("Microsoft YaHei UI", 8.3f, FontStyle.Regular);
                _fSubBold = DpiFont.Get("Microsoft YaHei UI", 8.3f, FontStyle.Bold);
                _fCode = DpiFont.Get(codeFamily, 8.2f, FontStyle.Regular);
                _fCodeBold = DpiFont.Get(codeFamily, 8.2f, FontStyle.Bold);
                _fSubCode = DpiFont.Get(codeFamily, 7.8f, FontStyle.Regular);
                _fSubCodeBold = DpiFont.Get(codeFamily, 7.8f, FontStyle.Bold);
                _fQuote = DpiFont.Get("Microsoft YaHei UI", 8.3f, FontStyle.Italic);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    Font[] fonts = new Font[] { _fHeading, _fBody, _fBodyBold, _fSubBody, _fSubBold, _fCode, _fCodeBold, _fSubCode, _fSubCodeBold, _fQuote };
                    for (int i = 0; i < fonts.Length; i++)
                    {
                        if (fonts[i] != null) { try { fonts[i].Dispose(); } catch { } }
                    }
                    _fHeading = _fBody = _fBodyBold = _fSubBody = _fSubBold = _fCode = _fCodeBold = _fSubCode = _fSubCodeBold = _fQuote = null;
                }
                base.Dispose(disposing);
            }

            private static bool IsCjkChar(char ch)
            {
                return (ch >= 0x4E00 && ch <= 0x9FFF) ||
                       (ch >= 0x3400 && ch <= 0x4DBF) ||
                       (ch >= 0x3000 && ch <= 0x303F) ||
                       (ch >= 0xFF00 && ch <= 0xFFEF) ||
                       (ch >= 0x2010 && ch <= 0x2027);
            }

            private static bool IsClosingPunct(char ch)
            {
                return "，。；：、！？）》】”’」』,.;:!?)]:}>".IndexOf(ch) >= 0;
            }

            private static bool IsOpeningPunct(char ch)
            {
                return "（《【“‘「『([<{".IndexOf(ch) >= 0;
            }

            private static List<string> TokenizeWrapStrings(string text, bool isCode)
            {
                var tokens = new List<string>();
                if (string.IsNullOrEmpty(text)) return tokens;
                int n = text.Length;
                int i = 0;
                while (i < n)
                {
                    char c = text[i];
                    if (char.IsWhiteSpace(c))
                    {
                        int start = i;
                        while (i < n && char.IsWhiteSpace(text[i])) i++;
                        tokens.Add(text.Substring(start, i - start));
                    }
                    else if (IsCjkChar(c))
                    {
                        int start = i;
                        i++;
                        while (i < n && IsClosingPunct(text[i])) i++;
                        string tok = text.Substring(start, i - start);
                        if (tokens.Count > 0 && IsOpeningPunct(tokens[tokens.Count - 1][tokens[tokens.Count - 1].Length - 1]) && !char.IsWhiteSpace(tokens[tokens.Count - 1][0]))
                        {
                            tokens[tokens.Count - 1] = tokens[tokens.Count - 1] + tok;
                        }
                        else if (tokens.Count > 0 && IsClosingPunct(tok[0]) && tok.Length == 1 && !char.IsWhiteSpace(tokens[tokens.Count - 1][0]))
                        {
                            tokens[tokens.Count - 1] = tokens[tokens.Count - 1] + tok;
                        }
                        else
                        {
                            tokens.Add(tok);
                        }
                    }
                    else
                    {
                        int start = i;
                        while (i < n)
                        {
                            char cur = text[i];
                            if (char.IsWhiteSpace(cur) || IsCjkChar(cur)) break;
                            i++;
                            if (isCode && (cur == '/' || cur == '-') && i < n && !char.IsWhiteSpace(text[i]) && text[i] != '-')
                            {
                                break;
                            }
                            if (!isCode && (cur == '/' || cur == '-') && i < n && (i - start) >= 10 && !char.IsWhiteSpace(text[i]))
                            {
                                break;
                            }
                        }
                        string word = text.Substring(start, i - start);
                        if (tokens.Count > 0 && word.Length == 1 && IsClosingPunct(word[0]) && !char.IsWhiteSpace(tokens[tokens.Count - 1][0]))
                        {
                            tokens[tokens.Count - 1] = tokens[tokens.Count - 1] + word;
                        }
                        else
                        {
                            tokens.Add(word);
                        }
                    }
                }
                return tokens;
            }

            private static Size MeasureRun(Graphics g, string text, Font font)
            {
                if (string.IsNullOrEmpty(text)) return Size.Empty;
                Size sz = TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), MeasureFlags);
                return sz;
            }

            private void EnsureLayout(Graphics g)
            {
                int vw = Math.Max(120, this.Width);
                if (vw == _lastLayoutWidth && _lines.Count > 0) return;
                _lastLayoutWidth = vw;
                _lines.Clear();

                int y = PadTop;
                bool seenHeading = false;

                for (int bIdx = 0; bIdx < _blocks.Count; bIdx++)
                {
                    ChangelogBlock blk = _blocks[bIdx];
                    if (blk.Type == "blank")
                    {
                        if (bIdx + 1 < _blocks.Count && _blocks[bIdx + 1].Type == "heading") continue;
                        if (_lines.Count > 0) y += 6;
                        continue;
                    }

                    bool isHeading = (blk.Type == "heading");
                    bool isBullet = (blk.Type == "bullet");
                    bool isSub = (isBullet && blk.Level >= 1);
                    bool isQuote = (blk.Type == "quote");

                    int lineStep = isHeading ? 21 : (isSub ? 19 : (isQuote ? 19 : (isBullet ? 21 : 20)));
                    int spaceBefore = isHeading ? (seenHeading ? 10 : 0) : 0;
                    int spaceAfter = isHeading ? 5 : (isSub ? 7 : (isBullet ? 4 : (isQuote ? 5 : 4)));
                    int textStartX = isBullet ? (isSub ? (PadLeft + 26) : (PadLeft + 12)) : (isQuote ? (PadLeft + 12) : PadLeft);
                    int maxLineWidth = Math.Max(60, vw - PadRight - textStartX);

                    Font baseFont = isHeading ? _fHeading : (isQuote ? _fQuote : (isSub ? _fSubBody : _fBody));
                    Font boldFont = isHeading ? _fHeading : (isSub ? _fSubBold : _fBodyBold);
                    Font codeFont = isHeading ? _fHeading : (isSub ? _fSubCode : _fCode);
                    Font boldCodeFont = isHeading ? _fHeading : (isSub ? _fSubCodeBold : _fCodeBold);
                    Color baseColor = isHeading ? ColorHeading : (isQuote ? ColorQuote : (isSub ? ColorSubBody : ColorBody));
                    Color boldColor = isHeading ? ColorHeading : (isSub ? ColorSubBold : ColorBodyBold);
                    Color codeColor = isHeading ? ColorHeading : (isSub ? ColorSubCodeFg : ColorCodeFg);

                    if (isHeading) seenHeading = true;
                    y += spaceBefore;

                    // Expand runs into wrap-atoms
                    var atoms = new List<Atom>();
                    if (blk.Runs != null)
                    {
                        for (int r = 0; r < blk.Runs.Count; r++)
                        {
                            ChangelogInlineRun run = blk.Runs[r];
                            if (string.IsNullOrEmpty(run.Text)) continue;
                            bool isCodeRun = (!isHeading && (run.Kind == "code" || run.Kind == "bold_code"));
                            Font f = run.Kind == "bold" ? boldFont :
                                     run.Kind == "code" ? codeFont :
                                     run.Kind == "bold_code" ? boldCodeFont : baseFont;
                            Color c = run.Kind == "bold" ? boldColor :
                                      (run.Kind == "code" || run.Kind == "bold_code") ? codeColor : baseColor;
                            List<string> toks = TokenizeWrapStrings(run.Text, isCodeRun);
                            for (int t = 0; t < toks.Count; t++)
                            {
                                string tok = toks[t];
                                Size sz = MeasureRun(g, tok, f);
                                bool isSp = string.IsNullOrWhiteSpace(tok);
                                if (!isSp && sz.Width > maxLineWidth && tok.Length > 1)
                                {
                                    // Hard-split exceptionally long single tokens
                                    for (int ci = 0; ci < tok.Length; ci++)
                                    {
                                        string ch = tok[ci].ToString();
                                        Size cs = MeasureRun(g, ch, f);
                                        atoms.Add(new Atom
                                        {
                                            Text = ch,
                                            Kind = run.Kind,
                                            RunId = r,
                                            IsSpace = false,
                                            Width = cs.Width,
                                            Height = cs.Height,
                                            Font = f,
                                            ForeColor = c
                                        });
                                    }
                                }
                                else
                                {
                                    atoms.Add(new Atom
                                    {
                                        Text = tok,
                                        Kind = run.Kind,
                                        RunId = r,
                                        IsSpace = isSp,
                                        Width = sz.Width,
                                        Height = sz.Height,
                                        Font = f,
                                        ForeColor = c
                                    });
                                }
                            }
                        }
                    }

                    // Greedy wrap atoms into visual lines with merged code capsules per line
                    VisualLine curLine = new VisualLine
                    {
                        Y = y,
                        LineStep = lineStep
                    };
                    if (isBullet)
                    {
                        curLine.BulletGlyph = isSub ? "◦" : "•";
                        curLine.BulletX = isSub ? (PadLeft + 14) : (PadLeft + 1);
                        curLine.BulletColor = isSub ? ColorBullet1 : ColorBullet0;
                        curLine.BulletFont = isSub ? _fSubBold : _fBodyBold;
                    }

                    int curX = textStartX;
                    int prevCodeRunId = -1;
                    bool isFirstLineOfBlock = true;

                    for (int a = 0; a < atoms.Count; a++)
                    {
                        Atom at = atoms[a];
                        bool isCodeAtom = (!isHeading && (at.Kind == "code" || at.Kind == "bold_code"));
                        int extraLeftPad = (isCodeAtom && at.RunId != prevCodeRunId) ? 3 : 0;
                        int extraRightPad = isCodeAtom ? 3 : 0;

                        if (at.IsSpace && curX == textStartX && !isCodeAtom)
                        {
                            continue;
                        }

                        if (!at.IsSpace && curX > textStartX && (curX + extraLeftPad + at.Width + extraRightPad > textStartX + maxLineWidth))
                        {
                            // Wrap to new line
                            _lines.Add(curLine);
                            y += lineStep;
                            isFirstLineOfBlock = false;
                            curLine = new VisualLine { Y = y, LineStep = lineStep };
                            curX = textStartX;
                            prevCodeRunId = -1;
                            extraLeftPad = isCodeAtom ? 3 : 0;
                        }

                        if (isCodeAtom && at.RunId == prevCodeRunId && curLine.Segments.Count > 0 && curLine.Segments[curLine.Segments.Count - 1].IsCode)
                        {
                            PlacedSegment prevSeg = curLine.Segments[curLine.Segments.Count - 1];
                            prevSeg.Text += at.Text;
                            Size mergedSz = MeasureRun(g, prevSeg.Text, prevSeg.Font);
                            prevSeg.Width = mergedSz.Width;
                            prevSeg.Height = Math.Max(prevSeg.Height, mergedSz.Height);
                            curX = prevSeg.X + prevSeg.Width + 3;
                        }
                        else
                        {
                            int drawX = curX + (isCodeAtom ? 3 : 0);
                            var seg = new PlacedSegment
                            {
                                Text = at.Text,
                                IsCode = isCodeAtom,
                                RunId = at.RunId,
                                X = drawX,
                                Width = at.Width,
                                Height = at.Height,
                                Font = at.Font,
                                ForeColor = at.ForeColor
                            };
                            curLine.Segments.Add(seg);
                            curX = drawX + at.Width + (isCodeAtom ? 3 : 0);
                            prevCodeRunId = isCodeAtom ? at.RunId : -1;
                        }
                    }

                    if (curLine.Segments.Count > 0 || isFirstLineOfBlock)
                    {
                        _lines.Add(curLine);
                        y += lineStep;
                    }
                    y += spaceAfter;
                }

                _contentHeight = y + PadBottom;
                _maxScroll = Math.Max(0, _contentHeight - this.Height);
                if (_scrollY > _maxScroll) _scrollY = _maxScroll;
                if (_scrollY < 0) _scrollY = 0;
            }

            private Rectangle GetThumbRect()
            {
                if (_maxScroll <= 0 || this.Height <= 24) return Rectangle.Empty;
                int trackTop = 6;
                int trackH = Math.Max(20, this.Height - 12);
                int thumbH = Math.Max(28, (int)((long)trackH * this.Height / Math.Max(1, _contentHeight)));
                if (thumbH > trackH) thumbH = trackH;
                int avail = trackH - thumbH;
                int thumbY = trackTop + (_maxScroll > 0 ? (int)((long)avail * _scrollY / _maxScroll) : 0);
                return new Rectangle(this.Width - ScrollBarWidth - ScrollBarMarginRight, thumbY, ScrollBarWidth, thumbH);
            }

            public void ScrollBy(int deltaY)
            {
                if (_maxScroll <= 0) return;
                int next = Math.Max(0, Math.Min(_maxScroll, _scrollY + deltaY));
                if (next != _scrollY)
                {
                    _scrollY = next;
                    this.Invalidate();
                }
            }

            public void ScrollToTop()
            {
                if (_scrollY != 0) { _scrollY = 0; this.Invalidate(); }
            }

            public void ScrollToBottom()
            {
                if (_scrollY != _maxScroll) { _scrollY = _maxScroll; this.Invalidate(); }
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                ScrollBy(-(e.Delta / 120) * 42);
                base.OnMouseWheel(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && _maxScroll > 0)
                {
                    Rectangle thumb = GetThumbRect();
                    Rectangle hitThumb = Rectangle.Inflate(thumb, 3, 0);
                    if (hitThumb.Contains(e.Location))
                    {
                        _draggingThumb = true;
                        _dragStartMouseY = e.Y;
                        _dragStartScrollY = _scrollY;
                        this.Capture = true;
                        this.Invalidate();
                    }
                    else if (e.X >= this.Width - 14)
                    {
                        if (e.Y < thumb.Top) ScrollBy(-Math.Max(40, this.Height - 40));
                        else if (e.Y > thumb.Bottom) ScrollBy(Math.Max(40, this.Height - 40));
                    }
                }
                base.OnMouseDown(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (_draggingThumb && _maxScroll > 0)
                {
                    Rectangle thumb = GetThumbRect();
                    int trackH = Math.Max(20, this.Height - 12);
                    int avail = Math.Max(1, trackH - thumb.Height);
                    int dy = e.Y - _dragStartMouseY;
                    int next = _dragStartScrollY + (int)((long)dy * _maxScroll / avail);
                    next = Math.Max(0, Math.Min(_maxScroll, next));
                    if (next != _scrollY)
                    {
                        _scrollY = next;
                        this.Invalidate();
                    }
                    return;
                }
                bool hov = (_maxScroll > 0 && Rectangle.Inflate(GetThumbRect(), 3, 0).Contains(e.Location));
                if (hov != _thumbHover)
                {
                    _thumbHover = hov;
                    this.Invalidate();
                }
                base.OnMouseMove(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (_draggingThumb)
                {
                    _draggingThumb = false;
                    this.Capture = false;
                    this.Invalidate();
                }
                base.OnMouseUp(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                if (_thumbHover && !_draggingThumb)
                {
                    _thumbHover = false;
                    this.Invalidate();
                }
                base.OnMouseLeave(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(_bgColor);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                EnsureLayout(g);

                using (SolidBrush codeBgBrush = new SolidBrush(ColorCodeBg))
                {
                    for (int i = 0; i < _lines.Count; i++)
                    {
                        VisualLine ln = _lines[i];
                        int drawY = ln.Y - _scrollY;
                        if (drawY + ln.LineStep < -4) continue;
                        if (drawY > this.Height + 4) break;

                        if (!string.IsNullOrEmpty(ln.BulletGlyph))
                        {
                            Size bSz = MeasureRun(g, ln.BulletGlyph, ln.BulletFont);
                            int by = drawY + (ln.LineStep - bSz.Height) / 2;
                            TextRenderer.DrawText(g, ln.BulletGlyph, ln.BulletFont, new Point(ln.BulletX, by), ln.BulletColor, MeasureFlags);
                        }

                        for (int s = 0; s < ln.Segments.Count; s++)
                        {
                            PlacedSegment seg = ln.Segments[s];
                            if (seg.IsCode)
                            {
                                int pillH = Math.Min(ln.LineStep - 5, seg.Height + 2);
                                int pillY = drawY + (ln.LineStep - pillH) / 2;
                                RectangleF pillRect = new RectangleF(seg.X - 2.5f, pillY, seg.Width + 5f, pillH);
                                using (GraphicsPath pillPath = CreateDialogRoundedRect(pillRect, 3f))
                                {
                                    g.FillPath(codeBgBrush, pillPath);
                                }
                                int ty = pillY + (pillH - seg.Height) / 2;
                                TextRenderer.DrawText(g, seg.Text, seg.Font, new Point(seg.X, ty), seg.ForeColor, MeasureFlags);
                            }
                            else
                            {
                                int ty = drawY + (ln.LineStep - seg.Height) / 2;
                                TextRenderer.DrawText(g, seg.Text, seg.Font, new Point(seg.X, ty), seg.ForeColor, MeasureFlags);
                            }
                        }
                    }
                }

                Rectangle thumb = GetThumbRect();
                if (!thumb.IsEmpty)
                {
                    using (GraphicsPath tp = CreateDialogRoundedRect(new RectangleF(thumb.X, thumb.Y, thumb.Width, thumb.Height), 2.5f))
                    using (SolidBrush tb = new SolidBrush((_thumbHover || _draggingThumb) ? ColorThumbHover : ColorThumb))
                    {
                        g.FillPath(tb, tp);
                    }
                }
            }
        }

        private static GraphicsPath CreateDialogRoundedRect(RectangleF r, float radius)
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

        private static Icon TryLoadFallbackAppIcon()
        {
            string[] icoCandidates = new string[]
            {
                Path.Combine(CoreLifecycleEngine.BaseDir, "app_icon.ico"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app_icon.ico")
            };
            for (int i = 0; i < icoCandidates.Length; i++)
            {
                try
                {
                    if (!string.IsNullOrEmpty(icoCandidates[i]) && File.Exists(icoCandidates[i]))
                    {
                        return new Icon(icoCandidates[i]);
                    }
                }
                catch { }
            }
            string[] exeCandidates = new string[]
            {
                typeof(UpdateService).Assembly.Location,
                Application.ExecutablePath
            };
            for (int i = 0; i < exeCandidates.Length; i++)
            {
                try
                {
                    if (!string.IsNullOrEmpty(exeCandidates[i]) && File.Exists(exeCandidates[i]))
                    {
                        Icon assoc = Icon.ExtractAssociatedIcon(exeCandidates[i]);
                        if (assoc != null) return assoc;
                    }
                }
                catch { }
            }
            return null;
        }

        public static bool ShowChangelogDialog(Form owner, string latestVersion, string changelog)
        {
            var dummy = new UpdateCheckResult
            {
                LatestVersion = latestVersion,
                Changelog = changelog,
                CanUsePanelUpdate = false
            };
            return ShowChangelogDialog(owner, dummy) != UpdateInstallMode.Cancel;
        }

        public static UpdateInstallMode ShowChangelogDialog(Form owner, UpdateCheckResult checkResult)
        {
            string latestVersion = (checkResult != null && !string.IsNullOrEmpty(checkResult.LatestVersion)) ? checkResult.LatestVersion : "";
            string changelog = checkResult != null ? checkResult.Changelog : "";
            bool showModeSwitch = checkResult != null && checkResult.CanUsePanelUpdate && !string.IsNullOrEmpty(checkResult.DownloadUrl);

            Color cBg = Theme.ColorBg;
            Color cPanelBg = Theme.ColorPanelBg;
            Color cBorder = Theme.ColorPanelBorder;
            Color cStop = Theme.ColorStop;
            Color cStopHover = Theme.ColorStopHover;
            Color cRestart = Theme.ColorRestart;
            Color cRestartHover = Theme.ColorRestartHover;
            Color cText = Theme.ColorText;
            Color cSub = Theme.ColorTextDisabled;

            string archTag = Win32.IsHostArm64() ? "ARM64" : (ShouldPreferCompatiblePackage() ? "Compatible (v1)" : "Standard (AVX2)");

            using (Icon ownedFallbackIcon = (owner != null && owner.Icon != null) ? null : TryLoadFallbackAppIcon())
            using (Form dlg = new Form())
            using (Font fontYahei = DpiFont.Get("Microsoft YaHei UI", 9f))
            using (Font fontTitle = DpiFont.Get("Microsoft YaHei UI", 11.5f, FontStyle.Bold))
            using (Font fontSub = DpiFont.Get("Microsoft YaHei UI", 8.5f))
            using (Font fontBold = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Bold))
            using (Font fontEmoji = DpiFont.Get("Segoe UI Emoji", 14f))
            {
                dlg.AutoScaleMode = AutoScaleMode.None;
                dlg.Text = "发现新版本 / Update Available - dekisugiwin";
                dlg.Icon = (owner != null && owner.Icon != null) ? owner.Icon : ownedFallbackIcon;
                dlg.Font = fontYahei;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.TopMost = false;
                dlg.BackColor = cBg;
                dlg.ClientSize = new Size(520, showModeSwitch ? 506 : 464);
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
                    Text = "当前版本 / Installed: " + CurrentVersion + "  ·  " + archTag,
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
                    Location = new Point(192, 11),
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
                    Location = new Point(332, 11),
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
                    Size = new Size(480, 276),
                    BackColor = cBg
                };
                cardPanel.Paint += (s, e) =>
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    RectangleF cardRect = new RectangleF(0.6f, 0.6f, cardPanel.Width - 2.2f, cardPanel.Height - 2.2f);
                    using (GraphicsPath path = CreateDialogRoundedRect(cardRect, 8f))
                    using (SolidBrush bgBrush = new SolidBrush(cPanelBg))
                    using (Pen p = new Pen(cBorder, 1.2f))
                    {
                        e.Graphics.FillPath(bgBrush, path);
                        e.Graphics.DrawPath(p, path);
                    }
                };

                ChangelogRichView changelogView = new ChangelogRichView(changelog, cPanelBg)
                {
                    Location = new Point(3, 3),
                    Size = new Size(474, 270)
                };
                cardPanel.Controls.Add(changelogView);
                dlg.Controls.Add(cardPanel);

                UpdateModeSwitch modeSwitch = null;
                if (showModeSwitch)
                {
                    string pSize = FormatSizeMb(checkResult.PanelAssetSize);
                    string fSize = FormatSizeMb(checkResult.AssetSize);
                    string leftLabel = string.IsNullOrEmpty(pSize)
                        ? "⚡ 仅更新面板 · 不断网"
                        : ("⚡ 仅更新面板 (" + pSize + " · 不断网)");
                    string rightLabel = string.IsNullOrEmpty(fSize)
                        ? "📦 全量更新 · 含内核"
                        : ("📦 全量更新 (" + fSize + " · 含内核)");
                    modeSwitch = new UpdateModeSwitch(leftLabel, rightLabel)
                    {
                        Location = new Point(20, 396),
                        Size = new Size(480, 32)
                    };
                    dlg.Controls.Add(modeSwitch);
                }

                MouseEventHandler forwardWheel = (s, e) =>
                {
                    if (!changelogView.ClientRectangle.Contains(changelogView.PointToClient(Cursor.Position)))
                    {
                        changelogView.ScrollBy(-(e.Delta / 120) * 42);
                    }
                };
                dlg.MouseWheel += forwardWheel;
                btnLater.MouseWheel += forwardWheel;
                btnUpdate.MouseWheel += forwardWheel;
                if (modeSwitch != null) modeSwitch.MouseWheel += forwardWheel;

                dlg.AcceptButton = btnUpdate;
                dlg.CancelButton = btnLater;
                dlg.Shown += (s, e) =>
                {
                    changelogView.ScrollToTop();
                    btnUpdate.Focus();
                };
                dlg.KeyDown += (s, e) =>
                {
                    if (e.KeyCode == Keys.Escape)
                    {
                        dlg.DialogResult = DialogResult.Cancel;
                        dlg.Close();
                    }
                    else if (e.KeyCode == Keys.Down)
                    {
                        changelogView.ScrollBy(36);
                        e.Handled = true;
                    }
                    else if (e.KeyCode == Keys.Up)
                    {
                        changelogView.ScrollBy(-36);
                        e.Handled = true;
                    }
                    else if (e.KeyCode == Keys.PageDown)
                    {
                        changelogView.ScrollBy(220);
                        e.Handled = true;
                    }
                    else if (e.KeyCode == Keys.PageUp)
                    {
                        changelogView.ScrollBy(-220);
                        e.Handled = true;
                    }
                    else if (e.KeyCode == Keys.Home)
                    {
                        changelogView.ScrollToTop();
                        e.Handled = true;
                    }
                    else if (e.KeyCode == Keys.End)
                    {
                        changelogView.ScrollToBottom();
                        e.Handled = true;
                    }
                };

                Form resolvedOwner;
                bool hasVisibleOwner = DialogOwnerHelper.AttachToOwner(dlg, owner, out resolvedOwner);
                DialogResult res = hasVisibleOwner ? dlg.ShowDialog(resolvedOwner) : dlg.ShowDialog();
                if (res != DialogResult.OK) return UpdateInstallMode.Cancel;
                if (modeSwitch != null) return modeSwitch.SelectedMode;
                if (checkResult != null && checkResult.CanUsePanelUpdate) return UpdateInstallMode.PanelOnly;
                return UpdateInstallMode.FullBundle;
            }
        }

        public static void InvokeAppSelfUpdate(Form owner, string downloadUrl, string newVersion, string expectedSha256)
        {
            InvokeAppSelfUpdate(owner, downloadUrl, newVersion, expectedSha256, false);
        }

        public static void InvokeAppSelfUpdate(Form owner, string downloadUrl, string newVersion, string expectedSha256, bool isPanelOnly)
        {
            Color cBg = Theme.ColorBg;
            Color cBorder = Theme.ColorPanelBorder;
            Color cStop = Theme.ColorStop;
            Color cStopHover = Theme.ColorStopHover;
            Color cText = Theme.ColorText;
            Color cSub = Theme.ColorTextDisabled;

            using (Icon ownedFallbackIcon = (owner != null && owner.Icon != null) ? null : TryLoadFallbackAppIcon())
            using (Form progDlg = new Form())
            using (Font fontYahei = DpiFont.Get("Microsoft YaHei UI", 9f))
            using (Font fontStatus = DpiFont.Get("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
            using (Font fontPercent = DpiFont.Get("Microsoft YaHei UI", 10.5f, FontStyle.Bold))
            using (Font fontSubNote = DpiFont.Get("Microsoft YaHei UI", 8.25f))
            using (Font fontBtn = DpiFont.Get("Microsoft YaHei UI", 8.0f, FontStyle.Bold))
            {
                progDlg.AutoScaleMode = AutoScaleMode.None;
                progDlg.Text = isPanelOnly
                    ? "快速更新面板 / Updating Panel..."
                    : "正在更新 / Updating...";
                progDlg.Icon = (owner != null && owner.Icon != null) ? owner.Icon : ownedFallbackIcon;
                progDlg.Font = fontYahei;
                progDlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                progDlg.MaximizeBox = false;
                progDlg.MinimizeBox = false;
                progDlg.ControlBox = false;
                progDlg.ShowInTaskbar = false;
                progDlg.TopMost = false;
                progDlg.BackColor = cBg;
                progDlg.ClientSize = new Size(444, 186);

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
                    Size = new Size(320, 22)
                };
                progDlg.Controls.Add(lblStatus);

                Label lblPercent = new Label
                {
                    Font = fontPercent,
                    ForeColor = cStop,
                    Location = new Point(348, 16),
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
                    Size = new Size(396, 10),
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
                    Text = "正在初始化更新资源，完成后将自动重启...\r\n通道 / Route: Preparing...",
                    ForeColor = cSub,
                    Font = fontSubNote,
                    Location = new Point(24, 71),
                    Size = new Size(396, 48)
                };
                progDlg.Controls.Add(lblSubNote);

                Panel divLine = new Panel
                {
                    Location = new Point(24, 129),
                    Size = new Size(396, 1),
                    BackColor = cBorder
                };
                progDlg.Controls.Add(divLine);

                CrispyButton btnCancel = new CrispyButton
                {
                    Text = "✕ 取消 / Cancel",
                    Location = new Point(312, 142),
                    Size = new Size(108, 28),
                    BorderRadius = 6,
                    ShadowOffset = 1.5f,
                    NormalColor = cStop,
                    HoverColor = cStopHover,
                    ForeColor = Color.White,
                    Font = fontBtn
                };
                progDlg.Controls.Add(btnCancel);

                object reqLock = new object();
                HttpWebRequest activeReq = null;
                bool cancelRequested = false;

                Action<HttpWebRequest> setActiveReq = (req) =>
                {
                    lock (reqLock) { activeReq = req; }
                };
                Func<bool> isCancelled = () =>
                {
                    lock (reqLock) { return cancelRequested; }
                };

                btnCancel.Click += (s, e) =>
                {
                    HttpWebRequest toAbort = null;
                    lock (reqLock)
                    {
                        if (cancelRequested) return;
                        cancelRequested = true;
                        toAbort = activeReq;
                    }
                    btnCancel.Enabled = false;
                    btnCancel.Text = "正在取消...";
                    btnCancel.Invalidate();
                    lblStatus.Text = "正在取消下载... / Cancelling...";
                    if (toAbort != null)
                    {
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try { toAbort.Abort(); } catch { }
                        });
                    }
                };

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

                Action<bool> setCancelEnabled = (enabled) =>
                {
                    if (progDlg.IsDisposed || !progDlg.IsHandleCreated) return;
                    try
                    {
                        progDlg.BeginInvoke((MethodInvoker)delegate
                        {
                            if (progDlg.IsDisposed) return;
                            btnCancel.Enabled = enabled;
                            btnCancel.Invalidate();
                        });
                    }
                    catch { }
                };

                string failError = null;
                bool updateSucceeded = false;
                bool wasCancelled = false;

                progDlg.Shown += (s, e) =>
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            RunSelfUpdatePipeline(
                                downloadUrl,
                                expectedSha256,
                                isPanelOnly,
                                setProgress,
                                setCancelEnabled,
                                isCancelled,
                                setActiveReq);
                            updateSucceeded = true;
                        }
                        catch (OperationCanceledException)
                        {
                            wasCancelled = true;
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

                if (wasCancelled)
                {
                    return;
                }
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

        private sealed class SpeedSample
        {
            public double TimeSec;
            public long Bytes;
        }

        private static void CleanupTempDir(string tempDir)
        {
            if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void RunSelfUpdatePipeline(
            string downloadUrl,
            string expectedSha256,
            bool isPanelOnly,
            Action<int, string, string> setProgress,
            Action<bool> setCancelEnabled,
            Func<bool> isCancelled,
            Action<HttpWebRequest> setActiveReq)
        {
            EnsureTls12();
            if (!Regex.IsMatch((expectedSha256 ?? "").Trim(), @"^[0-9a-fA-F]{64}$"))
            {
                throw new Exception("未获取到官方 SHA-256 校验摘要，为确保安全已中止更新。\nOfficial SHA-256 checksum is missing; update aborted for security.");
            }
            setProgress(2, "正在探测最快下载通道... / Probing routes...", "正在检查本地代理与镜像通道...\r\nChecking local proxy and mirror routes...");

            string baseDir = CoreLifecycleEngine.BaseDir;
            string configDir = CoreLifecycleEngine.ConfigDir;
            string tempDir = Path.Combine(baseDir, "temp_update");
            CleanupTempDir(tempDir);
            Directory.CreateDirectory(tempDir);
            string zipPath = Path.Combine(tempDir, "update.zip");

            string localProxy = ResolveActiveLocalProxyAddress();
            List<DownloadRoute> routes = BuildDownloadRoutes(downloadUrl, expectedSha256, localProxy);

            bool downloaded = false;
            bool hashMismatch = false;
            string lastDownloadErr = "";

            for (int rIdx = 0; rIdx < routes.Count; rIdx++)
            {
                if (isCancelled != null && isCancelled())
                {
                    CleanupTempDir(tempDir);
                    throw new OperationCanceledException();
                }

                DownloadRoute route = routes[rIdx];
                bool hasMoreRoutes = (rIdx + 1 < routes.Count);
                bool switchedForSlow = false;

                try
                {
                    if (File.Exists(zipPath)) { try { File.Delete(zipPath); } catch { } }

                    setProgress(4, "正在下载最新更新包... / Downloading update...", "正在连接下载服务器...\r\n通道 / Route: " + route.Label);
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(route.Url);
                    req.Method = "GET";
                    req.UserAgent = "dekisugiwin-client";
                    req.Timeout = 12000;
                    req.ReadWriteTimeout = 12000;
                    req.KeepAlive = true;
                    req.AutomaticDecompression = DecompressionMethods.None;
                    if (route.ForceDirect)
                    {
                        req.Proxy = null;
                    }
                    else if (!string.IsNullOrEmpty(route.ProxyAddress))
                    {
                        req.Proxy = new WebProxy(route.ProxyAddress);
                    }

                    if (setActiveReq != null) setActiveReq(req);

                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream respStream = resp.GetResponseStream())
                    using (FileStream fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        long totalBytes = resp.ContentLength;
                        byte[] buffer = new byte[131072]; // 128 KB
                        long totalRead = 0;
                        Stopwatch sw = Stopwatch.StartNew();
                        DateTime lastUi = DateTime.UtcNow;
                        var window = new Queue<SpeedSample>();
                        window.Enqueue(new SpeedSample { TimeSec = 0.0, Bytes = 0 });
                        int bytesRead;

                        while ((bytesRead = respStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (isCancelled != null && isCancelled())
                            {
                                try { req.Abort(); } catch { }
                                throw new OperationCanceledException();
                            }

                            fs.Write(buffer, 0, bytesRead);
                            totalRead += bytesRead;

                            double elapsedSec = sw.Elapsed.TotalSeconds;
                            window.Enqueue(new SpeedSample { TimeSec = elapsedSec, Bytes = totalRead });
                            while (window.Count > 2 && (elapsedSec - window.Peek().TimeSec) > SlowSwitchWarmupSec)
                            {
                                window.Dequeue();
                            }

                            SpeedSample oldest = window.Peek();
                            double dtWin = Math.Max(0.25, elapsedSec - oldest.TimeSec);
                            double winSpeed = (totalRead - oldest.Bytes) / dtWin;

                            if (ShouldTriggerSlowSpeedSwitch(elapsedSec, winSpeed, totalRead, totalBytes, hasMoreRoutes))
                            {
                                switchedForSlow = true;
                                lastDownloadErr = "Slow route (" + FormatSpeed(winSpeed) + "): " + route.Label;
                                setProgress(4, "通道速度过慢，正在切换... / Switching route...", "当前速率 / Speed: " + FormatSpeed(winSpeed) + "\r\n通道 / Route: " + route.Label + " → 切换备用...");
                                try { req.Abort(); } catch { }
                                break;
                            }

                            DateTime now = DateTime.UtcNow;
                            if ((now - lastUi).TotalMilliseconds >= 100)
                            {
                                lastUi = now;
                                string speedStr = FormatSpeed(winSpeed);
                                string line1;
                                int pct;
                                if (totalBytes > 0)
                                {
                                    pct = Math.Max(4, Math.Min(64, (int)((totalRead * 64.0) / totalBytes)));
                                    line1 = "已下载 / Downloaded: " + FormatSizeMb(totalRead) + " / " + FormatSizeMb(totalBytes) + " · " + speedStr;
                                }
                                else
                                {
                                    pct = Math.Min(64, Math.Max(4, (int)(totalRead / (250 * 1024))));
                                    line1 = "已下载 / Downloaded: " + FormatSizeMb(totalRead) + " · " + speedStr;
                                }
                                setProgress(pct, "正在下载最新更新包... / Downloading update...", line1 + "\r\n通道 / Route: " + route.Label);
                            }
                        }
                        fs.Flush();
                    }

                    if (switchedForSlow)
                    {
                        try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                        continue;
                    }

                    if (isCancelled != null && isCancelled())
                    {
                        CleanupTempDir(tempDir);
                        throw new OperationCanceledException();
                    }

                    if (File.Exists(zipPath) && new FileInfo(zipPath).Length > 1024)
                    {
                        setProgress(64, "正在校验更新包完整性... / Verifying integrity...", "正在核对 SHA-256 校验和...\r\nChecking SHA-256 checksum...");
                        if (!VerifyFileSha256(zipPath, expectedSha256))
                        {
                            hashMismatch = true;
                            lastDownloadErr = "SHA-256 mismatch on route: " + route.Label;
                            try { File.Delete(zipPath); } catch { }
                            continue;
                        }
                        downloaded = true;
                        string finalSize = FormatSizeMb(new FileInfo(zipPath).Length);
                        setProgress(65, "下载完成，校验通过 / Download verified", "校验通过 (" + finalSize + ")，准备应用更新...\r\n通道 / Route: " + route.Label);
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    if (setActiveReq != null) setActiveReq(null);
                    CleanupTempDir(tempDir);
                    throw;
                }
                catch (Exception ex)
                {
                    if (isCancelled != null && isCancelled())
                    {
                        if (setActiveReq != null) setActiveReq(null);
                        CleanupTempDir(tempDir);
                        throw new OperationCanceledException();
                    }
                    lastDownloadErr = ex.Message;
                    AppLogger.Error("SelfUpdate.Download(" + route.Label + ")", ex);
                }
                finally
                {
                    if (setActiveReq != null) setActiveReq(null);
                }
            }

            if (!downloaded)
            {
                CleanupTempDir(tempDir);
                if (hashMismatch) throw new Exception("下载的更新包未通过 SHA-256 完整性校验，已丢弃且未安装。\nThe downloaded update package failed the SHA-256 integrity check and was discarded.");
                throw new Exception("无法从服务器下载更新包，请检查网络连接。\nFailed to download the update package from the server.\n\n" + lastDownloadErr);
            }

            // Entering install phase: disable cancel to prevent partial file states
            if (setCancelEnabled != null) setCancelEnabled(false);

            // 阶段 2: 停止核心进程与系统代理（仅更新面板模式全程不断网）
            if (isPanelOnly)
            {
                setProgress(75, "正在准备无损覆盖... / Preparing panel update...", "仅更新面板模式：保持代理核心继续运行...\r\nPanel-only mode: keeping proxy core running...");
            }
            else
            {
                setProgress(70, "正在停止核心进程... / Stopping core engine...", "正在释放端口并恢复系统代理...\r\nReleasing ports and restoring system proxy...");
                try { CoreLifecycleEngine.SetSystemProxy(false); } catch (Exception ex) { AppLogger.Error("SelfUpdate.DisableSystemProxy", ex); }
                string stopErr = "";
                try { CoreLifecycleEngine.TryStopCoreProcess(out stopErr, true); } catch (Exception ex) { AppLogger.Error("SelfUpdate.StopCore", ex); }

                for (int k = 0; k < 25; k++)
                {
                    if (!CoreLifecycleEngine.IsCoreRunning()) break;
                    Thread.Sleep(200);
                }
                setProgress(78, "核心进程已安全停止 / Core engine stopped", "文件占用已释放，准备解压更新包...\r\nFile handles released, preparing extraction...");
            }

            // 阶段 3: 防 Zip-Slip 解压
            setProgress(82, "正在解压更新包... / Extracting update package...", "正在解压组件与静态资源...\r\nExtracting components and resources...");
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
            setProgress(88, "更新包解压完成 / Package extracted", "组件已就绪，正在核对配置...\r\nComponents extracted, checking configuration...");

            // 阶段 4: 迁移用户订阅与 TUN 设置（panel-only 模板无变化时跳过重写，零打扰）
            setProgress(92, "正在迁移用户订阅与设置... / Migrating settings...", "正在保留订阅地址与 TUN 模式状态...\r\nPreserving subscription URLs and TUN mode state...");
            string localConfigPath = Path.Combine(configDir, "config.yaml");
            string localDefaultPath = Path.Combine(configDir, "default.yaml");
            string pkgConfig = Path.Combine(sourceRoot, @"config\config.yaml");
            string pkgDefault = Path.Combine(sourceRoot, @"config\default.yaml");
            string tplPath = File.Exists(pkgConfig) ? pkgConfig : (File.Exists(pkgDefault) ? pkgDefault : "");

            bool skipConfigMigration = false;
            if (isPanelOnly && File.Exists(localDefaultPath) && File.Exists(pkgDefault) && File.Exists(localConfigPath))
            {
                try
                {
                    if (string.Equals(ComputeFileSha256(localDefaultPath), ComputeFileSha256(pkgDefault), StringComparison.OrdinalIgnoreCase))
                    {
                        skipConfigMigration = true;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SelfUpdate.CompareDefaultYaml", ex);
                }
            }

            if (!skipConfigMigration && !string.IsNullOrEmpty(tplPath) && File.Exists(tplPath))
            {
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
                    catch (Exception ex)
                    {
                        AppLogger.Error("SelfUpdate.ReadOldConfig", ex);
                    }
                }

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
                        if (!isPanelOnly)
                        {
                            string staleRuntime = Path.Combine(configDir, "runtime.yaml");
                            if (File.Exists(staleRuntime))
                            {
                                try { File.Delete(staleRuntime); } catch { }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SelfUpdate.MigrateConfig", ex);
                }
            }
            setProgress(94, "用户配置检查完成 / Configuration ready", "订阅地址与系统设置已保留...\r\nSubscriptions and system settings preserved...");

            // 阶段 5: 原子安全替换静态资源与核心文件（严禁吞掉关键文件错误）
            setProgress(96, "正在更新组件文件... / Updating components...", "正在执行带回滚保护的原子替换...\r\nApplying rollback-safe file replacements...");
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
                bool isCritical = relFile.Equals(@"bin\clash-amd64.exe", StringComparison.OrdinalIgnoreCase)
                    || relFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    || relFile.Equals(@"config\default.yaml", StringComparison.OrdinalIgnoreCase);

                string repErr;
                if (!ReplaceFileSafelyWithRollback(file, targetPath, isCritical, out repErr))
                {
                    AppLogger.Error("SelfUpdate.Replace(" + relFile + ")", new Exception(repErr));
                    if (isCritical)
                    {
                        throw new Exception(repErr);
                    }
                }
            }

            // 全量更新门禁：确保核心二进制真实存在且非空，绝不半残重启
            if (!isPanelOnly)
            {
                if (!IsValidPeFile(CoreLifecycleEngine.ClashPath))
                {
                    throw new Exception("更新后核心文件缺失或无效，已中止主程序替换，请检查杀毒软件拦截。\nCore binary (bin\\clash-amd64.exe) is missing or invalid after update; aborted to avoid broken state.");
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
                string exeErr;
                if (!ReplaceFileSafelyWithRollback(pkgExe, currentExe, true, out exeErr))
                {
                    throw new Exception(exeErr);
                }
            }

            setProgress(100, "更新完成，正在启动新版本... / Update complete!", "全部就绪，即将自动重启应用...\r\nAll set, restarting application now...");
            Thread.Sleep(450);
        }
    }
}
