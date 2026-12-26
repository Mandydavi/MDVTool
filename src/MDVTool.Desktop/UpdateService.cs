using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MDVTool;

/// <summary>远端发布的一个版本</summary>
public sealed class UpdateInfo
{
    public string Version { get; set; } = "";
    public string Date { get; set; } = "";
    public long Size { get; set; }
    public string Url { get; set; } = "";
    public string Notes { get; set; } = "";

    /// <summary>更新包 SHA-256（必填，64 位十六进制）；应用内更新时用来校验下载是否完整</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>清单签名（base64，ECDSA P-256 / SHA-256）；为空或验签失败一律拒绝更新</summary>
    public string Signature { get; set; } = "";

    /// <summary>清单里原样的 url（签名是对原样字段做的，不能用补全后的路径）</summary>
    public string RawUrl { get; set; } = "";

    public string SizeText => Size > 0 ? Fmt.Human(Size) : "";
    public string Summary => string.Join(" · ",
        new[] { Version, Date, SizeText }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

/// <summary>
/// 联网更新检查。
/// 读一个 version.json（可以放 GitHub raw / jsDelivr / Gitee raw 任意静态地址），
/// 格式：{ "version": "2.4.0", "date": "2026-11-06", "size": 62464828,
///        "url": "https://…/MDVTool.exe", "notes": "修了什么" }
/// 地址为空时整个功能静默跳过。
/// </summary>
public static class UpdateService
{
    public static Version Current =>
        typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0);

    public static string CurrentText
    {
        get
        {
            var v = Current;
            return $"v{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    /// <summary>最近一次检查失败的原因（成功或"已是最新"时为 null）</summary>
    public static string? LastError { get; private set; }

    /// <summary>有更新返回信息，没有 / 未配置 / 失败都返回 null</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct)
    {
        LastError = null;
        var feed = (App.Settings.UpdateFeed ?? "").Trim();
        if (feed.Length == 0) return null;

        // 本地 / UNC / file:// 更新源：不连公网也能推送（共享盘、U 盘、映射盘、内网目录）。
        // 只要把新的 version.json 和新版 exe 放到同一个目录，客户端就能检查到更新。
        if (!IsHttp(feed))
        {
            try
            {
                string local = LocalPath(feed);
                if (!File.Exists(local))
                {
                    LastError = "更新源文件不存在：" + local;
                    return null;
                }
                return Finish(Parse(File.ReadAllText(local)), local);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { LastError = "读取更新源失败：" + ex.Message; return null; }
        }

        // 更新元数据的权威来源是 GitHub Release 附件里「已签名」的 version.json：
        //   1) releases/latest/download/version.json —— GitHub 自动指向最新「已发布」的 Release（草稿/预发布不会出现）
        //   2) 用 releases.atom 的最新 tag → releases/download/{tag}/version.json
        // 不再读取 Tag / 分支源码里的 version.json：那是三个不同位置之一，可能还没签名或是旧内容。
        var byRelease = await TryReleaseAssetAsync(feed, ct);
        if (byRelease != null) return byRelease;

        // 兜底：旧镜像候选（本地/内网源或尚未上传附件的清单仍可工作）
        string? lastFail = null;
        foreach (var url in Candidates(feed))
        {
            try
            {
                var json = await ComfyNet.Http.GetStringAsync(url, ct);
                var info = Finish(Parse(json), url);
                if (info == null && LastError != null) return null;   // 签名/内容有问题，不再试别的镜像
                return info;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                lastFail = "连接更新服务器超时";           // HttpClient 超时也走这里，不能当成"已是最新"
            }
            catch (Exception ex)
            {
                lastFail = ex.Message;
            }
        }
        LastError = lastFail == null ? "更新源不可达" : "检查更新失败：" + lastFail;
        return null;
    }

    /// <summary>
    /// 从 GitHub Release 附件读取已签名的 version.json。
    /// 草稿（draft）与预发布（prerelease）不会出现在 releases/latest 里，正好满足「签名完成才发布」。
    /// </summary>
    private static async Task<UpdateInfo?> TryReleaseAssetAsync(string feed, CancellationToken ct)
    {
        try
        {
            var m = System.Text.RegularExpressions.Regex.Match(
                feed, @"(?:jsdelivr\.net/gh|raw\.githubusercontent\.com)/([^/]+)/([^@/]+)[@/]");
            if (!m.Success) return null;

            var owner = m.Groups[1].Value;
            var repo = m.Groups[2].Value;

            // 1) 最新已发布 Release 的 version.json 附件
            var latest = await FetchFeedAsync(
                $"https://github.com/{owner}/{repo}/releases/latest/download/version.json", ct);
            if (latest != null || LastError != null) return latest;

            // 2) 最新 tag 对应 Release 的附件（兜底：latest 接口异常时）
            var atom = await ComfyNet.Http.GetStringAsync(
                $"https://github.com/{owner}/{repo}/releases.atom", ct);
            var tag = System.Text.RegularExpressions.Regex.Match(
                atom, @"<entry>\s*<id>[^<]*/([^/<]+)</id>");
            if (!tag.Success) return null;

            var byTag = await FetchFeedAsync(
                $"https://github.com/{owner}/{repo}/releases/download/{tag.Groups[1].Value}/version.json", ct);
            return byTag;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;   // 附件不可达就走后面的兜底候选
        }
    }

    /// <summary>取一份清单并走完整校验；网络失败返回 null 且不设置 LastError，签名/内容错误会设置 LastError</summary>
    private static async Task<UpdateInfo?> FetchFeedAsync(string url, CancellationToken ct)
    {
        try
        {
            var json = await ComfyNet.Http.GetStringAsync(url, ct);
            return Finish(Parse(json), url);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把配置的一个地址展开成多个候选（raw ↔ jsDelivr ↔ gcore）</summary>
    private static IEnumerable<string> Candidates(string feed)
    {
        yield return feed;

        var raw = System.Text.RegularExpressions.Regex.Match(
            feed, @"raw\.githubusercontent\.com/([^/]+)/([^/]+)/([^/]+)/(.+)");
        if (raw.Success)
        {
            var owner = raw.Groups[1].Value;
            var repo = raw.Groups[2].Value;
            var branch = raw.Groups[3].Value;
            var path = raw.Groups[4].Value;
            yield return $"https://cdn.jsdelivr.net/gh/{owner}/{repo}@{branch}/{path}";
            yield return $"https://gcore.jsdelivr.net/gh/{owner}/{repo}@{branch}/{path}";
            yield break;
        }

        var cdn = System.Text.RegularExpressions.Regex.Match(
            feed, @"(?:cdn|fastly|gcore)\.jsdelivr\.net/gh/([^/]+)/([^@]+)@([^/]+)/(.+)");
        if (cdn.Success)
        {
            var owner = cdn.Groups[1].Value;
            var repo = cdn.Groups[2].Value;
            var branch = cdn.Groups[3].Value;
            var path = cdn.Groups[4].Value;
            yield return $"https://gcore.jsdelivr.net/gh/{owner}/{repo}@{branch}/{path}";
            yield return $"https://raw.githubusercontent.com/{owner}/{repo}/{branch}/{path}";
        }
    }

    private static bool IsHttp(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>把 file://、环境变量、引号都归一化成本地路径（UNC 共享路径原样保留）。</summary>
    private static string LocalPath(string feed)
    {
        string s = Environment.ExpandEnvironmentVariables(feed.Trim().Trim('"'));
        if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            try { return new Uri(s).LocalPath; } catch { return s; }
        }
        return s;
    }

    /// <summary>
    /// version.json 里的 url 可以只写文件名（如 "MDVTool-1.0.0-Setup.exe"），
    /// 按 version.json 所在目录自动补全。同一份清单放公网、内网 HTTP 或共享盘都能用。
    /// </summary>
    private static UpdateInfo? Finish(UpdateInfo? info, string source)
    {
        if (info == null) return null;

        if (!VerifySignature(info))
        {
            LastError = "更新清单签名校验失败，已丢弃（可能被篡改）";
            return null;
        }

        string u = (info.Url ?? "").Trim();
        if (u.Length == 0 || IsHttp(u) || Path.IsPathRooted(u) ||
            u.StartsWith("\\\\", StringComparison.Ordinal)) return info;

        if (IsHttp(source))
        {
            int i = source.LastIndexOf('/');
            if (i > 0) info.Url = source.Substring(0, i + 1) + u.Replace('\\', '/');
        }
        else
        {
            string dir = Path.GetDirectoryName(source) ?? "";
            try
            {
                info.Url = Path.GetFullPath(
                    Path.Combine(dir, u.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch { }
        }
        return info;
    }

    // ==================================================================
    // 清单签名：ECDSA P-256 / SHA-256
    // 签名对象是清单里的原始字段 "version|url|sha256|size"，签名私钥不进仓库。
    // 规则（fail-closed）：清单必须带 sig 且验签通过，否则整条更新直接丢弃；
    // 不再接受未签名的旧格式清单，也不允许验签失败后降级为只比 SHA-256。
    // ==================================================================
    private const string ManifestPublicKey = @"-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEyJ8b/UF2zDAmD/DSBPJqXeqold7s
aLbK6EZtTAUc8+v64S5vVkho8g+UCg/n1UVp4RweCYBLZlnkqs4KFW7Ykw==
-----END PUBLIC KEY-----";

    /// <summary>更新包体积上限（300 MB）：防止被塞入超大文件拖垮磁盘</summary>
    public const long MaxPackageBytes = 300L * 1024 * 1024;

    /// <summary>64 位十六进制 SHA-256 校验</summary>
    public static bool IsSha256Hex(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        return t.Length == 64 && t.All(Uri.IsHexDigit);
    }

    /// <summary>签名明文（与 scripts\sign-manifest.ps1 里的拼法必须一致）</summary>
    public static string SignedPayload(UpdateInfo i) =>
        $"{i.Version}|{i.RawUrl}|{i.Sha256.ToLowerInvariant()}|{i.Size}";

    /// <summary>
    /// 用内置公钥验证一段明文与 ECDSA P-256 签名（base64，DER 格式）。
    /// 更新清单与发布清单（release-manifest.json）共用这把钥匙。
    /// </summary>
    public static bool VerifyDetached(string payload, string? signatureBase64)
    {
        if (string.IsNullOrWhiteSpace(signatureBase64)) return false;
        try
        {
            using var ecdsa = System.Security.Cryptography.ECDsa.Create();
            ecdsa.ImportFromPem(ManifestPublicKey);
            var data = System.Text.Encoding.UTF8.GetBytes(payload ?? "");
            var sig = Convert.FromBase64String(signatureBase64.Trim());
            if (sig.Length == 0) return false;
            // openssl 产出的签名是 DER（RFC3279）序列，.NET 默认按 IEEE-P1363 验，必须显式指定
            return ecdsa.VerifyData(data, sig,
                System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.DSASignatureFormat.Rfc3279DerSequence);
        }
        catch
        {
            return false;
        }
    }

    private static bool VerifySignature(UpdateInfo info)
    {
        if (string.IsNullOrWhiteSpace(info.Signature))
        {
            LastError = "更新清单缺少签名，已拒绝（正式版只接受 Mandydavi 签名的清单）";
            return false;
        }

        if (!VerifyDetached(SignedPayload(info), info.Signature))
        {
            LastError = "更新清单签名校验失败，已丢弃（可能被篡改）";
            return false;
        }
        return true;
    }

    private static UpdateInfo? Parse(string json)    {
        try
        {
            // PowerShell 的 Set-Content -Encoding UTF8 会带 BOM，JsonDocument 不接受
            json = json.TrimStart('\uFEFF', '\u200B').Trim();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var ver = root.TryGetProperty("version", out var v) ? (v.GetString() ?? "") : "";
            if (ver.Length == 0) return null;
            if (!Version.TryParse(ver.TrimStart('v', 'V'), out var remote)) return null;

            // 清单必填字段校验：sha256 必须是 64 位十六进制、size 必须在合理范围、url 不能为空
            var sha = root.TryGetProperty("sha256", out var h) ? (h.GetString() ?? "") : "";
            if (!IsSha256Hex(sha))
            {
                LastError = "更新清单缺少合法的 sha256（需要 64 位十六进制），已拒绝";
                return null;
            }
            long size = root.TryGetProperty("size", out var s) && s.TryGetInt64(out var sz) ? sz : 0;
            if (size <= 0 || size > MaxPackageBytes)
            {
                LastError = "更新清单里的 size 不合法或超出上限，已拒绝";
                return null;
            }
            var rawUrl = root.TryGetProperty("url", out var u) ? (u.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                LastError = "更新清单缺少下载地址 url，已拒绝";
                return null;
            }

            // 只比 Major.Minor.Build，避免 2.3.0 与 2.3.0.0 被当成不同版本
            var a = new Version(remote.Major, remote.Minor, Math.Max(0, remote.Build));
            var b = new Version(Current.Major, Current.Minor, Math.Max(0, Current.Build));
            if (a <= b) return null;

            return new UpdateInfo
            {
                Version = ver,
                Date = root.TryGetProperty("date", out var d) ? (d.GetString() ?? "") : "",
                Size = size,
                Url = rawUrl,
                RawUrl = rawUrl,
                Notes = root.TryGetProperty("notes", out var n) ? (n.GetString() ?? "") : "",
                Sha256 = sha.Trim().ToLowerInvariant(),
                Signature = root.TryGetProperty("sig", out var g) ? (g.GetString() ?? "") : "",
            };
        }
        catch
        {
            return null;   // 内容不合法就当作没有更新
        }
    }
}
