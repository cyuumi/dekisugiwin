using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Xml;
using System.Diagnostics;
using Microsoft.Win32;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Collections.Generic;
using dekisugiwin.Common;
using dekisugiwin.Core;

namespace dekisugiwin.UI.Controls
{
// Vector SVG renderer, group icon painter, node badge/tag parser, floating tooltip, and toast banner.
public class SvgRenderer {
    private static string GetDiskCachePath(string svgXml, int width, int height) {
        try {
            if (string.IsNullOrEmpty(GroupIconHelper.CacheDir)) return null;
            ulong hash = 14695981039346656037UL;
            for (int i = 0; i < svgXml.Length; i++) {
                hash ^= (ulong)svgXml[i];
                hash *= 1099511628211UL;
            }
            return Path.Combine(GroupIconHelper.CacheDir, string.Format("svg_{0:x16}_{1}x{2}.png", hash, width, height));
        } catch {
            return null;
        }
    }
    public static Bitmap RenderSvgToBitmap(string svgXml, int width, int height) {
        if (string.IsNullOrEmpty(svgXml)) return null;
        string cachePath = GetDiskCachePath(svgXml, width, height);
        if (!string.IsNullOrEmpty(cachePath) && File.Exists(cachePath)) {
            try {
                byte[] bytes = File.ReadAllBytes(cachePath);
                using (var ms = new MemoryStream(bytes))
                using (var tmp = new Bitmap(ms)) {
                    return new Bitmap(tmp);
                }
            } catch {}
        }
        Bitmap rendered = RenderSvgWithWpf(svgXml, width, height);
        if (rendered != null && !string.IsNullOrEmpty(cachePath)) {
            try {
                rendered.Save(cachePath, System.Drawing.Imaging.ImageFormat.Png);
            } catch {}
        }
        return rendered;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static Bitmap RenderSvgWithWpf(string svgXml, int width, int height) {
        try {
            double vbX = 0, vbY = 0, vbW = 24, vbH = 24;
            var vbMatch = Regex.Match(svgXml, "viewBox\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
            if (vbMatch.Success) {
                var parts = vbMatch.Groups[1].Value.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4) {
                    double.TryParse(parts[0], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out vbX);
                    double.TryParse(parts[1], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out vbY);
                    double.TryParse(parts[2], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out vbW);
                    double.TryParse(parts[3], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out vbH);
                }
            }
            if (vbW <= 0) vbW = 24;
            if (vbH <= 0) vbH = 24;
            System.Windows.Media.DrawingGroup drawingGroup = new System.Windows.Media.DrawingGroup();
            // 检查 mask 中的圆形剪切 (用于 circle-flags)
            var maskCircle = Regex.Match(svgXml, "<mask[^>]*>.*?<circle[^>]*cx=\"([^\"]+)\"[^>]*cy=\"([^\"]+)\"[^>]*r=\"([^\"]+)\"", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (maskCircle.Success) {
                double mcX, mcY, mcR;
                if (double.TryParse(maskCircle.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out mcX) &&
                    double.TryParse(maskCircle.Groups[2].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out mcY) &&
                    double.TryParse(maskCircle.Groups[3].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out mcR)) {
                    drawingGroup.ClipGeometry = new System.Windows.Media.EllipseGeometry(new System.Windows.Point(mcX, mcY), mcR, mcR);
                }
            }
            // 清理 defs 和 mask，避免干扰
            string cleanSvg = Regex.Replace(svgXml, "<(defs|mask)[^>]*>.*?</\\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            // 提取 <g> 的默认样式（支持 g 上定义的 fill, stroke, stroke-width 继承给子元素）
            string gFill = null;
            string gStroke = null;
            double gStrokeWidth = 1.0;
            var gMatch = Regex.Match(cleanSvg, "<g([^>]*?)>");
            if (gMatch.Success) {
                string gAttrs = gMatch.Groups[1].Value;
                var gFm = Regex.Match(gAttrs, "fill\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (gFm.Success) gFill = gFm.Groups[1].Value;
                var gSm = Regex.Match(gAttrs, "stroke\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (gSm.Success) gStroke = gSm.Groups[1].Value;
                var gSwm = Regex.Match(gAttrs, "stroke-width\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (gSwm.Success) double.TryParse(gSwm.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out gStrokeWidth);
            }
            System.Windows.Media.BrushConverter bc = new System.Windows.Media.BrushConverter();
            using (System.Windows.Media.DrawingContext dc = drawingGroup.Open()) {
                var elemMatches = Regex.Matches(cleanSvg, "<(path|circle|rect|polygon)([^>]*?)(?:/>|>(.*?)</\\1>)", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                foreach (Match em in elemMatches) {
                    string tag = em.Groups[1].Value.ToLower();
                    string attrs = em.Groups[2].Value;
                    // 颜色与画笔解析 (优先自身属性，其次继承 <g>，再次根据 stroke 决定是否默认黑 fill)
                    string fillStr = gFill;
                    var fillMatch = Regex.Match(attrs, "fill\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                    if (fillMatch.Success) {
                        fillStr = fillMatch.Groups[1].Value;
                    } else if (string.IsNullOrEmpty(fillStr)) {
                        if (!attrs.Contains("stroke=") && string.IsNullOrEmpty(gStroke)) fillStr = "#000000";
                    }
                    if (fillStr == "none") fillStr = null;
                    string strokeStr = gStroke;
                    var strokeMatch = Regex.Match(attrs, "stroke\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                    if (strokeMatch.Success) {
                        strokeStr = strokeMatch.Groups[1].Value;
                    }
                    if (strokeStr == "none") strokeStr = null;
                    double strokeWidth = gStrokeWidth;
                    var swMatch = Regex.Match(attrs, "stroke-width\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                    if (swMatch.Success) {
                        double.TryParse(swMatch.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out strokeWidth);
                    }
                    System.Windows.Media.Brush fillBrush = null;
                    if (!string.IsNullOrEmpty(fillStr)) {
                        try { fillBrush = (System.Windows.Media.Brush)bc.ConvertFromString(fillStr); } catch {}
                    }
                    System.Windows.Media.Pen strokePen = null;
                    if (!string.IsNullOrEmpty(strokeStr)) {
                        try {
                            var sc = (System.Windows.Media.Brush)bc.ConvertFromString(strokeStr);
                            strokePen = new System.Windows.Media.Pen(sc, strokeWidth);
                        } catch {}
                    }
                    System.Windows.Media.Geometry geom = null;
                    if (tag == "path") {
                        var dMatch = Regex.Match(attrs, "d\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        if (dMatch.Success) {
                            try { geom = System.Windows.Media.Geometry.Parse(dMatch.Groups[1].Value); } catch {}
                        }
                    } else if (tag == "circle") {
                        double cx = 0, cy = 0, r = 0;
                        var cxM = Regex.Match(attrs, "cx\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        var cyM = Regex.Match(attrs, "cy\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        var rM = Regex.Match(attrs, "r\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        if (cxM.Success) double.TryParse(cxM.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out cx);
                        if (cyM.Success) double.TryParse(cyM.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out cy);
                        if (rM.Success) double.TryParse(rM.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out r);
                        if (r > 0) geom = new System.Windows.Media.EllipseGeometry(new System.Windows.Point(cx, cy), r, r);
                    } else if (tag == "rect") {
                        double rx = 0, ry = 0, rw = 0, rh = 0;
                        var xM = Regex.Match(attrs, "x\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        var yM = Regex.Match(attrs, "y\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        var wM = Regex.Match(attrs, "width\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        var hM = Regex.Match(attrs, "height\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        if (xM.Success) double.TryParse(xM.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out rx);
                        if (yM.Success) double.TryParse(yM.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out ry);
                        if (wM.Success) double.TryParse(wM.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out rw);
                        if (hM.Success) double.TryParse(hM.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out rh);
                        if (rw > 0 && rh > 0) geom = new System.Windows.Media.RectangleGeometry(new System.Windows.Rect(rx, ry, rw, rh));
                    } else if (tag == "polygon") {
                        var pM = Regex.Match(attrs, "points\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        if (pM.Success) {
                            string pts = pM.Groups[1].Value.Trim();
                            var ptArr = pts.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                            if (ptArr.Length >= 4) {
                                string pathD = "M " + ptArr[0] + " " + ptArr[1];
                                for (int i = 2; i + 1 < ptArr.Length; i += 2) {
                                    pathD += " L " + ptArr[i] + " " + ptArr[i + 1];
                                }
                                pathD += " Z";
                                try { geom = System.Windows.Media.Geometry.Parse(pathD); } catch {}
                            }
                        }
                    }
                    if (geom != null) {
                        dc.DrawGeometry(fillBrush, strokePen, geom);
                    }
                }
            }
            double scaleX = (double)width / vbW;
            double scaleY = (double)height / vbH;
            System.Windows.Media.TransformGroup tg = new System.Windows.Media.TransformGroup();
            if (vbX != 0 || vbY != 0) {
                tg.Children.Add(new System.Windows.Media.TranslateTransform(-vbX, -vbY));
            }
            tg.Children.Add(new System.Windows.Media.ScaleTransform(scaleX, scaleY));
            drawingGroup.Transform = tg;
            System.Windows.Media.DrawingVisual drawingVisual = new System.Windows.Media.DrawingVisual();
            using (System.Windows.Media.DrawingContext dc = drawingVisual.RenderOpen()) {
                dc.DrawDrawing(drawingGroup);
            }
            System.Windows.Media.Imaging.RenderTargetBitmap rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(drawingVisual);
            System.Windows.Media.Imaging.PngBitmapEncoder png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using (MemoryStream ms = new MemoryStream()) {
                png.Save(ms);
                ms.Position = 0;
                using (var temp = new Bitmap(ms)) {
                    return new Bitmap(temp);
                }
            }
        } catch {
            return null;
        }
    }
}
public static class GroupIconHelper {
    private const int MaxMemoryCacheEntries = 256;
    private static readonly Dictionary<string, Image> _memoryCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> _cacheOrder = new Queue<string>();
    private static readonly HashSet<string> _inFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> _nameToUrl = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private static readonly object _lock = new object();

    private static void CacheImageLocked(string url, Image bmp) {
        if (string.IsNullOrEmpty(url) || bmp == null) return;
        if (_memoryCache.ContainsKey(url)) return;
        _memoryCache[url] = bmp;
        _cacheOrder.Enqueue(url);
        while (_memoryCache.Count > MaxMemoryCacheEntries && _cacheOrder.Count > 0) {
            string oldest = _cacheOrder.Dequeue();
            // 故意不立即 Dispose：UI 控件 OnPaint 可能仍持有该 Image 引用，立即释放会抛 "Parameter is not valid"，交由 GC 终结器回收。
            _memoryCache.Remove(oldest);
        }
    }
    public static string CacheDir = "";
    public static void RegisterGroupNameIcon(string name, string url) {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) return;
        lock (_lock) {
            _nameToUrl[name] = url;
        }
    }
    public static Image GetIconByNameOrUrl(string name, string directUrl, Control notifyControl) {
        string targetUrl = directUrl;
        if (string.IsNullOrEmpty(targetUrl) && !string.IsNullOrEmpty(name)) {
            lock (_lock) {
                _nameToUrl.TryGetValue(name, out targetUrl);
            }
        }
        if (string.IsNullOrEmpty(targetUrl)) return null;
        return GetIcon(targetUrl, notifyControl);
    }
    public static void Init(string baseDir) {
        try {
            CacheDir = Path.Combine(baseDir, "config", "cache", "icons");
            if (!Directory.Exists(CacheDir)) {
                Directory.CreateDirectory(CacheDir);
            }
        } catch {}
    }
    private static string GetCacheFilePath(string url) {
        if (string.IsNullOrEmpty(CacheDir) || string.IsNullOrEmpty(url)) return null;
        try {
            using (var md5 = System.Security.Cryptography.MD5.Create()) {
                byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(url));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < hash.Length; i++) {
                    sb.Append(hash[i].ToString("x2"));
                }
                return Path.Combine(CacheDir, sb.ToString() + ".png");
            }
        } catch {
            return null;
        }
    }
    public static Image GetIcon(string url, Control notifyControl) {
        if (string.IsNullOrEmpty(url)) return null;
        lock (_lock) {
            Image cached;
            if (_memoryCache.TryGetValue(url, out cached)) {
                return cached;
            }
        }
        string filePath = GetCacheFilePath(url);
        if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath)) {
            try {
                byte[] bytes = File.ReadAllBytes(filePath);
                using (var ms = new MemoryStream(bytes)) {
                    Bitmap diskBmp;
                    using (var temp = new Bitmap(ms)) {
                        diskBmp = new Bitmap(temp);
                    }
                    lock (_lock) {
                        CacheImageLocked(url, diskBmp);
                        Image existing;
                        if (_memoryCache.TryGetValue(url, out existing)) {
                            if (!object.ReferenceEquals(existing, diskBmp)) {
                                try { diskBmp.Dispose(); } catch {}
                                return existing;
                            }
                        }
                    }
                    return diskBmp;
                }
            } catch {}
        }
        bool startNew = false;
        lock (_lock) {
            if (!_inFlight.Contains(url)) {
                _inFlight.Add(url);
                startNew = true;
            }
        }
        if (startNew) {
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    DownloadAndCache(url, filePath, notifyControl);
                } catch {}
                finally {
                    lock (_lock) {
                        _inFlight.Remove(url);
                    }
                }
            });
        }
        return null;
    }
    public static void PreloadIcons(System.Collections.IEnumerable urls) {
        if (urls == null) return;
        foreach (object obj in urls) {
            string u = obj as string;
            if (!string.IsNullOrEmpty(u)) {
                GetIcon(u, null);
            }
        }
    }
    private static void DownloadAndCache(string url, string filePath, Control notifyControl) {
        try {
            var req = (HttpWebRequest)WebRequest.Create(url);
            if (url.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) >= 0 || url.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) >= 0) {
                req.Proxy = null;
            }
            req.Timeout = 6000;
            req.ReadWriteTimeout = 6000;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
            using (var resp = req.GetResponse())
            using (var st = resp.GetResponseStream())
            using (var ms = new MemoryStream()) {
                st.CopyTo(ms);
                byte[] rawBytes = ms.ToArray();
                if (rawBytes.Length == 0) return;
                string textPrefix = "";
                int checkLen = Math.Min(rawBytes.Length, 128);
                textPrefix = Encoding.UTF8.GetString(rawBytes, 0, checkLen).TrimStart();
                Bitmap resultBmp = null;
                bool isSvg = url.IndexOf(".svg", StringComparison.OrdinalIgnoreCase) >= 0 || textPrefix.StartsWith("<svg", StringComparison.OrdinalIgnoreCase);
                if (isSvg) {
                    string svgText = Encoding.UTF8.GetString(rawBytes);
                    resultBmp = SvgRenderer.RenderSvgToBitmap(svgText, 36, 36);
                } else {
                    try {
                        using (var imgStream = new MemoryStream(rawBytes)) {
                            using (var origImg = Image.FromStream(imgStream)) {
                                resultBmp = new Bitmap(36, 36);
                                using (Graphics g = Graphics.FromImage(resultBmp)) {
                                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                    g.DrawImage(origImg, 0, 0, 36, 36);
                                }
                            }
                        }
                    } catch {}
                }
                if (resultBmp != null) {
                    bool stored = false;
                    lock (_lock) {
                        if (!_memoryCache.ContainsKey(url)) {
                            CacheImageLocked(url, resultBmp);
                            stored = true;
                        }
                    }
                    if (!stored) {
                        try { resultBmp.Dispose(); } catch {}
                    }
                    if (!string.IsNullOrEmpty(filePath)) {
                        try {
                            resultBmp.Save(filePath, System.Drawing.Imaging.ImageFormat.Png);
                        } catch {}
                    }
                    if (notifyControl != null && !notifyControl.IsDisposed) {
                        try {
                            notifyControl.BeginInvoke(new Action(() => {
                                if (!notifyControl.IsDisposed) {
                                    notifyControl.Invalidate();
                                }
                            }));
                        } catch {}
                    }
                }
            }
        } catch {}
    }
}

public enum BadgeKind {
    Japan, HongKong, Taiwan, Singapore, UnitedStates, Korea, UnitedKingdom, Germany, France, Canada, Australia,
    China, Russia, Netherlands, India, Switzerland, Turkey, Brazil, Italy, Spain, Sweden, Poland, Vietnam, Thailand, Malaysia, Philippines, Indonesia, Argentina, Ukraine,
    Direct, Reject, Selector, UrlTest, LoadBalance, Fallback,
    Ai, Apple, YouTube, Telegram, GitHub, BiliBili, Twitter, Spotify, Netflix, Xiaohongshu, Douyin, WeChat, Alipay,
    DefaultNode, DefaultGroup
}
public sealed class EmojiBadgeCatalogItem {
    public BadgeKind Kind { get; private set; }
    public string Code { get; private set; }
    public string Emoji { get; private set; }
    public string LabelZh { get; private set; }
    public string LabelEn { get; private set; }

    public EmojiBadgeCatalogItem(BadgeKind kind, string code, string emoji, string labelZh, string labelEn) {
        Kind = kind;
        Code = code;
        Emoji = emoji;
        LabelZh = labelZh;
        LabelEn = labelEn;
    }
}
public class NodeBadgeHelper {
    private static string MakeFlagEmoji(char c1, char c2) {
        char lo1 = (char)(0xDDE6 + (c1 - 'A'));
        char lo2 = (char)(0xDDE6 + (c2 - 'A'));
        return new string(new char[] { '\uD83C', lo1, '\uD83C', lo2 });
    }
    public static readonly EmojiBadgeCatalogItem[] FlagPickerItems = new EmojiBadgeCatalogItem[] {
        new EmojiBadgeCatalogItem(BadgeKind.UnitedStates, "US", MakeFlagEmoji('U', 'S'), "美国", "United States"),
        new EmojiBadgeCatalogItem(BadgeKind.Japan, "JP", MakeFlagEmoji('J', 'P'), "日本", "Japan"),
        new EmojiBadgeCatalogItem(BadgeKind.HongKong, "HK", MakeFlagEmoji('H', 'K'), "香港", "Hong Kong"),
        new EmojiBadgeCatalogItem(BadgeKind.Taiwan, "TW", MakeFlagEmoji('T', 'W'), "台湾", "Taiwan"),
        new EmojiBadgeCatalogItem(BadgeKind.Singapore, "SG", MakeFlagEmoji('S', 'G'), "新加坡", "Singapore"),
        new EmojiBadgeCatalogItem(BadgeKind.Korea, "KR", MakeFlagEmoji('K', 'R'), "韩国", "Korea"),
        new EmojiBadgeCatalogItem(BadgeKind.UnitedKingdom, "GB", MakeFlagEmoji('G', 'B'), "英国", "United Kingdom"),
        new EmojiBadgeCatalogItem(BadgeKind.Germany, "DE", MakeFlagEmoji('D', 'E'), "德国", "Germany"),
        new EmojiBadgeCatalogItem(BadgeKind.France, "FR", MakeFlagEmoji('F', 'R'), "法国", "France"),
        new EmojiBadgeCatalogItem(BadgeKind.Canada, "CA", MakeFlagEmoji('C', 'A'), "加拿大", "Canada"),
        new EmojiBadgeCatalogItem(BadgeKind.Australia, "AU", MakeFlagEmoji('A', 'U'), "澳大利亚", "Australia"),
        new EmojiBadgeCatalogItem(BadgeKind.China, "CN", MakeFlagEmoji('C', 'N'), "中国", "China"),
        new EmojiBadgeCatalogItem(BadgeKind.Russia, "RU", MakeFlagEmoji('R', 'U'), "俄罗斯", "Russia"),
        new EmojiBadgeCatalogItem(BadgeKind.Netherlands, "NL", MakeFlagEmoji('N', 'L'), "荷兰", "Netherlands"),
        new EmojiBadgeCatalogItem(BadgeKind.India, "IN", MakeFlagEmoji('I', 'N'), "印度", "India"),
        new EmojiBadgeCatalogItem(BadgeKind.Switzerland, "CH", MakeFlagEmoji('C', 'H'), "瑞士", "Switzerland"),
        new EmojiBadgeCatalogItem(BadgeKind.Turkey, "TR", MakeFlagEmoji('T', 'R'), "土耳其", "Turkey"),
        new EmojiBadgeCatalogItem(BadgeKind.Brazil, "BR", MakeFlagEmoji('B', 'R'), "巴西", "Brazil"),
        new EmojiBadgeCatalogItem(BadgeKind.Italy, "IT", MakeFlagEmoji('I', 'T'), "意大利", "Italy"),
        new EmojiBadgeCatalogItem(BadgeKind.Spain, "ES", MakeFlagEmoji('E', 'S'), "西班牙", "Spain"),
        new EmojiBadgeCatalogItem(BadgeKind.Sweden, "SE", MakeFlagEmoji('S', 'E'), "瑞典", "Sweden"),
        new EmojiBadgeCatalogItem(BadgeKind.Poland, "PL", MakeFlagEmoji('P', 'L'), "波兰", "Poland"),
        new EmojiBadgeCatalogItem(BadgeKind.Vietnam, "VN", MakeFlagEmoji('V', 'N'), "越南", "Vietnam"),
        new EmojiBadgeCatalogItem(BadgeKind.Thailand, "TH", MakeFlagEmoji('T', 'H'), "泰国", "Thailand"),
        new EmojiBadgeCatalogItem(BadgeKind.Malaysia, "MY", MakeFlagEmoji('M', 'Y'), "马来西亚", "Malaysia"),
        new EmojiBadgeCatalogItem(BadgeKind.Philippines, "PH", MakeFlagEmoji('P', 'H'), "菲律宾", "Philippines"),
        new EmojiBadgeCatalogItem(BadgeKind.Indonesia, "ID", MakeFlagEmoji('I', 'D'), "印度尼西亚", "Indonesia"),
        new EmojiBadgeCatalogItem(BadgeKind.Argentina, "AR", MakeFlagEmoji('A', 'R'), "阿根廷", "Argentina"),
        new EmojiBadgeCatalogItem(BadgeKind.Ukraine, "UA", MakeFlagEmoji('U', 'A'), "乌克兰", "Ukraine"),
        new EmojiBadgeCatalogItem(BadgeKind.Direct, "GL", "\uD83C\uDF10", "地球/直连", "Globe / Direct")
    };
    public static bool IsFlagBadge(BadgeKind kind) {
        switch (kind) {
            case BadgeKind.Japan:
            case BadgeKind.HongKong:
            case BadgeKind.Taiwan:
            case BadgeKind.Singapore:
            case BadgeKind.UnitedStates:
            case BadgeKind.Korea:
            case BadgeKind.UnitedKingdom:
            case BadgeKind.Germany:
            case BadgeKind.France:
            case BadgeKind.Canada:
            case BadgeKind.Australia:
            case BadgeKind.China:
            case BadgeKind.Russia:
            case BadgeKind.Netherlands:
            case BadgeKind.India:
            case BadgeKind.Switzerland:
            case BadgeKind.Turkey:
            case BadgeKind.Brazil:
            case BadgeKind.Italy:
            case BadgeKind.Spain:
            case BadgeKind.Sweden:
            case BadgeKind.Poland:
            case BadgeKind.Vietnam:
            case BadgeKind.Thailand:
            case BadgeKind.Malaysia:
            case BadgeKind.Philippines:
            case BadgeKind.Indonesia:
            case BadgeKind.Argentina:
            case BadgeKind.Ukraine:
                return true;
            default:
                return false;
        }
    }
    public static string CleanNodeName(string name) {
        if (string.IsNullOrEmpty(name)) return "";
        string s = name;
        // 1. 移除多字节 Emoji (U+1F000 - U+1FFFF) 包括旗帜区域指示符等
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\uD83C[\uDF00-\uDFFF]|\uD83D[\uDC00-\uDE4F]|\uD83D[\uDE80-\uDEFF]|\uD83E[\uDD00-\uDDFF]|\uD83C[\uDDE6-\uDDFF]", "");
        // 2. 移除常用杂项符号、几何符号、箭头
        s = System.Text.RegularExpressions.Regex.Replace(s, @"[\u2600-\u27BF\u2B50\u231A-\u23F3\u25A0-\u25FF\u2B05-\u2B07\u2934\u2935\u3297\u3299\u3030\u303D\u00A9\u00AE\u2122]", "");
        // 3. 关键：移除变体选择符 (Variation Selectors 如 U+FE0F) 与零宽字符
        s = System.Text.RegularExpressions.Regex.Replace(s, @"[\uFE00-\uFE0F\u200B-\u200D\u200E\u200F\u202A-\u202E]", "");
        // 4. 清理多余空格
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }
    private static bool TryMapCountryCodeToBadge(char c1, char c2, out BadgeKind kind) {
        string code = new string(new char[] { c1, c2 });
        switch (code) {
            case "US": kind = BadgeKind.UnitedStates; return true;
            case "JP": kind = BadgeKind.Japan; return true;
            case "HK": kind = BadgeKind.HongKong; return true;
            case "TW": kind = BadgeKind.Taiwan; return true;
            case "SG": kind = BadgeKind.Singapore; return true;
            case "KR": kind = BadgeKind.Korea; return true;
            case "GB":
            case "UK": kind = BadgeKind.UnitedKingdom; return true;
            case "DE": kind = BadgeKind.Germany; return true;
            case "FR": kind = BadgeKind.France; return true;
            case "CA": kind = BadgeKind.Canada; return true;
            case "AU": kind = BadgeKind.Australia; return true;
            case "CN": kind = BadgeKind.China; return true;
            case "RU": kind = BadgeKind.Russia; return true;
            case "NL": kind = BadgeKind.Netherlands; return true;
            case "IN": kind = BadgeKind.India; return true;
            case "CH": kind = BadgeKind.Switzerland; return true;
            case "TR": kind = BadgeKind.Turkey; return true;
            case "BR": kind = BadgeKind.Brazil; return true;
            case "IT": kind = BadgeKind.Italy; return true;
            case "ES": kind = BadgeKind.Spain; return true;
            case "SE": kind = BadgeKind.Sweden; return true;
            case "PL": kind = BadgeKind.Poland; return true;
            case "VN": kind = BadgeKind.Vietnam; return true;
            case "TH": kind = BadgeKind.Thailand; return true;
            case "MY": kind = BadgeKind.Malaysia; return true;
            case "PH": kind = BadgeKind.Philippines; return true;
            case "ID": kind = BadgeKind.Indonesia; return true;
            case "AR": kind = BadgeKind.Argentina; return true;
            case "UA": kind = BadgeKind.Ukraine; return true;
            default: kind = BadgeKind.DefaultNode; return false;
        }
    }
    public static bool TryParseEmojiBadge(string text, int index, out int charLen, out BadgeKind kind) {
        charLen = 0;
        kind = BadgeKind.DefaultNode;
        if (string.IsNullOrEmpty(text) || index < 0 || index >= text.Length) return false;
        if (text[index] != '\uD83C' || index + 1 >= text.Length) return false;
        char low = text[index + 1];
        // 1. 地球 Emoji: 🌍(DF0D) 🌎(DF0E) 🌏(DF0F) 🌐(DF10)
        if (low >= '\uDF0D' && low <= '\uDF10') {
            charLen = (index + 2 < text.Length && text[index + 2] == '\uFE0F') ? 3 : 2;
            kind = BadgeKind.Direct;
            return true;
        }
        // 2. 国家/地区旗帜 (两个 Regional Indicator 代理对)
        if (low >= '\uDDE6' && low <= '\uDDFF' &&
            index + 3 < text.Length &&
            text[index + 2] == '\uD83C' &&
            text[index + 3] >= '\uDDE6' && text[index + 3] <= '\uDDFF') {
            char c1 = (char)('A' + (low - '\uDDE6'));
            char c2 = (char)('A' + (text[index + 3] - '\uDDE6'));
            if (TryMapCountryCodeToBadge(c1, c2, out kind)) {
                charLen = (index + 4 < text.Length && text[index + 4] == '\uFE0F') ? 5 : 4;
                return true;
            }
        }
        return false;
    }
    private static bool HasToken(string s, string token) {
        return System.Text.RegularExpressions.Regex.IsMatch(s, @"(^|[^a-z])" + token + @"([^a-z]|$)");
    }
    public static BadgeKind DetectKind(string name, string type) {
        string t = (type ?? "").ToUpper();
        string raw = name ?? "";
        string n = raw.ToLower();
        string clean = CleanNodeName(n);
        // 1. 明确内置与功能策略优先 (避免 Auto 误中 au，或 Free Nodes 误中 fr/de)
        if (clean == "direct" || n.Contains("直连") || t == "DIRECT") return BadgeKind.Direct;
        if (clean == "reject" || n.Contains("拒绝") || t == "REJECT") return BadgeKind.Reject;
        if (clean == "auto" || n.Contains("延迟最低") || n.Contains("urltest")) return BadgeKind.UrlTest;
        if (clean == "loadbalance" || clean == "load balance" || n.Contains("负载均衡") || n.Contains("loadbalance")) return BadgeKind.LoadBalance;
        if (clean == "fallback" || n.Contains("故障转移")) return BadgeKind.Fallback;
        if (clean == "main proxy") return BadgeKind.Selector;
        // 1.5 优先识别名称中的国旗 Emoji (如 "🇺🇸 洛杉矶 01")
        for (int i = 0; i < raw.Length; i++) {
            int eLen;
            BadgeKind eKind;
            if (TryParseEmojiBadge(raw, i, out eLen, out eKind)) {
                if (eKind != BadgeKind.Direct) return eKind;
                i += eLen - 1;
            }
        }
        // 2. 地区匹配 (使用词边界匹配两字母国家码，防误判 English 策略名)
        if (n.Contains("日本") || n.Contains("japan") || n.Contains("tokyo") || n.Contains("osaka") || HasToken(n, "jp") || n.Contains("jpix")) return BadgeKind.Japan;
        if (n.Contains("香港") || n.Contains("hongkong") || n.Contains("hong kong") || HasToken(n, "hk") || n.Contains("hkbn") || n.Contains("hkt")) return BadgeKind.HongKong;
        if (n.Contains("台湾") || n.Contains("台北") || n.Contains("taiwan") || HasToken(n, "tw")) return BadgeKind.Taiwan;
        if (n.Contains("狮城") || n.Contains("新加坡") || n.Contains("singapore") || HasToken(n, "sg")) return BadgeKind.Singapore;
        if (n.Contains("美国") || n.Contains("united states") || n.Contains("america") || HasToken(n, "us")) return BadgeKind.UnitedStates;
        if (n.Contains("韩国") || n.Contains("首尔") || n.Contains("korea") || HasToken(n, "kr")) return BadgeKind.Korea;
        if (n.Contains("英国") || n.Contains("伦敦") || n.Contains("united kingdom") || HasToken(n, "uk")) return BadgeKind.UnitedKingdom;
        if (n.Contains("德国") || n.Contains("法兰克福") || n.Contains("germany") || HasToken(n, "de")) return BadgeKind.Germany;
        if (n.Contains("法国") || n.Contains("巴黎") || n.Contains("france") || HasToken(n, "fr")) return BadgeKind.France;
        if (n.Contains("加拿大") || n.Contains("canada") || HasToken(n, "ca")) return BadgeKind.Canada;
        if (n.Contains("澳大利亚") || n.Contains("澳洲") || n.Contains("悉尼") || n.Contains("australia") || HasToken(n, "au")) return BadgeKind.Australia;
        // 2.5 新增常用地区（仅使用中文名与完整英文名/城市名，避免短 2 字母词误匹配）
        if (n.Contains("印度尼西亚") || n.Contains("印尼") || n.Contains("雅加达") || n.Contains("indonesia") || n.Contains("jakarta")) return BadgeKind.Indonesia;
        if (n.Contains("中国") || n.Contains("china") || n.Contains("beijing") || n.Contains("shanghai") || n.Contains("shenzhen") || n.Contains("guangzhou")) return BadgeKind.China;
        if (n.Contains("俄罗斯") || n.Contains("莫斯科") || n.Contains("russia") || n.Contains("moscow")) return BadgeKind.Russia;
        if (n.Contains("荷兰") || n.Contains("阿姆斯特丹") || n.Contains("netherlands") || n.Contains("amsterdam") || n.Contains("holland")) return BadgeKind.Netherlands;
        if (n.Contains("印度") || n.Contains("孟买") || n.Contains("新德里") || n.Contains("india") || n.Contains("mumbai") || n.Contains("bangalore") || n.Contains("delhi")) return BadgeKind.India;
        if (n.Contains("瑞士") || n.Contains("苏黎世") || n.Contains("switzerland") || n.Contains("zurich") || n.Contains("geneva")) return BadgeKind.Switzerland;
        if (n.Contains("土耳其") || n.Contains("伊斯坦布尔") || n.Contains("turkey") || n.Contains("turkiye") || n.Contains("istanbul")) return BadgeKind.Turkey;
        if (n.Contains("巴西") || n.Contains("圣保罗") || n.Contains("brazil") || n.Contains("brasil") || n.Contains("sao paulo")) return BadgeKind.Brazil;
        if (n.Contains("意大利") || n.Contains("米兰") || n.Contains("罗马") || n.Contains("italy") || n.Contains("milan") || n.Contains("rome")) return BadgeKind.Italy;
        if (n.Contains("西班牙") || n.Contains("马德里") || n.Contains("巴塞罗那") || n.Contains("spain") || n.Contains("madrid") || n.Contains("barcelona")) return BadgeKind.Spain;
        if (n.Contains("瑞典") || n.Contains("斯德哥尔摩") || n.Contains("sweden") || n.Contains("stockholm")) return BadgeKind.Sweden;
        if (n.Contains("波兰") || n.Contains("华沙") || n.Contains("poland") || n.Contains("warsaw")) return BadgeKind.Poland;
        if (n.Contains("越南") || n.Contains("胡志明") || n.Contains("河内") || n.Contains("vietnam") || n.Contains("hanoi") || n.Contains("ho chi minh")) return BadgeKind.Vietnam;
        if (n.Contains("泰国") || n.Contains("曼谷") || n.Contains("thailand") || n.Contains("bangkok")) return BadgeKind.Thailand;
        if (n.Contains("马来西亚") || n.Contains("大马") || n.Contains("吉隆坡") || n.Contains("malaysia") || n.Contains("kuala lumpur")) return BadgeKind.Malaysia;
        if (n.Contains("菲律宾") || n.Contains("马尼拉") || n.Contains("philippines") || n.Contains("manila")) return BadgeKind.Philippines;
        if (n.Contains("阿根廷") || n.Contains("布宜诺斯艾利斯") || n.Contains("argentina") || n.Contains("buenos aires")) return BadgeKind.Argentina;
        if (n.Contains("乌克兰") || n.Contains("基辅") || n.Contains("ukraine") || n.Contains("kyiv") || n.Contains("kiev")) return BadgeKind.Ukraine;
        // 3. 应用分类匹配 (使用边界匹配避免 "main" 包含 "ai")
        if (n.Contains("youtube")) return BadgeKind.YouTube;
        if (n.Contains("telegram") || HasToken(n, "tg")) return BadgeKind.Telegram;
        if (n.Contains("github")) return BadgeKind.GitHub;
        if (n.Contains("bilibili") || n.Contains("b站")) return BadgeKind.BiliBili;
        if (n.Contains("twitter") || n == "x") return BadgeKind.Twitter;
        if (n.Contains("spotify")) return BadgeKind.Spotify;
        if (n.Contains("netflix")) return BadgeKind.Netflix;
        if (n.Contains("小红书") || n.Contains("xiaohongshu") || n.Contains("rednote")) return BadgeKind.Xiaohongshu;
        if (n.Contains("抖音") || n.Contains("douyin") || n.Contains("tiktok")) return BadgeKind.Douyin;
        if (n.Contains("微信") || n.Contains("wechat")) return BadgeKind.WeChat;
        if (n.Contains("支付宝") || n.Contains("alipay")) return BadgeKind.Alipay;
        if (n.Contains("apple")) return BadgeKind.Apple;
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"(^|[^a-z])ai([^a-z]|$)") || n.Contains("openai") || n.Contains("chatgpt") || n.Contains("claude")) return BadgeKind.Ai;
        // 4. 通用策略类型兜底
        if (t == "URLTEST") return BadgeKind.UrlTest;
        if (t == "LOADBALANCE") return BadgeKind.LoadBalance;
        if (t == "FALLBACK") return BadgeKind.Fallback;
        if (t == "SELECTOR") return BadgeKind.Selector;
        return BadgeKind.DefaultNode;
    }
    private static PointF[] BuildStarPoints(float cx, float cy, float outerR, float innerR) {
        return BuildNStarPoints(cx, cy, outerR, innerR, 5);
    }
    private static PointF[] BuildNStarPoints(float cx, float cy, float outerR, float innerR, int points) {
        int count = points * 2;
        PointF[] pts = new PointF[count];
        for (int i = 0; i < count; i++) {
            double ang = -Math.PI / 2.0 + i * (Math.PI / points);
            float r = (i % 2 == 0) ? outerR : innerR;
            pts[i] = new PointF(cx + (float)(Math.Cos(ang) * r), cy + (float)(Math.Sin(ang) * r));
        }
        return pts;
    }
    public static void DrawBadge(Graphics g, float x, float y, float size, BadgeKind kind) {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF rect = new RectangleF(x, y, size, size);
        using (GraphicsPath clip = new GraphicsPath()) {
            clip.AddEllipse(rect);
            GraphicsState state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            switch (kind) {
                case BadgeKind.Japan:
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, rect);
                    float rSize = size * 0.52f;
                    using (SolidBrush bRed = new SolidBrush(Color.FromArgb(188, 0, 45))) {
                        g.FillEllipse(bRed, x + (size - rSize) / 2f, y + (size - rSize) / 2f, rSize, rSize);
                    }
                    break;
                case BadgeKind.HongKong:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(218, 37, 29))) g.FillRectangle(bR, rect);
                    float cX = x + size / 2f;
                    float cY = y + size / 2f;
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        for (int i = 0; i < 5; i++) {
                            float deg = i * 72f - 90f;
                            GraphicsState petalSt = g.Save();
                            g.TranslateTransform(cX, cY);
                            g.RotateTransform(deg);
                            g.FillEllipse(bW, size * 0.04f, -size * 0.085f, size * 0.30f, size * 0.17f);
                            g.Restore(petalSt);
                        }
                    }
                    using (SolidBrush bDot = new SolidBrush(Color.FromArgb(218, 37, 29))) {
                        float cd = Math.Max(1.0f, size * 0.09f);
                        g.FillEllipse(bDot, cX - cd / 2f, cY - cd / 2f, cd, cd);
                    }
                    break;
                case BadgeKind.Taiwan:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(220, 30, 45))) g.FillRectangle(bR, rect);
                    RectangleF blueRect = new RectangleF(x, y, size * 0.56f, size * 0.56f);
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(0, 41, 140))) g.FillRectangle(bB, blueRect);
                    using (SolidBrush bSun = new SolidBrush(Color.White)) {
                        float scx = x + size * 0.30f;
                        float scy = y + size * 0.30f;
                        g.FillPolygon(bSun, BuildNStarPoints(scx, scy, size * 0.19f, size * 0.095f, 8));
                    }
                    break;
                case BadgeKind.Singapore:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(220, 30, 45))) g.FillRectangle(bR, x, y, size, size / 2f);
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, x, y + size / 2f, size, size / 2f);
                    using (SolidBrush bMoon = new SolidBrush(Color.White)) {
                        g.FillEllipse(bMoon, x + size * 0.16f, y + size * 0.12f, size * 0.28f, size * 0.28f);
                        using (SolidBrush bCut = new SolidBrush(Color.FromArgb(220, 30, 45))) {
                            g.FillEllipse(bCut, x + size * 0.23f, y + size * 0.12f, size * 0.24f, size * 0.28f);
                        }
                        float sDot = Math.Max(0.75f, size * 0.055f);
                        float starCx = x + size * 0.53f;
                        float starCy = y + size * 0.26f;
                        float starRing = size * 0.105f;
                        for (int i = 0; i < 5; i++) {
                            double ang = -Math.PI / 2.0 + i * (Math.PI * 2.0 / 5.0);
                            float sx = starCx + (float)(Math.Cos(ang) * starRing) - sDot / 2f;
                            float sy = starCy + (float)(Math.Sin(ang) * starRing) - sDot / 2f;
                            g.FillEllipse(bMoon, sx, sy, sDot, sDot);
                        }
                    }
                    break;
                case BadgeKind.UnitedStates:
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, rect);
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(178, 34, 52))) {
                        float stH = size / 7f;
                        g.FillRectangle(bR, x, y, size, stH);
                        g.FillRectangle(bR, x, y + stH * 2f, size, stH);
                        g.FillRectangle(bR, x, y + stH * 4f, size, stH);
                        g.FillRectangle(bR, x, y + stH * 6f, size, stH + 0.5f);
                    }
                    float cantonW = size * 0.52f;
                    float cantonH = size * (4f / 7f);
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(60, 59, 110))) {
                        g.FillRectangle(bB, x, y, cantonW, cantonH);
                    }
                    using (SolidBrush bStar = new SolidBrush(Color.White)) {
                        float dot = Math.Max(0.9f, size * 0.07f);
                        g.FillEllipse(bStar, x + size * 0.18f, y + size * 0.16f, dot, dot);
                        g.FillEllipse(bStar, x + size * 0.34f, y + size * 0.16f, dot, dot);
                        g.FillEllipse(bStar, x + size * 0.18f, y + size * 0.34f, dot, dot);
                        g.FillEllipse(bStar, x + size * 0.34f, y + size * 0.34f, dot, dot);
                    }
                    break;
                case BadgeKind.Korea:
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, rect);
                    float kCx = x + size / 2f;
                    float kCy = y + size / 2f;
                    float kR = size * 0.24f;
                    float kD = kR * 2f;
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(205, 46, 58)))
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(0, 71, 160))) {
                        g.FillPie(bR, kCx - kR, kCy - kR, kD, kD, 180, 180);
                        g.FillPie(bB, kCx - kR, kCy - kR, kD, kD, 0, 180);
                        g.FillEllipse(bR, kCx - kR, kCy - kR / 2f, kR, kR);
                        g.FillEllipse(bB, kCx, kCy - kR / 2f, kR, kR);
                    }
                    float triW = Math.Max(0.65f, size * 0.05f);
                    float triOff = size * 0.27f;
                    float triLen = size * 0.095f;
                    float triGap = size * 0.075f;
                    using (Pen pTri = new Pen(Color.FromArgb(25, 25, 28), triW)) {
                        int[] sxArr = new int[] { -1, 1, -1, 1 };
                        int[] syArr = new int[] { -1, -1, 1, 1 };
                        for (int i = 0; i < 4; i++) {
                            float ang = (float)(Math.Atan2(syArr[i], sxArr[i]) * 180.0 / Math.PI) + 90f;
                            GraphicsState triSt = g.Save();
                            g.TranslateTransform(kCx + sxArr[i] * triOff, kCy + syArr[i] * triOff);
                            g.RotateTransform(ang);
                            g.DrawLine(pTri, -triLen, -triGap / 2f, triLen, -triGap / 2f);
                            g.DrawLine(pTri, -triLen, triGap / 2f, triLen, triGap / 2f);
                            g.Restore(triSt);
                        }
                    }
                    break;
                case BadgeKind.UnitedKingdom:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(1, 33, 105))) g.FillRectangle(bB, rect);
                    using (Pen pW = new Pen(Color.White, Math.Max(1.8f, size * 0.16f))) {
                        g.DrawLine(pW, x, y, x + size, y + size);
                        g.DrawLine(pW, x + size, y, x, y + size);
                    }
                    using (Pen pRd = new Pen(Color.FromArgb(200, 16, 46), Math.Max(0.7f, size * 0.055f))) {
                        g.DrawLine(pRd, x, y, x + size, y + size);
                        g.DrawLine(pRd, x + size, y, x, y + size);
                    }
                    using (Pen pWc = new Pen(Color.White, Math.Max(2.0f, size * 0.21f))) {
                        g.DrawLine(pWc, x + size / 2f, y, x + size / 2f, y + size);
                        g.DrawLine(pWc, x, y + size / 2f, x + size, y + size / 2f);
                    }
                    using (Pen pR = new Pen(Color.FromArgb(200, 16, 46), Math.Max(1.0f, size * 0.105f))) {
                        g.DrawLine(pR, x + size / 2f, y, x + size / 2f, y + size);
                        g.DrawLine(pR, x, y + size / 2f, x + size, y + size / 2f);
                    }
                    break;
                case BadgeKind.Germany:
                    float gH = size / 3f;
                    using (SolidBrush b1 = new SolidBrush(Color.Black)) g.FillRectangle(b1, x, y, size, gH + 0.3f);
                    using (SolidBrush b2 = new SolidBrush(Color.FromArgb(221, 0, 0))) g.FillRectangle(b2, x, y + gH, size, gH + 0.3f);
                    using (SolidBrush b3 = new SolidBrush(Color.FromArgb(255, 206, 0))) g.FillRectangle(b3, x, y + gH * 2f, size, gH + 0.5f);
                    break;
                case BadgeKind.France:
                    float fW = size / 3f;
                    using (SolidBrush b1 = new SolidBrush(Color.FromArgb(0, 35, 149))) g.FillRectangle(b1, x, y, fW + 0.3f, size);
                    using (SolidBrush b2 = new SolidBrush(Color.White)) g.FillRectangle(b2, x + fW, y, fW + 0.3f, size);
                    using (SolidBrush b3 = new SolidBrush(Color.FromArgb(237, 41, 57))) g.FillRectangle(b3, x + fW * 2f, y, fW + 0.5f, size);
                    break;
                case BadgeKind.Canada:
                    float cW = size / 4f;
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(255, 0, 0))) {
                        g.FillRectangle(bR, x, y, cW, size);
                        g.FillRectangle(bR, x + size - cW, y, cW, size);
                    }
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, x + cW, y, size - cW * 2f, size);
                    using (SolidBrush bR2 = new SolidBrush(Color.FromArgb(255, 0, 0))) g.FillEllipse(bR2, x + size * 0.36f, y + size * 0.36f, size * 0.28f, size * 0.28f);
                    break;
                case BadgeKind.Australia:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(0, 0, 139))) g.FillRectangle(bB, rect);
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        float d1 = Math.Max(1.6f, size * 0.16f);
                        float d2 = Math.Max(1.2f, size * 0.12f);
                        g.FillEllipse(bW, x + size * 0.22f, y + size * 0.62f, d1, d1);
                        g.FillEllipse(bW, x + size * 0.68f, y + size * 0.26f, d2, d2);
                        g.FillEllipse(bW, x + size * 0.78f, y + size * 0.48f, d2, d2);
                        g.FillEllipse(bW, x + size * 0.64f, y + size * 0.68f, d2, d2);
                    }
                    break;
                case BadgeKind.China:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(222, 41, 16))) g.FillRectangle(bR, rect);
                    using (SolidBrush bY = new SolidBrush(Color.FromArgb(255, 222, 0))) {
                        g.FillPolygon(bY, BuildStarPoints(x + size * 0.32f, y + size * 0.36f, size * 0.18f, size * 0.075f));
                        float sd = Math.Max(1.0f, size * 0.075f);
                        g.FillEllipse(bY, x + size * 0.56f, y + size * 0.18f, sd, sd);
                        g.FillEllipse(bY, x + size * 0.66f, y + size * 0.30f, sd, sd);
                        g.FillEllipse(bY, x + size * 0.66f, y + size * 0.44f, sd, sd);
                        g.FillEllipse(bY, x + size * 0.56f, y + size * 0.56f, sd, sd);
                    }
                    break;
                case BadgeKind.Russia:
                    float ruH = size / 3f;
                    using (SolidBrush b1 = new SolidBrush(Color.White)) g.FillRectangle(b1, x, y, size, ruH + 0.3f);
                    using (SolidBrush b2 = new SolidBrush(Color.FromArgb(0, 57, 166))) g.FillRectangle(b2, x, y + ruH, size, ruH + 0.3f);
                    using (SolidBrush b3 = new SolidBrush(Color.FromArgb(213, 43, 30))) g.FillRectangle(b3, x, y + ruH * 2f, size, ruH + 0.5f);
                    break;
                case BadgeKind.Netherlands:
                    float nlH = size / 3f;
                    using (SolidBrush b1 = new SolidBrush(Color.FromArgb(174, 28, 40))) g.FillRectangle(b1, x, y, size, nlH + 0.3f);
                    using (SolidBrush b2 = new SolidBrush(Color.White)) g.FillRectangle(b2, x, y + nlH, size, nlH + 0.3f);
                    using (SolidBrush b3 = new SolidBrush(Color.FromArgb(33, 70, 139))) g.FillRectangle(b3, x, y + nlH * 2f, size, nlH + 0.5f);
                    break;
                case BadgeKind.India:
                    float inH = size / 3f;
                    using (SolidBrush b1 = new SolidBrush(Color.FromArgb(255, 153, 51))) g.FillRectangle(b1, x, y, size, inH + 0.3f);
                    using (SolidBrush b2 = new SolidBrush(Color.White)) g.FillRectangle(b2, x, y + inH, size, inH + 0.3f);
                    using (SolidBrush b3 = new SolidBrush(Color.FromArgb(19, 136, 8))) g.FillRectangle(b3, x, y + inH * 2f, size, inH + 0.5f);
                    float wh = size * 0.24f;
                    using (Pen pCh = new Pen(Color.FromArgb(0, 0, 128), Math.Max(0.8f, size * 0.06f))) {
                        g.DrawEllipse(pCh, x + (size - wh) / 2f, y + (size - wh) / 2f, wh, wh);
                    }
                    break;
                case BadgeKind.Switzerland:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(218, 41, 28))) g.FillRectangle(bR, rect);
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        g.FillRectangle(bW, x + size * 0.40f, y + size * 0.20f, size * 0.20f, size * 0.60f);
                        g.FillRectangle(bW, x + size * 0.20f, y + size * 0.40f, size * 0.60f, size * 0.20f);
                    }
                    break;
                case BadgeKind.Turkey:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(227, 10, 23))) g.FillRectangle(bR, rect);
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        g.FillEllipse(bW, x + size * 0.22f, y + size * 0.26f, size * 0.46f, size * 0.48f);
                    }
                    using (SolidBrush bCut = new SolidBrush(Color.FromArgb(227, 10, 23))) {
                        g.FillEllipse(bCut, x + size * 0.32f, y + size * 0.31f, size * 0.38f, size * 0.38f);
                    }
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        g.FillPolygon(bW, BuildStarPoints(x + size * 0.68f, y + size * 0.50f, size * 0.13f, size * 0.055f));
                    }
                    break;
                case BadgeKind.Brazil:
                    using (SolidBrush bG = new SolidBrush(Color.FromArgb(0, 155, 58))) g.FillRectangle(bG, rect);
                    PointF[] diamond = new PointF[] {
                        new PointF(x + size / 2f, y + size * 0.14f),
                        new PointF(x + size * 0.88f, y + size / 2f),
                        new PointF(x + size / 2f, y + size * 0.86f),
                        new PointF(x + size * 0.12f, y + size / 2f)
                    };
                    using (SolidBrush bY = new SolidBrush(Color.FromArgb(255, 223, 0))) g.FillPolygon(bY, diamond);
                    float brD = size * 0.38f;
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(0, 39, 118))) {
                        g.FillEllipse(bB, x + (size - brD) / 2f, y + (size - brD) / 2f, brD, brD);
                    }
                    using (Pen pBand = new Pen(Color.White, Math.Max(0.8f, size * 0.06f))) {
                        g.DrawLine(pBand, x + size * 0.33f, y + size * 0.48f, x + size * 0.67f, y + size * 0.53f);
                    }
                    break;
                case BadgeKind.Italy:
                    float itW = size / 3f;
                    using (SolidBrush b1 = new SolidBrush(Color.FromArgb(0, 146, 70))) g.FillRectangle(b1, x, y, itW + 0.3f, size);
                    using (SolidBrush b2 = new SolidBrush(Color.White)) g.FillRectangle(b2, x + itW, y, itW + 0.3f, size);
                    using (SolidBrush b3 = new SolidBrush(Color.FromArgb(206, 43, 55))) g.FillRectangle(b3, x + itW * 2f, y, itW + 0.5f, size);
                    break;
                case BadgeKind.Spain:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(170, 21, 27))) g.FillRectangle(bR, rect);
                    using (SolidBrush bY = new SolidBrush(Color.FromArgb(241, 191, 0))) g.FillRectangle(bY, x, y + size * 0.25f, size, size * 0.50f);
                    using (SolidBrush bEm = new SolidBrush(Color.FromArgb(170, 21, 27))) g.FillEllipse(bEm, x + size * 0.26f, y + size * 0.39f, size * 0.16f, size * 0.22f);
                    break;
                case BadgeKind.Sweden:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(0, 106, 167))) g.FillRectangle(bB, rect);
                    using (SolidBrush bY = new SolidBrush(Color.FromArgb(254, 204, 0))) {
                        g.FillRectangle(bY, x + size * 0.30f, y, size * 0.18f, size);
                        g.FillRectangle(bY, x, y + size * 0.41f, size, size * 0.18f);
                    }
                    break;
                case BadgeKind.Poland:
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, x, y, size, size / 2f + 0.3f);
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(220, 20, 60))) g.FillRectangle(bR, x, y + size / 2f, size, size / 2f + 0.5f);
                    break;
                case BadgeKind.Vietnam:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(218, 37, 29))) g.FillRectangle(bR, rect);
                    using (SolidBrush bY = new SolidBrush(Color.FromArgb(255, 255, 0))) {
                        g.FillPolygon(bY, BuildStarPoints(x + size / 2f, y + size * 0.52f, size * 0.28f, size * 0.11f));
                    }
                    break;
                case BadgeKind.Thailand:
                    float thH = size / 6f;
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(165, 25, 49))) {
                        g.FillRectangle(bR, x, y, size, thH + 0.3f);
                        g.FillRectangle(bR, x, y + thH * 5f, size, thH + 0.5f);
                    }
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        g.FillRectangle(bW, x, y + thH, size, thH + 0.3f);
                        g.FillRectangle(bW, x, y + thH * 4f, size, thH + 0.3f);
                    }
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(45, 42, 74))) {
                        g.FillRectangle(bB, x, y + thH * 2f, size, thH * 2f + 0.3f);
                    }
                    break;
                case BadgeKind.Malaysia:
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, rect);
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(204, 0, 1))) {
                        float msH = size / 7f;
                        g.FillRectangle(bR, x, y, size, msH);
                        g.FillRectangle(bR, x, y + msH * 2f, size, msH);
                        g.FillRectangle(bR, x, y + msH * 4f, size, msH);
                        g.FillRectangle(bR, x, y + msH * 6f, size, msH + 0.5f);
                    }
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(1, 0, 102))) {
                        g.FillRectangle(bB, x, y, size * 0.54f, size * (4f / 7f));
                    }
                    using (SolidBrush bY = new SolidBrush(Color.FromArgb(255, 204, 0))) {
                        g.FillEllipse(bY, x + size * 0.14f, y + size * 0.14f, size * 0.24f, size * 0.26f);
                        using (SolidBrush bCut = new SolidBrush(Color.FromArgb(1, 0, 102))) {
                            g.FillEllipse(bCut, x + size * 0.21f, y + size * 0.14f, size * 0.20f, size * 0.26f);
                        }
                    }
                    break;
                case BadgeKind.Philippines:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(0, 56, 168))) g.FillRectangle(bB, x, y, size, size / 2f + 0.3f);
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(206, 17, 38))) g.FillRectangle(bR, x, y + size / 2f, size, size / 2f + 0.5f);
                    PointF[] triPh = new PointF[] {
                        new PointF(x, y),
                        new PointF(x + size * 0.52f, y + size / 2f),
                        new PointF(x, y + size)
                    };
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillPolygon(bW, triPh);
                    using (SolidBrush bY = new SolidBrush(Color.FromArgb(252, 209, 22))) {
                        g.FillEllipse(bY, x + size * 0.12f, y + size * 0.40f, size * 0.20f, size * 0.20f);
                    }
                    break;
                case BadgeKind.Indonesia:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(206, 17, 38))) g.FillRectangle(bR, x, y, size, size / 2f + 0.3f);
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, x, y + size / 2f, size, size / 2f + 0.5f);
                    break;
                case BadgeKind.Argentina:
                    float arH = size / 3f;
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(116, 172, 223))) {
                        g.FillRectangle(bB, x, y, size, arH + 0.3f);
                        g.FillRectangle(bB, x, y + arH * 2f, size, arH + 0.5f);
                    }
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, x, y + arH, size, arH + 0.3f);
                    using (SolidBrush bSun = new SolidBrush(Color.FromArgb(246, 180, 14))) {
                        g.FillEllipse(bSun, x + size * 0.39f, y + size * 0.39f, size * 0.22f, size * 0.22f);
                    }
                    break;
                case BadgeKind.Ukraine:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(0, 87, 183))) g.FillRectangle(bB, x, y, size, size / 2f + 0.3f);
                    using (SolidBrush bY = new SolidBrush(Color.FromArgb(255, 215, 0))) g.FillRectangle(bY, x, y + size / 2f, size, size / 2f + 0.5f);
                    break;
                case BadgeKind.Direct:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(24, 144, 255))) g.FillRectangle(bB, rect);
                    float gStroke = Math.Max(0.85f, size * 0.068f);
                    float gPad = Math.Max(1.6f, size * 0.13f);
                    using (Pen pG = new Pen(Color.White, gStroke)) {
                        g.DrawEllipse(pG, x + gPad, y + gPad, size - gPad * 2f, size - gPad * 2f);
                        g.DrawLine(pG, x + gPad, y + size / 2f, x + size - gPad, y + size / 2f);
                        g.DrawEllipse(pG, x + size * 0.28f, y + gPad, size * 0.44f, size - gPad * 2f);
                    }
                    break;
                case BadgeKind.Reject:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(235, 47, 47))) g.FillRectangle(bR, rect);
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillRectangle(bW, x + size * 0.18f, y + size * 0.42f, size * 0.64f, size * 0.16f);
                    break;
                case BadgeKind.UrlTest:
                    using (SolidBrush bO = new SolidBrush(Color.FromArgb(250, 173, 20))) g.FillRectangle(bO, rect);
                    PointF[] bolt = new PointF[] {
                        new PointF(x + size * 0.55f, y + size * 0.15f),
                        new PointF(x + size * 0.32f, y + size * 0.52f),
                        new PointF(x + size * 0.50f, y + size * 0.52f),
                        new PointF(x + size * 0.42f, y + size * 0.85f),
                        new PointF(x + size * 0.72f, y + size * 0.44f),
                        new PointF(x + size * 0.54f, y + size * 0.44f)
                    };
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillPolygon(bW, bolt);
                    break;
                case BadgeKind.Selector:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(74, 108, 247))) g.FillRectangle(bB, rect);
                    float sq = size * 0.24f;
                    float o1 = size * 0.2f;
                    float o2 = size * 0.56f;
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        g.FillRectangle(bW, x + o1, y + o1, sq, sq);
                        g.FillRectangle(bW, x + o2, y + o1, sq, sq);
                        g.FillRectangle(bW, x + o1, y + o2, sq, sq);
                        g.FillRectangle(bW, x + o2, y + o2, sq, sq);
                    }
                    break;
                case BadgeKind.LoadBalance:
                    using (SolidBrush bGr = new SolidBrush(Color.FromArgb(82, 196, 26))) g.FillRectangle(bGr, rect);
                    using (Pen pW = new Pen(Color.White, 1.2f)) {
                        g.DrawLine(pW, x + size * 0.2f, y + size * 0.4f, x + size * 0.8f, y + size * 0.4f);
                        g.DrawLine(pW, x + size * 0.5f, y + size * 0.2f, x + size * 0.5f, y + size * 0.8f);
                    }
                    break;
                case BadgeKind.Fallback:
                    using (SolidBrush bOr = new SolidBrush(Color.FromArgb(250, 140, 22))) g.FillRectangle(bOr, rect);
                    using (Pen pW = new Pen(Color.White, 1.2f)) {
                        g.DrawLine(pW, x + size * 0.3f, y + size * 0.35f, x + size * 0.5f, y + size * 0.55f);
                        g.DrawLine(pW, x + size * 0.7f, y + size * 0.35f, x + size * 0.5f, y + size * 0.55f);
                    }
                    break;
                case BadgeKind.YouTube:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(255, 0, 0))) g.FillRectangle(bR, rect);
                    PointF[] tri = new PointF[] {
                        new PointF(x + size * 0.38f, y + size * 0.30f),
                        new PointF(x + size * 0.38f, y + size * 0.70f),
                        new PointF(x + size * 0.72f, y + size * 0.50f)
                    };
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillPolygon(bW, tri);
                    break;
                case BadgeKind.Telegram:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(42, 171, 238))) g.FillRectangle(bB, rect);
                    PointF[] plane = new PointF[] {
                        new PointF(x + size * 0.82f, y + size * 0.22f),
                        new PointF(x + size * 0.18f, y + size * 0.52f),
                        new PointF(x + size * 0.44f, y + size * 0.62f),
                        new PointF(x + size * 0.52f, y + size * 0.82f)
                    };
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillPolygon(bW, plane);
                    break;
                case BadgeKind.Xiaohongshu:
                    using (SolidBrush bR = new SolidBrush(Color.FromArgb(255, 36, 66))) g.FillRectangle(bR, rect);
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        using (Font fMini = DpiFont.Get("Microsoft YaHei UI", size * 0.48f, FontStyle.Bold)) {
                            g.DrawString("R", fMini, bW, x + size * 0.16f, y + size * 0.08f);
                        }
                    }
                    break;
                case BadgeKind.Douyin:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(22, 24, 35))) g.FillRectangle(bB, rect);
                    using (SolidBrush bC = new SolidBrush(Color.FromArgb(37, 244, 238))) {
                        g.FillEllipse(bC, x + size * 0.25f, y + size * 0.55f, size * 0.3f, size * 0.3f);
                    }
                    using (SolidBrush bM = new SolidBrush(Color.FromArgb(254, 44, 85))) {
                        g.FillRectangle(bM, x + size * 0.45f, y + size * 0.22f, size * 0.18f, size * 0.45f);
                    }
                    break;
                case BadgeKind.Alipay:
                    using (SolidBrush bB = new SolidBrush(Color.FromArgb(22, 119, 255))) g.FillRectangle(bB, rect);
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        using (Font fMini = DpiFont.Get("Microsoft YaHei UI", size * 0.48f, FontStyle.Bold)) {
                            g.DrawString("支", fMini, bW, x + size * 0.06f, y + size * 0.06f);
                        }
                    }
                    break;
                case BadgeKind.Apple:
                    using (SolidBrush bG = new SolidBrush(Color.FromArgb(140, 140, 145))) g.FillRectangle(bG, rect);
                    using (SolidBrush bW = new SolidBrush(Color.White)) {
                        g.FillEllipse(bW, x + size * 0.28f, y + size * 0.25f, size * 0.44f, size * 0.50f);
                    }
                    break;
                case BadgeKind.Ai:
                    using (SolidBrush bP = new SolidBrush(Color.FromArgb(128, 90, 213))) g.FillRectangle(bP, rect);
                    PointF[] star = new PointF[] {
                        new PointF(x + size * 0.50f, y + size * 0.18f),
                        new PointF(x + size * 0.60f, y + size * 0.40f),
                        new PointF(x + size * 0.82f, y + size * 0.50f),
                        new PointF(x + size * 0.60f, y + size * 0.60f),
                        new PointF(x + size * 0.50f, y + size * 0.82f),
                        new PointF(x + size * 0.40f, y + size * 0.60f),
                        new PointF(x + size * 0.18f, y + size * 0.50f),
                        new PointF(x + size * 0.40f, y + size * 0.40f)
                    };
                    using (SolidBrush bW = new SolidBrush(Color.White)) g.FillPolygon(bW, star);
                    break;
                default:
                    using (SolidBrush bDef = new SolidBrush(Color.FromArgb(235, 238, 244))) g.FillRectangle(bDef, rect);
                    using (SolidBrush bDot = new SolidBrush(Color.FromArgb(120, 130, 142))) {
                        float dSize = size * 0.45f;
                        g.FillEllipse(bDot, x + (size - dSize) / 2f, y + (size - dSize) / 2f, dSize, dSize);
                    }
                    break;
            }
            g.Restore(state);
            using (Pen pBorder = new Pen(Color.FromArgb(40, 0, 0, 0), 0.75f)) {
                g.DrawEllipse(pBorder, rect);
            }
        }
    }
    private static readonly object _nodeLock = new object();
    public static System.Collections.Generic.Dictionary<string, string> AllNodeTypes = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public static void RegisterNode(string name, string type) {
        if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(type)) {
            lock (_nodeLock) {
                AllNodeTypes[name] = type;
            }
        }
    }
    public static void RegisterRawJson(string json) {
        if (string.IsNullOrEmpty(json)) return;
        try {
            var rx = new Regex("\"name\"\\s*:\\s*\"([^\"]+)\"[^{}]*?\"type\"\\s*:\\s*\"([^\"]+)\"|\"type\"\\s*:\\s*\"([^\"]+)\"[^{}]*?\"name\"\\s*:\\s*\"([^\"]+)\"");
            var matches = rx.Matches(json);
            foreach (Match m in matches) {
                string n = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[4].Value;
                string t = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                if (!string.IsNullOrEmpty(n) && !string.IsNullOrEmpty(t) && t != "Proxy") {
                    RegisterNode(n, t);
                }
            }
        } catch {}
    }
    public static string ResolveProtocolType(string nodeName, string explicitType) {
        if (!string.IsNullOrEmpty(explicitType) && explicitType != "NODE" && explicitType != "PROXY") {
            return explicitType.ToUpper();
        }
        string n = (nodeName ?? "").ToLower().Replace(" ", "");
        if (n.Contains("anytls")) return "ANYTLS";
        if (n.Contains("vless")) return "VLESS";
        if (n.Contains("vmess")) return "VMESS";
        if (n.Contains("hy2") || n.Contains("hysteria")) return "HY2";
        if (n.Contains("trojan")) return "TROJAN";
        if (n.Contains("shadowsocks") || n.Contains("ss")) return "SS";
        if (n.Contains("tuic")) return "TUIC";
        if (n.Contains("wireguard") || n.Contains("wg")) return "WG";
        if (n.Contains("reality")) return "VLESS";
        if (n.Contains("snell")) return "SNELL";
        if (n.Contains("socks5") || n.Contains("socks")) return "SOCKS5";
        if (n.Contains("http")) return "HTTP";
        if (n.Contains("direct") || n.Contains("直连")) return "DIRECT";
        if (n.Contains("reject") || n.Contains("拒绝")) return "REJECT";
        if (n.Contains("selector") || n.Contains("mainproxy") || n == "final") return "SELECTOR";
        if (n.Contains("urltest") || n == "auto" || n.Contains("自动") || n.Contains("最低")) return "URLTEST";
        if (n.Contains("loadbalance") || n.Contains("均衡")) return "LOADBALANCE";
        if (n.Contains("fallback") || n.Contains("转移")) return "FALLBACK";
        return !string.IsNullOrEmpty(explicitType) && explicitType != "NODE" ? explicitType.ToUpper() : "PROXY";
    }
    public static string GetNodeType(string nodeName, string fallbackType = "PROXY") {
        if (!string.IsNullOrEmpty(nodeName)) {
            string t;
            lock (_nodeLock) {
                if (AllNodeTypes.TryGetValue(nodeName, out t) && !string.IsNullOrEmpty(t) && t != "Proxy" && t != "PROXY") {
                    return t.ToUpper();
                }
            }
        }
        return ResolveProtocolType(nodeName, fallbackType);
    }
}
public class NodeBubbleToolTip : Form {
    private static NodeBubbleToolTip _instance;
    public static NodeBubbleToolTip Instance {
        get {
            if (_instance == null || _instance.IsDisposed) {
                _instance = new NodeBubbleToolTip();
            }
            return _instance;
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point pt);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    public string TipText { get; set; }
    public string NodeType { get; set; }
    public BadgeKind BadgeType { get; set; }
    private bool _isAbove = true;
    private Control _lastCard = null;
    private Form _hookedOwner = null;
    private System.Windows.Forms.Timer _guardTimer = null;
    public Control CurrentCard { get { return _lastCard; } }
    public static bool IsPointerReallyOverCard(Control card) {
        if (card == null || card.IsDisposed || !card.Visible || !card.IsHandleCreated) return false;
        Form owner = card.FindForm();
        if (owner == null || owner.IsDisposed || !owner.Visible || owner.WindowState == FormWindowState.Minimized) return false;
        if (GetForegroundWindow() != owner.Handle) return false;
        return WindowFromPoint(Control.MousePosition) == card.Handle;
    }
    private void HookOwnerEvents(Control card) {
        Form owner = card != null ? card.FindForm() : null;
        if (owner == _hookedOwner) return;
        UnhookOwnerEvents();
        if (owner != null && !owner.IsDisposed) {
            _hookedOwner = owner;
            owner.Deactivate += OnOwnerInactiveOrHidden;
            owner.SizeChanged += OnOwnerSizeChanged;
            owner.VisibleChanged += OnOwnerInactiveOrHidden;
            owner.FormClosing += OnOwnerInactiveOrHidden;
        }
    }
    private void UnhookOwnerEvents() {
        if (_hookedOwner != null) {
            try {
                _hookedOwner.Deactivate -= OnOwnerInactiveOrHidden;
                _hookedOwner.SizeChanged -= OnOwnerSizeChanged;
                _hookedOwner.VisibleChanged -= OnOwnerInactiveOrHidden;
                _hookedOwner.FormClosing -= OnOwnerInactiveOrHidden;
            } catch {}
            _hookedOwner = null;
        }
    }
    private void OnOwnerInactiveOrHidden(object sender, EventArgs e) {
        HideTip();
    }
    private void OnOwnerSizeChanged(object sender, EventArgs e) {
        if (_hookedOwner == null || _hookedOwner.WindowState == FormWindowState.Minimized || !_hookedOwner.Visible) {
            HideTip();
        }
    }
    private void EnsureGuardTimer() {
        if (_guardTimer == null) {
            _guardTimer = new System.Windows.Forms.Timer();
            _guardTimer.Interval = 150;
            _guardTimer.Tick += (s, ev) => {
                if (_lastCard == null || !IsPointerReallyOverCard(_lastCard)) {
                    HideTip();
                }
            };
        }
        if (!_guardTimer.Enabled) _guardTimer.Start();
    }
    private GraphicsPath _bubblePath = null;
    protected override CreateParams CreateParams {
        get {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x08000000; /* WS_EX_NOACTIVATE */
            cp.ExStyle |= 0x00000080; /* WS_EX_TOOLWINDOW */
            /* Do not use WS_EX_TRANSPARENT (0x20) - causes first-frame WM_PAINT drop in DWM */
            cp.ClassStyle |= 0x00020000; /* CS_DROPSHADOW */
            return cp;
        }
    }
    protected override bool ShowWithoutActivation {
        get { return true; }
    }
    protected override void WndProc(ref Message m) {
        const int WM_NCHITTEST = 0x0084;
        const int HTTRANSPARENT = -1;
        if (m.Msg == WM_NCHITTEST) {
            m.Result = (IntPtr)HTTRANSPARENT;
            return;
        }
        base.WndProc(ref m);
    }
    public static Color TipBgColor = Color.FromArgb(250, 248, 245);
    public static Color TipBorderColor = Color.FromArgb(216, 212, 200);
    public static Color TipTextColor = Color.FromArgb(45, 51, 57);
    public NodeBubbleToolTip() {
        this.FormBorderStyle = FormBorderStyle.None;
        this.ShowInTaskbar = false;
        this.StartPosition = FormStartPosition.Manual;
        this.TopMost = true;
        this.BackColor = TipBgColor;
        this.DoubleBuffered = true;
        this.TipText = "";
        try { var dummy = this.Handle; } catch {}
    }
    public void ShowForCard(Control card, string nodeName, string nodeType) {
        if (!IsPointerReallyOverCard(card) || string.IsNullOrEmpty(nodeName)) {
            HideTip();
            return;
        }
        HookOwnerEvents(card);
        string cleanName = NodeBadgeHelper.CleanNodeName(nodeName);
        if (string.IsNullOrEmpty(cleanName)) cleanName = nodeName;
        if (this.Visible && _lastCard == card && this.TipText == cleanName && _bubblePath != null) {
            return;
        }
        _lastCard = card;
        this.TipText = cleanName;
        this.NodeType = NodeBadgeHelper.GetNodeType(nodeName, nodeType);
        this.BadgeType = NodeBadgeHelper.DetectKind(nodeName, this.NodeType);
        int padX = 10;
        int padY = 5;
        int arrowH = 5;
        int arrowW = 10;
        float radius = 5f;
        float bSize = 13f;
        float bGap = 6f;
        Size szText;
        using (Font f = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Regular)) {
            szText = TextRenderer.MeasureText(cleanName, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
        int bubbleW = (int)(padX + bSize + bGap + szText.Width + padX);
        int bubbleH = (int)Math.Max(szText.Height, bSize) + padY * 2;
        int totalW = Math.Max(bubbleW, arrowW + 20);
        int totalH = bubbleH + arrowH;
        Point screenPt = card.PointToScreen(Point.Empty);
        int targetCenterX = screenPt.X + card.Width / 2;
        int formX = targetCenterX - totalW / 2;
        Rectangle screenArea = Screen.FromControl(card).WorkingArea;
        if (formX < screenArea.Left + 4) formX = screenArea.Left + 4;
        if (formX + totalW > screenArea.Right - 4) formX = screenArea.Right - 4 - totalW;
        int formY = screenPt.Y - totalH - 3;
        _isAbove = true;
        if (formY < screenArea.Top + 4) {
            formY = screenPt.Y + card.Height + 3;
            _isAbove = false;
        }
        float arrowCenterX = targetCenterX - formX;
        arrowCenterX = Math.Max(radius + arrowW / 2f + 2f, Math.Min(totalW - radius - arrowW / 2f - 2f, arrowCenterX));
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        float w = (float)totalW;
        if (_isAbove) {
            float h = (float)bubbleH;
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(w - d, 0, d, d, 270, 90);
            path.AddArc(w - d, h - d, d, d, 0, 90);
            path.AddLine(w - radius, h, arrowCenterX + arrowW / 2f, h);
            path.AddLine(arrowCenterX + arrowW / 2f, h, arrowCenterX, (float)totalH);
            path.AddLine(arrowCenterX, (float)totalH, arrowCenterX - arrowW / 2f, h);
            path.AddLine(arrowCenterX - arrowW / 2f, h, radius, h);
            path.AddArc(0, h - d, d, d, 90, 90);
            path.CloseFigure();
        } else {
            float topY = (float)arrowH;
            float botY = (float)totalH;
            path.AddLine(radius, topY, arrowCenterX - arrowW / 2f, topY);
            path.AddLine(arrowCenterX - arrowW / 2f, topY, arrowCenterX, 0);
            path.AddLine(arrowCenterX, 0, arrowCenterX + arrowW / 2f, topY);
            path.AddLine(arrowCenterX + arrowW / 2f, topY, w - radius, topY);
            path.AddArc(w - d, topY, d, d, 270, 90);
            path.AddArc(w - d, botY - d, d, d, 0, 90);
            path.AddArc(0, botY - d, d, d, 90, 90);
            path.AddArc(0, topY, d, d, 180, 90);
            path.CloseFigure();
        }
        if (_bubblePath != null) {
            _bubblePath.Dispose();
        }
        _bubblePath = (GraphicsPath)path.Clone();
        this.Size = new Size(totalW, totalH);
        this.Location = new Point(formX, formY);
        Region oldReg = this.Region;
        this.Region = new Region(path);
        if (oldReg != null) { try { oldReg.Dispose(); } catch {} }
        path.Dispose();
        if (!this.Visible) {
            ShowWindow(this.Handle, 4);
        }
        this.Refresh();
        EnsureGuardTimer();
    }
    public void HideTip() {
        _lastCard = null;
        if (_guardTimer != null && _guardTimer.Enabled) {
            try { _guardTimer.Stop(); } catch {}
        }
        try { ProxyNodeCard.StopHoverTimer(); } catch {}
        if (this.IsHandleCreated && this.Visible) {
            ShowWindow(this.Handle, 0);
        }
    }
    public static void CloseTip() {
        try {
            if (_instance != null && !_instance.IsDisposed) {
                _instance.Close();
                _instance.Dispose();
            }
            _instance = null;
        } catch {}
    }
    protected override void Dispose(bool disposing) {
        if (disposing) {
            UnhookOwnerEvents();
            if (_guardTimer != null) { try { _guardTimer.Stop(); _guardTimer.Dispose(); } catch {} _guardTimer = null; }
            if (_bubblePath != null) { _bubblePath.Dispose(); _bubblePath = null; }
            if (this.Region != null) { try { this.Region.Dispose(); } catch {} this.Region = null; }
        }
        base.Dispose(disposing);
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (SolidBrush bBg = new SolidBrush(TipBgColor)) {
            g.FillRectangle(bBg, this.ClientRectangle);
        }
        if (_bubblePath != null) {
            using (Pen pBorder = new Pen(TipBorderColor, 1f)) {
                g.DrawPath(pBorder, _bubblePath);
            }
        }
        int padX = 10;
        float bSize = 13f;
        float bGap = 6f;
        int bubbleH = this.Height - 5;
        float offsetY = _isAbove ? 0f : 5f;
        float bX = padX;
        float bY = offsetY + (bubbleH - bSize) / 2f;
        try {
            NodeBadgeHelper.DrawBadge(g, bX, bY, bSize, this.BadgeType);
        } catch {}
        float textX = bX + bSize + bGap;
        if (!string.IsNullOrEmpty(this.TipText)) {
            try {
                using (Font f = DpiFont.Get("Microsoft YaHei UI", 9f, FontStyle.Regular)) {
                    Rectangle textRect = new Rectangle((int)textX, (int)offsetY, (int)(this.Width - textX - padX + 2), bubbleH);
                    TextRenderer.DrawText(g, this.TipText, f, textRect, TipTextColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
            } catch {}
        }
    }
}

public class FloatingToastControl : Form {
    private static FloatingToastControl _instance;
    private System.Windows.Forms.Timer _timer;
    private Rectangle _closeRect;
    private bool _closeHover = false;
    private Form _currentOwner = null;
    private Point? _customClientLocation = null;
    public string ToastTitle { get; set; }
    public string ToastMessage { get; set; }
    public string ToastType { get; set; } // "error", "success", "info"
    protected override bool ShowWithoutActivation {
        get { return true; }
    }
    protected override CreateParams CreateParams {
        get {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE: 绝对不抢夺主窗口焦点
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW: 不在任务栏和Alt-Tab显示图标
            return cp;
        }
    }
    public FloatingToastControl() {
        this.FormBorderStyle = FormBorderStyle.None;
        this.ShowInTaskbar = false;
        this.StartPosition = FormStartPosition.Manual;
        this.Size = new Size(340, 54);
        this.BackColor = Color.FromArgb(244, 239, 235);
        this.SetStyle(ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.OptimizedDoubleBuffer |
                      ControlStyles.UserPaint |
                      ControlStyles.ResizeRedraw, true);
        this.ToastTitle = "";
        this.ToastMessage = "";
        this.ToastType = "info";
        _timer = new System.Windows.Forms.Timer();
        _timer.Interval = 3800;
        _timer.Tick += (s, e) => {
            _timer.Stop();
            this.Hide();
        };
    }
    protected override void Dispose(bool disposing) {
        if (disposing) {
            if (_timer != null) {
                try { _timer.Stop(); _timer.Dispose(); } catch {}
                _timer = null;
            }
            if (_currentOwner != null && !_currentOwner.IsDisposed) {
                try {
                    _currentOwner.LocationChanged -= this.OnOwnerMoved;
                    _currentOwner.SizeChanged -= this.OnOwnerMoved;
                    _currentOwner.VisibleChanged -= this.OnOwnerVisibleChanged;
                } catch {}
                _currentOwner = null;
            }
        }
        base.Dispose(disposing);
    }
    private void RepositionToOwner() {
        if (_currentOwner != null && !_currentOwner.IsDisposed && _currentOwner.Visible && _currentOwner.WindowState != FormWindowState.Minimized) {
            Point clientPt = _customClientLocation.HasValue
                ? _customClientLocation.Value
                : new Point(_currentOwner.ClientSize.Width - this.Width - 16, 50);
            Point p = _currentOwner.PointToScreen(clientPt);
            this.Location = p;
        } else {
            this.Hide();
        }
    }
    public static void ShowToast(Form owner, string title, string message, string type) {
        ShowToast(owner, title, message, type, null);
    }
    public static void ShowToast(Form owner, string title, string message, string type, Point? clientLocation) {
        if (owner == null || owner.IsDisposed) return;
        if (owner.InvokeRequired) {
            owner.BeginInvoke(new Action(() => ShowToast(owner, title, message, type, clientLocation)));
            return;
        }
        if (_instance == null || _instance.IsDisposed) {
            _instance = new FloatingToastControl();
        }
        if (_instance._currentOwner != owner) {
            if (_instance._currentOwner != null && !_instance._currentOwner.IsDisposed) {
                try {
                    _instance._currentOwner.LocationChanged -= _instance.OnOwnerMoved;
                    _instance._currentOwner.SizeChanged -= _instance.OnOwnerMoved;
                    _instance._currentOwner.VisibleChanged -= _instance.OnOwnerVisibleChanged;
                } catch {}
            }
            _instance._currentOwner = owner;
            owner.LocationChanged += _instance.OnOwnerMoved;
            owner.SizeChanged += _instance.OnOwnerMoved;
            owner.VisibleChanged += _instance.OnOwnerVisibleChanged;
        }
        _instance.ToastTitle = title ?? "";
        _instance.ToastMessage = message ?? "";
        _instance.ToastType = (type ?? "info").ToLower();
        _instance._customClientLocation = clientLocation;
        _instance.RepositionToOwner();
        _instance._timer.Stop();
        _instance._timer.Start();
        if (!_instance.Visible) {
            _instance.Show(owner);
        }
        _instance.BringToFront();
        _instance.Invalidate();
    }
    public static void CloseToast() {
        if (_instance != null && !_instance.IsDisposed) {
            try {
                _instance.Close();
                _instance.Dispose();
            } catch {}
            _instance = null;
        }
    }
    private void OnOwnerMoved(object sender, EventArgs e) {
        RepositionToOwner();
    }
    private void OnOwnerVisibleChanged(object sender, EventArgs e) {
        if (_currentOwner == null || !_currentOwner.Visible || _currentOwner.WindowState == FormWindowState.Minimized) {
            this.Hide();
        }
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        bool h = _closeRect.Contains(e.Location);
        if (h != _closeHover) {
            _closeHover = h;
            this.Invalidate();
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseEnter(EventArgs e) {
        _timer.Stop();
        base.OnMouseEnter(e);
    }
    protected override void OnMouseLeave(EventArgs e) {
        _closeHover = false;
        _timer.Start();
        this.Invalidate();
        base.OnMouseLeave(e);
    }
    protected override void OnMouseClick(MouseEventArgs e) {
        if (_closeRect.Contains(e.Location)) {
            _timer.Stop();
            this.Hide();
            return;
        }
        base.OnMouseClick(e);
    }
    private GraphicsPath GetRoundedPath(Rectangle rect, float radius) {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        Rectangle r = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
        _closeRect = new Rectangle(this.Width - 24, 8, 16, 16);
        Color accentColor = Color.FromArgb(59, 130, 246);
        string iconSymbol = "\u2139";
        if (this.ToastType == "error") {
            accentColor = Color.FromArgb(239, 68, 68);
            iconSymbol = "!";
        } else if (this.ToastType == "success") {
            accentColor = Color.FromArgb(16, 185, 129);
            iconSymbol = "\u2713";
        }
        using (GraphicsPath path = GetRoundedPath(r, 6f))
        using (SolidBrush bgBrush = new SolidBrush(Color.FromArgb(244, 239, 235)))
        using (Pen borderPen = new Pen(Color.FromArgb(222, 220, 212), 1f)) {
            g.FillPath(bgBrush, path);
            g.DrawPath(borderPen, path);
        }
        using (GraphicsPath leftBar = new GraphicsPath()) {
            float rad = 6f;
            float d = rad * 2f;
            leftBar.AddArc(r.X, r.Y, d, d, 180, 90);
            leftBar.AddLine(r.X + 4f, r.Y, r.X + 4f, r.Bottom);
            leftBar.AddLine(r.X + 4f, r.Bottom, r.X, r.Bottom);
            leftBar.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            leftBar.CloseFigure();
            using (SolidBrush bBar = new SolidBrush(accentColor)) {
                g.FillPath(bBar, leftBar);
            }
        }
        Rectangle iconRect = new Rectangle(14, (this.Height - 22)/2, 22, 22);
        using (GraphicsPath pIcon = new GraphicsPath()) {
            pIcon.AddEllipse(iconRect);
            using (SolidBrush bIconBg = new SolidBrush(Color.FromArgb(30, accentColor)))
            using (Pen pIconBorder = new Pen(accentColor, 1.2f)) {
                g.FillPath(bIconBg, pIcon);
                g.DrawPath(pIconBorder, pIcon);
            }
        }
        using (Font fIcon = DpiFont.Get("Segoe UI", 9f, FontStyle.Bold))
        using (SolidBrush bIconFg = new SolidBrush(accentColor)) {
            SizeF si = g.MeasureString(iconSymbol, fIcon);
            g.DrawString(iconSymbol, fIcon, bIconFg, iconRect.X + (iconRect.Width - si.Width)/2f, iconRect.Y + (iconRect.Height - si.Height)/2f - 0.5f);
        }
        float textX = 44f;
        float maxTextW = this.Width - textX - 28f;
        using (StringFormat sfToast = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter }) {
            using (Font fT = DpiFont.Get("Microsoft YaHei UI", 8.75f, FontStyle.Bold))
            using (SolidBrush bT = new SolidBrush(Color.FromArgb(35, 42, 48))) {
                string title = this.ToastTitle ?? "";
                g.DrawString(title, fT, bT, new RectangleF(textX, 8f, maxTextW, 18f), sfToast);
            }
            using (Font fM = DpiFont.Get("Microsoft YaHei UI", 8f, FontStyle.Regular))
            using (SolidBrush bM = new SolidBrush(this.ToastType == "error" ? Color.FromArgb(195, 45, 45) : Color.FromArgb(100, 108, 115))) {
                string msg = this.ToastMessage ?? "";
                g.DrawString(msg, fM, bM, new RectangleF(textX, 28f, maxTextW, 20f), sfToast);
            }
        }
        using (Font fX = DpiFont.Get("Segoe UI", 8f, FontStyle.Regular))
        using (SolidBrush bX = new SolidBrush(_closeHover ? Color.FromArgb(200, 50, 50) : Color.FromArgb(160, 165, 172))) {
            SizeF sx = g.MeasureString("\u2715", fX);
            g.DrawString("\u2715", fX, bX, _closeRect.X + (_closeRect.Width - sx.Width)/2f, _closeRect.Y + (_closeRect.Height - sx.Height)/2f);
        }
    }
}
}
