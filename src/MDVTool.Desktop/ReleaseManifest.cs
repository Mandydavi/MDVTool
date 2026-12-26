using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MDVTool;

/// <summary>发布清单里的一个产物</summary>
public sealed class ReleaseArtifact
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";

    public string SizeText => Fmt.Human(Size);
}

/// <summary>
/// 官方发布清单（release-manifest.json）：记录某个版本所有正式产物的名字、类型、大小与 SHA-256，
/// 并用与更新清单相同的 ECDSA P-256 私钥签名（sig）。
/// 签名对象是确定性序列化的整份清单，不是只签某几个字段。
/// </summary>
public sealed class ReleaseManifest
{
    public string Product { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Version { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Platform { get; set; } = "";
    public List<ReleaseArtifact> Artifacts { get; set; } = new();
    public string Sig { get; set; } = "";

    /// <summary>
    /// 签名明文（与 scripts\release-manifest.ps1 的拼法必须逐字节一致）：
    ///   MDV-RELEASE-MANIFEST-V1\n
    ///   product|publisher|version|channel|platform\n
    ///   name|type|size|sha256\n   （按 name 升序，末尾也有换行）
    /// </summary>
    public string Payload()
    {
        var sb = new StringBuilder();
        sb.Append("MDV-RELEASE-MANIFEST-V1\n");
        sb.Append($"{Product}|{Publisher}|{Version}|{Channel}|{Platform}\n");
        foreach (var a in Artifacts.OrderBy(a => a.Name, StringComparer.Ordinal))
            sb.Append($"{a.Name}|{a.Type}|{a.Size}|{(a.Sha256 ?? "").ToLowerInvariant()}\n");
        return sb.ToString();
    }

    public ReleaseArtifact? Find(string fileName) =>
        Artifacts.FirstOrDefault(a => string.Equals(a.Name, fileName, StringComparison.OrdinalIgnoreCase));
}

public enum FileVerdict
{
    Official,
    Modified,
    Unverifiable
}

public sealed class CheckLine
{
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
    /// <summary>ok / fail / warn / info</summary>
    public string State { get; init; } = "info";
}

public sealed class FileVerifyResult
{
    public FileVerdict Verdict { get; set; } = FileVerdict.Unverifiable;
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string ManifestVersion { get; set; } = "";
    public List<CheckLine> Lines { get; set; } = new();

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"MDV 文件验证 · {FileName}");
        sb.AppendLine($"结论：{Title}");
        sb.AppendLine(Summary);
        foreach (var l in Lines) sb.AppendLine($"  {l.Label}：{l.Value}");
        return sb.ToString();
    }
}

/// <summary>
/// 发布验证器：用内置公钥验证官方发布清单，再比对文件的 SHA-256 / 大小，
/// 并附带 Windows Authenticode 签名状态（未配置证书时如实显示未签名）。
/// 结论只分三种：官方原版 / 文件已修改 / 无法验证。
/// </summary>
public static class ReleaseVerifier
{
    public const string RepoSlug = "Mandydavi/MDVTool";

    /// <summary>最新稳定版的官方发布清单（GitHub Releases 的 latest 重定向）</summary>
    public const string DefaultManifestUrl =
        "https://github.com/Mandydavi/MDVTool/releases/latest/download/release-manifest.json";

    /// <summary>指定 tag 的官方发布清单（用于验证历史版本）</summary>
    public static string ManifestUrlForTag(string tag) =>
        $"https://github.com/{RepoSlug}/releases/download/{tag.Trim()}/release-manifest.json";

    /// <summary>列出已发布 Release 的 tag（最新在前）；失败返回空列表，界面会退回「最新版本 + 本地清单」</summary>
    public static async Task<List<string>> ListReleaseTagsAsync(CancellationToken ct)
    {
        var tags = new List<string>();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{RepoSlug}/releases?per_page=30");
            req.Headers.UserAgent.ParseAdd("MDVTool/2.1");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await ComfyNet.Http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return tags;
            foreach (var r in doc.RootElement.EnumerateArray())
            {
                if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) continue;
                if (r.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    var tag = t.GetString();
                    if (!string.IsNullOrWhiteSpace(tag)) tags.Add(tag!);
                }
            }
        }
        catch { /* 离线 / 限流：只提供最新版本与本地清单 */ }
        return tags;
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static ReleaseManifest? Parse(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            var m = JsonSerializer.Deserialize<ReleaseManifest>(json.TrimStart('\uFEFF'), JsonOpts);
            if (m == null) return null;
            m.Artifacts ??= new List<ReleaseArtifact>();
            return m;
        }
        catch { return null; }
    }

    public static bool VerifyManifestSignature(ReleaseManifest m) =>
        UpdateService.VerifyDetached(m.Payload(), m.Sig);

    public static async Task<(ReleaseManifest? Manifest, string? Error)> LoadManifestAsync(string source, CancellationToken ct)
    {
        try
        {
            string json;
            if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                json = await ComfyNet.Http.GetStringAsync(source, ct);
            else
                json = await File.ReadAllTextAsync(source, ct);

            var m = Parse(json);
            return m == null
                ? (null, "清单文件内容不合法（不是有效的 JSON 发布清单）")
                : (m, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return (null, "读取发布清单失败：" + ex.Message);
        }
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        using var sha = SHA256.Create();
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        var hash = await sha.ComputeHashAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>校验一个本地文件是否官方原版</summary>
    public static async Task<FileVerifyResult> VerifyFileAsync(
        string path, ReleaseManifest? manifest, string? manifestError, CancellationToken ct)
    {
        var res = new FileVerifyResult { FileName = Path.GetFileName(path) };
        if (!File.Exists(path))
        {
            res.Title = "无法验证";
            res.Summary = "文件不存在：" + path;
            return res;
        }

        var fi = new FileInfo(path);
        res.Size = fi.Length;
        res.Sha256 = await ComputeSha256Async(path, ct);

        // ---- 发布清单本身 ----
        if (manifest == null)
        {
            res.Verdict = FileVerdict.Unverifiable;
            res.Title = "无法验证";
            res.Summary = string.IsNullOrWhiteSpace(manifestError)
                ? "没有可用的官方发布清单，无法证明这个文件是官方原版。"
                : manifestError!;
            res.Lines.Add(new CheckLine { Label = "发布清单签名", Value = "未取得清单", State = "warn" });
            res.Lines.Add(new CheckLine { Label = "SHA-256", Value = res.Sha256, State = "info" });
            res.Lines.Add(new CheckLine { Label = "文件大小", Value = Fmt.Human(res.Size), State = "info" });
            return res;
        }

        bool sigOk = VerifyManifestSignature(manifest);
        res.ManifestVersion = manifest.Version;
        res.Lines.Add(new CheckLine
        {
            Label = "发布清单签名",
            Value = sigOk ? "有效（Mandydavi 发布密钥）" : "无效或缺失",
            State = sigOk ? "ok" : "fail"
        });
        res.Lines.Add(new CheckLine
        {
            Label = "发布版本",
            Value = string.IsNullOrWhiteSpace(manifest.Version) ? "—" : "v" + manifest.Version,
            State = "info"
        });

        if (!sigOk)
        {
            res.Verdict = FileVerdict.Unverifiable;
            res.Title = "无法验证";
            res.Summary = "发布清单的签名无效或缺失，不能作为官方依据（清单可能被篡改）。";
            res.Lines.Add(new CheckLine { Label = "SHA-256", Value = res.Sha256, State = "info" });
            res.Lines.Add(new CheckLine { Label = "文件大小", Value = Fmt.Human(res.Size), State = "info" });
            return res;
        }

        // ---- 清单里找对应产物 ----
        var art = manifest.Find(res.FileName);
        if (art == null)
        {
            res.Verdict = FileVerdict.Unverifiable;
            res.Title = "无法验证";
            res.Summary = $"签名清单（v{manifest.Version}）里没有名为「{res.FileName}」的发布产物，无法证明它是官方原版。";
            res.Lines.Add(new CheckLine { Label = "SHA-256", Value = res.Sha256, State = "info" });
            res.Lines.Add(new CheckLine { Label = "文件大小", Value = Fmt.Human(res.Size), State = "info" });
            return res;
        }

        bool sizeOk = art.Size == res.Size;
        bool hashOk = string.Equals(art.Sha256 ?? "", res.Sha256, StringComparison.OrdinalIgnoreCase);

        res.Lines.Add(new CheckLine
        {
            Label = "SHA-256",
            Value = hashOk ? "一致" : $"不一致（官方 {Short(art.Sha256)}，本地 {Short(res.Sha256)}）",
            State = hashOk ? "ok" : "fail"
        });
        res.Lines.Add(new CheckLine
        {
            Label = "文件大小",
            Value = sizeOk ? $"一致（{Fmt.Human(res.Size)}）" : $"不一致（官方 {Fmt.Human(art.Size)}，本地 {Fmt.Human(res.Size)}）",
            State = sizeOk ? "ok" : "fail"
        });
        if (!string.IsNullOrWhiteSpace(art.Type))
            res.Lines.Add(new CheckLine { Label = "文件类型", Value = art.Type, State = "info" });

        // ---- Windows Authenticode（可选项：没有代码签名证书时如实显示未签名）----
        var ai = CheckAuthenticode(path);
        res.Lines.Add(new CheckLine
        {
            Label = "Windows 数字签名",
            Value = !ai.Signed ? "未签名（尚未配置代码签名证书）" : "已签名 · " + ai.Subject,
            State = !ai.Signed ? "info" : "ok"
        });
        if (ai.Signed)
        {
            res.Lines.Add(new CheckLine
            {
                Label = "证书链",
                Value = ai.ChainTrusted ? "可信" : "不可信或不受系统信任",
                State = ai.ChainTrusted ? "ok" : "warn"
            });
            res.Lines.Add(new CheckLine
            {
                Label = "证书吊销状态",
                Value = ai.RevocationText,
                State = ai.Revocation == "Checked" ? "ok" : (ai.Revocation == "Revoked" ? "fail" : "warn")
            });
        }

        if (hashOk && sizeOk)
        {
            res.Verdict = FileVerdict.Official;
            res.Title = "官方原版";
            res.Summary = "签名有效，哈希与官方发布清单完全一致。";
        }
        else
        {
            res.Verdict = FileVerdict.Modified;
            res.Title = "文件已修改";
            res.Summary = "文件内容与官方发布清单不一致，不能认定为官方原版（可能下载损坏或被替换）。";
        }
        return res;
    }

    private static string Short(string? h) => string.IsNullOrEmpty(h) ? "—" : (h.Length <= 12 ? h : h[..12] + "…");

    // ==================================================================
    // Windows Authenticode：读取签名者并调用 WinVerifyTrust 校验证书链
    // ==================================================================
    private static readonly Guid WinTrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public int cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public int cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public int dwUIChoice;
        public int fdwRevocationChecks;
        public int dwUnionChoice;
        public IntPtr pFile;
        public int dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public int dwProvFlags;
        public int dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid actionId, ref WinTrustData data);

    /// <summary>Authenticode 验证结果：把「签名 / 证书链 / 吊销状态」拆开如实报告</summary>
    public sealed class AuthenticodeInfo
    {
        public bool Signed { get; set; }
        public string Subject { get; set; } = "";
        public string Thumbprint { get; set; } = "";
        public bool ChainTrusted { get; set; }
        /// <summary>Checked / Unavailable / Revoked / NotChecked</summary>
        public string Revocation { get; set; } = "NotChecked";

        public string RevocationText => Revocation switch
        {
            "Checked" => "已检查（通过）",
            "Revoked" => "证书已被吊销",
            "Unavailable" => "暂时无法确认（离线或缓存不可用）",
            _ => "未检查"
        };
    }

    private const int CertERevoked = unchecked((int)0x80092010);
    private const int TrustENoSignature = unchecked((int)0x800B0100);
    private const int TrustESubjectNotTrusted = unchecked((int)0x800B0004);

    /// <summary>调用 WinVerifyTrust 校验证书链；revocation=1 表示同时检查吊销（缓存优先，离线不阻塞）</summary>
    private static int VerifyTrust(string path, int revocation)
    {
        IntPtr filePtr = IntPtr.Zero;
        try
        {
            var fi = new WinTrustFileInfo
            {
                cbStruct = Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = filePtr = Marshal.StringToHGlobalUni(path)
            };
            var data = new WinTrustData
            {
                cbStruct = Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2,                     // WTD_UI_NONE
                fdwRevocationChecks = revocation,   // 0 = NONE，1 = WHOLECHAIN
                dwUnionChoice = 1,                  // WTD_CHOICE_FILE
                pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>()),
                dwStateAction = 1,                  // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00001000            // WTD_CACHE_ONLY_URL_RETRIEVAL：离线也不卡住
            };
            Marshal.StructureToPtr(fi, data.pFile, false);
            try
            {
                int hr = WinVerifyTrust(IntPtr.Zero, WinTrustActionGenericVerifyV2, ref data);
                data.dwStateAction = 2;             // WTD_STATEACTION_CLOSE
                try { WinVerifyTrust(IntPtr.Zero, WinTrustActionGenericVerifyV2, ref data); } catch { }
                return hr;
            }
            finally
            {
                Marshal.FreeHGlobal(data.pFile);
            }
        }
        catch
        {
            return TrustENoSignature;
        }
        finally
        {
            if (filePtr != IntPtr.Zero) Marshal.FreeHGlobal(filePtr);
        }
    }

    /// <summary>
    /// 读取并校验证书：先带吊销检查（缓存优先），失败再单独判断证书链；
    /// 离线时吊销状态会如实报告为「暂时无法确认」，不会说成绝对安全。
    /// </summary>
    public static AuthenticodeInfo CheckAuthenticode(string path)
    {
        var info = new AuthenticodeInfo();
        try
        {
            // CreateFromSignedFile 是唯一能直接从 PE 的 Authenticode 签名里取签名者证书的 API，
            // .NET 10 标记为过时但没有等价替代（X509CertificateLoader 只能读证书文件）。
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            info.Signed = true;
            info.Subject = cert.Subject;
            info.Thumbprint = cert.Thumbprint;
        }
        catch
        {
            return info; // 没有 Authenticode 签名（或不是可签名的 PE 文件）
        }

        int hrRev = VerifyTrust(path, 1);           // 含吊销检查
        if (hrRev == 0)
        {
            info.ChainTrusted = true;
            info.Revocation = "Checked";
            return info;
        }
        if (hrRev == CertERevoked)
        {
            info.ChainTrusted = false;
            info.Revocation = "Revoked";
            return info;
        }

        // 吊销检查失败（离线 / 缓存缺失等）→ 不查吊销再判断证书链本身
        int hr = VerifyTrust(path, 0);
        info.ChainTrusted = hr == 0;
        info.Revocation = hr == 0 ? "Unavailable" : "NotChecked";
        if (hr == TrustESubjectNotTrusted) info.ChainTrusted = false;
        return info;
    }
}
