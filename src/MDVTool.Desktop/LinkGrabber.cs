using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MDVTool;

/// <summary>抓取到的一条链接</summary>
public sealed class GrabLink
{
    public string Url { get; init; } = "";
    public string FileName { get; init; } = "";
    public string Host { get; init; } = "";
    public string Ext { get; init; } = "";
    public string KindKey { get; init; } = "web";
    public string KindLabel { get; init; } = "网页链接";
    public string KindIcon { get; init; } = "link";
    public bool IsDownloadable => KindKey != "web";
    public string Sub => string.IsNullOrEmpty(Host) ? KindLabel : $"{KindLabel} · {Host}";
}

/// <summary>
/// 智能链接抓取器：
/// - 从任意文本里提取 http/https/ftp 直链与磁力链接
/// - 抓取网页 HTML，解析 href / src / data-src 等属性并补全相对地址
/// - 按文件类型分类与过滤，供用户勾选后批量加入下载
/// </summary>
public static class LinkGrabber
{
    public static readonly (string Key, string Label)[] Filters =
    {
        ("downloadable", "可下载"),
        ("model", "模型"),
        ("archive", "压缩包"),
        ("video", "视频"),
        ("audio", "音频"),
        ("image", "图片"),
        ("doc", "文档"),
        ("program", "程序"),
        ("stream", "流媒体"),
        ("magnet", "磁力 / 种子"),
        ("web", "网页链接"),
        ("all", "全部"),
    };

    private static readonly Regex UrlRegex = new(
        @"(?:https?|ftp)://[^\s<>""'`）】」》\]\}]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex MagnetRegex = new(
        @"magnet:\?xt=urn:btih:[a-zA-Z0-9]+[^\s<>""']*", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AttrRegex = new(
        @"(?<name>\b(?:href|src|data-src|data-url|data-original|data-href|poster))\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] ModelExts = { ".safetensors", ".gguf", ".ckpt", ".pt", ".pth", ".onnx", ".bin", ".sft", ".ggml" };
    private static readonly string[] ArchiveExts = { ".zip", ".7z", ".rar", ".tar", ".gz", ".bz2", ".xz", ".iso", ".cab" };
    private static readonly string[] VideoExts = { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".flv", ".wmv", ".m4v", ".ts", ".mpg", ".mpeg" };
    private static readonly string[] AudioExts = { ".mp3", ".flac", ".wav", ".aac", ".m4a", ".ogg", ".opus", ".wma", ".ape" };
    private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".svg", ".psd", ".avif" };
    private static readonly string[] DocExts = { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md", ".epub", ".csv" };
    private static readonly string[] ProgramExts = { ".exe", ".msi", ".msix", ".appx", ".apk", ".dmg", ".deb", ".rpm" };

    public static GrabLink Classify(string url, string? fileNameHint = null)
    {
        string name = fileNameHint ?? "";
        string host = "";
        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            var m = Regex.Match(url, @"[?&]dn=([^&]+)");
            if (m.Success) name = Uri.UnescapeDataString(m.Groups[1].Value);
            if (string.IsNullOrWhiteSpace(name)) name = "磁力任务";
            return new GrabLink
            {
                Url = url, FileName = name, Host = "BitTorrent", Ext = "",
                KindKey = "magnet", KindLabel = "磁力", KindIcon = "magnet"
            };
        }

        try
        {
            var u = new Uri(url);
            host = u.Host;
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(Uri.UnescapeDataString(u.AbsolutePath));
        }
        catch { }
        if (string.IsNullOrWhiteSpace(name)) name = url;

        var ext = Path.GetExtension(name).ToLowerInvariant();
        var (key, label, icon) = ext switch
        {
            ".m3u8" or ".mpd" => ("stream", "流媒体", "film"),
            ".torrent" => ("magnet", "种子", "magnet"),
            _ when ModelExts.Contains(ext) => ("model", "模型", "cube"),
            _ when ArchiveExts.Contains(ext) => ("archive", "压缩包", "archive"),
            _ when VideoExts.Contains(ext) => ("video", "视频", "film"),
            _ when AudioExts.Contains(ext) => ("audio", "音频", "music"),
            _ when ImageExts.Contains(ext) => ("image", "图片", "image"),
            _ when DocExts.Contains(ext) => ("doc", "文档", "file-text"),
            _ when ProgramExts.Contains(ext) => ("program", "程序", "package"),
            _ => ("web", "网页链接", "link")
        };
        return new GrabLink { Url = url, FileName = name, Host = host, Ext = ext, KindKey = key, KindLabel = label, KindIcon = icon };
    }

    /// <summary>从任意文本（多行链接、聊天记录、页面源码片段）提取链接</summary>
    public static List<GrabLink> FromText(string? text)
    {
        var found = new List<string>();
        var s = text ?? "";

        foreach (Match m in MagnetRegex.Matches(s)) found.Add(m.Value);
        foreach (Match m in UrlRegex.Matches(s)) found.Add(TrimUrl(m.Value));

        return Build(found);
    }

    /// <summary>从 HTML 中提取 href / src / data-src 等资源链接，并补全相对地址</summary>
    public static List<GrabLink> FromHtml(string? html, string baseUrl)
    {
        var found = new List<string>();
        var s = html ?? "";

        foreach (Match m in AttrRegex.Matches(s))
        {
            var v = System.Net.WebUtility.HtmlDecode(m.Groups["v"].Value).Trim();
            if (v.Length == 0) continue;
            if (v.StartsWith("#") || v.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                v.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                v.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                v.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ||
                v.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) continue;
            var abs = Resolve(baseUrl, v);
            if (abs != null) found.Add(abs);
        }

        // 页面脚本 / JSON 里内联的资源地址
        foreach (Match m in UrlRegex.Matches(s)) found.Add(TrimUrl(m.Value));

        return Build(found, baseUrl);
    }

    private static string? Resolve(string baseUrl, string value)
    {
        try
        {
            if (Uri.TryCreate(new Uri(baseUrl), value, out var abs))
            {
                if (abs.Scheme is "http" or "https" or "ftp") return abs.ToString();
            }
        }
        catch { }
        return null;
    }

    private static string TrimUrl(string url)
    {
        var s = (url ?? "").Trim();
        while (s.Length > 0 && ".,;:!?)'\"`。，；：、！？）】」》".IndexOf(s[^1]) >= 0) s = s[..^1];
        return s;
    }

    private static List<GrabLink> Build(IEnumerable<string> urls, string? pageUrl = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<GrabLink>();
        foreach (var raw in urls)
        {
            var u = (raw ?? "").Trim();
            if (u.Length < 8) continue;
            if (pageUrl != null && string.Equals(u.TrimEnd('/'), pageUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(u)) continue;
            list.Add(Classify(u));
        }
        return list;
    }

    public static List<GrabLink> ApplyFilter(IEnumerable<GrabLink> all, string filterKey)
    {
        return filterKey switch
        {
            "all" => all.ToList(),
            "downloadable" => all.Where(x => x.IsDownloadable).ToList(),
            _ => all.Where(x => x.KindKey == filterKey).ToList()
        };
    }

    /// <summary>抓取网页 HTML（最多读 4 MB，避免把大文件当网页读进内存）</summary>
    public static async Task<string> FetchPageAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await ComfyNet.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        var buf = new char[8192];
        var sb = new System.Text.StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
        {
            sb.Append(buf, 0, n);
            if (sb.Length >= 4 * 1024 * 1024) break;
        }
        return sb.ToString();
    }
}
