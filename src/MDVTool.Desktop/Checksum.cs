using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MDVTool;

/// <summary>文件完整性校验的三种结论</summary>
public enum VerifyState
{
    NotChecked,
    Verified,
    Mismatch,
    NoBasis
}

public sealed class VerifyResult
{
    public VerifyState State { get; set; } = VerifyState.NotChecked;
    public string Algo { get; set; } = "";
    public string Expected { get; set; } = "";
    public string Actual { get; set; } = "";
    public string Message { get; set; } = "";
    /// <summary>校验依据来源：手动填写 / 校验文件 / 无</summary>
    public string Source { get; set; } = "";

    public string StateText => State switch
    {
        VerifyState.Verified => "完整",
        VerifyState.Mismatch => "校验失败",
        VerifyState.NoBasis => "缺少校验依据",
        _ => "未校验"
    };
}

/// <summary>
/// 完整性校验：SHA-256 / SHA-1 / MD5。
/// 依据来源优先级：任务里记录的期望哈希 → 同目录的 .sha256 / .sha1 / .md5 校验文件 → 无依据。
/// </summary>
public static class Checksum
{
    public static string AlgoOfLength(int len) => len switch
    {
        32 => "MD5",
        40 => "SHA-1",
        64 => "SHA-256",
        _ => ""
    };

    public static string Normalize(string? hash) => (hash ?? "").Trim().ToLowerInvariant();

    /// <summary>从任意文本里提取第一个 32/40/64 位十六进制哈希，并按其长度判断算法</summary>
    public static (string Algo, string Hash) ParseHash(string? input)
    {
        var s = input ?? "";
        var m = Regex.Match(s, @"\b[0-9a-fA-F]{64}\b|\b[0-9a-fA-F]{40}\b|\b[0-9a-fA-F]{32}\b");
        if (!m.Success)
        {
            var t = s.Trim();
            if (Regex.IsMatch(t, "^[0-9a-fA-F]{32,64}$")) m = Regex.Match(t, "^[0-9a-fA-F]+$");
            else return ("", "");
        }
        var h = m.Value.ToLowerInvariant();
        return (AlgoOfLength(h.Length), h);
    }

    private static HashAlgorithm Create(string algo) => algo.ToUpperInvariant() switch
    {
        "MD5" => MD5.Create(),
        "SHA-1" or "SHA1" => SHA1.Create(),
        _ => SHA256.Create()
    };

    public static async Task<string> ComputeAsync(string path, string algo, Action<double>? progress, CancellationToken ct)
    {
        using var ha = Create(algo);
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        var buf = new byte[1 << 20];
        long total = fs.Length, read = 0;
        int n;
        while ((n = await fs.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
        {
            ha.TransformBlock(buf, 0, n, null, 0);
            read += n;
            if (total > 0) progress?.Invoke(read * 100.0 / total);
        }
        ha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(ha.Hash!).ToLowerInvariant();
    }

    /// <summary>
    /// 在文件同目录查找校验文件：file.sha256 / file.sha1 / file.md5 / file.sha256.txt 等
    /// </summary>
    public static (string Algo, string Hash, string Source)? FindSidecar(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var candidates = new (string File, string Algo)[]
            {
                (path + ".sha256", "SHA-256"), (path + ".sha256.txt", "SHA-256"), (path + ".SHA256", "SHA-256"),
                (path + ".sha1", "SHA-1"), (path + ".sha1.txt", "SHA-1"),
                (path + ".md5", "MD5"), (path + ".md5.txt", "MD5"),
            };
            foreach (var (f, algo) in candidates)
            {
                if (!File.Exists(f)) continue;
                var (_, hash) = ParseHash(File.ReadAllText(f));
                if (hash.Length > 0) return (algo, hash, Path.GetFileName(f));
            }

            // 文件名.sha256 另一种常见命名：model.sha256（与文件同目录）
            var dir = Path.GetDirectoryName(path);
            var name = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                foreach (var (suffix, algo) in new[] { (".sha256", "SHA-256"), (".sha1", "SHA-1"), (".md5", "MD5") })
                {
                    var f = Path.Combine(dir, name + suffix);
                    if (!File.Exists(f)) continue;
                    var (_, hash) = ParseHash(File.ReadAllText(f));
                    if (hash.Length > 0) return (algo, hash, Path.GetFileName(f));
                }
            }
        }
        catch { /* 校验文件读不到就当没有 */ }
        return null;
    }

    /// <summary>按「期望哈希 → 校验文件 → 无依据」的顺序校验一个文件</summary>
    public static async Task<VerifyResult> VerifyFileAsync(
        string path, string? expectedInput, Action<double>? progress, CancellationToken ct)
    {
        var r = new VerifyResult();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            r.State = VerifyState.NoBasis;
            r.Message = "文件不存在，无法校验";
            return r;
        }

        string algo = "", expected = "", source = "";
        if (!string.IsNullOrWhiteSpace(expectedInput))
        {
            var (a, h) = ParseHash(expectedInput);
            if (h.Length > 0) { algo = a; expected = h; source = "手动填写"; }
        }
        if (expected.Length == 0)
        {
            var sc = FindSidecar(path);
            if (sc != null) { algo = sc.Value.Algo; expected = sc.Value.Hash; source = sc.Value.Source; }
        }

        if (expected.Length == 0)
        {
            r.State = VerifyState.NoBasis;
            if (path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var (good, msg) = Safetensors.Verify(path);
                    r.Message = good
                        ? "缺少哈希依据；已做 safetensors 结构检查：通过"
                        : "缺少哈希依据；safetensors 结构检查失败：" + msg;
                }
                catch (Exception ex)
                {
                    r.Message = "缺少哈希依据；结构检查异常：" + ex.Message;
                }
            }
            else
            {
                r.Message = "缺少校验依据（未提供哈希，同目录也没有 .sha256 / .sha1 / .md5 文件）";
            }
            return r;
        }

        r.Algo = algo;
        r.Expected = expected;
        r.Source = source;
        try
        {
            r.Actual = await ComputeAsync(path, algo, progress, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            r.State = VerifyState.NoBasis;
            r.Message = "读取文件失败：" + ex.Message;
            return r;
        }

        r.State = string.Equals(r.Actual, expected, StringComparison.OrdinalIgnoreCase)
            ? VerifyState.Verified
            : VerifyState.Mismatch;
        r.Message = r.State == VerifyState.Verified
            ? $"{algo} 校验通过（依据：{source}）"
            : $"{algo} 不匹配：期望 {Short(expected)}，实际 {Short(r.Actual)}";
        return r;
    }

    private static string Short(string h) => h.Length <= 16 ? h : h[..16] + "…";

    /// <summary>把校验结论写回任务（供 AppHost / 任务详情共用）</summary>
    public static async Task<VerifyResult> VerifyTaskAsync(DownloadTask task, Action<double>? progress, CancellationToken ct)
    {
        var res = await VerifyFileAsync(task.DestPath, task.ExpectedHash, progress, ct);
        task.VerifyState = res.State;
        task.HashAlgo = res.Algo;
        task.ActualHash = res.Actual;
        task.VerifyMessage = res.Message;
        task.RefreshAll();
        return res;
    }
}
