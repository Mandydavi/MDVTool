using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace MDVTool;

public sealed class DupGroup
{
    public long Size { get; init; }
    public List<string> Files { get; init; } = new();
    public string SizeText => Fmt.Human(Size);
    public string Title => $"{Files.Count} 个相同文件 · 每个 {SizeText}";
    public string Sub => $"可释放 {Fmt.Human(Size * (Files.Count - 1))}";
    public string FilesText => string.Join("\n", Files);
}

/// <summary>
/// 重复文件检测：先按大小分组，再对同大小的文件算「首 64 KB + 尾 64 KB + 长度」的快速指纹，
/// 避免对整块硬盘做全量哈希；结果按可释放空间从大到小排列。
/// </summary>
public static class DuplicateDetector
{
    private static readonly HashSet<string> SkipExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".aria2", ".tmp", ".part", ".crdownload", ".download", ".mdv"
    };

    public static List<DupGroup> Scan(IEnumerable<string> dirs, IProgress<string>? progress, CancellationToken ct)
    {
        var roots = dirs.Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .ToList();

        var bySize = new Dictionary<long, List<string>>();
        foreach (var root in roots)
        {
            progress?.Report("正在扫描 " + root);
            try
            {
                foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var ext = Path.GetExtension(f);
                        if (SkipExts.Contains(ext)) continue;
                        var len = new FileInfo(f).Length;
                        if (len < 1024) continue; // 太小不做重复判定，避免噪声
                        if (!bySize.TryGetValue(len, out var list)) bySize[len] = list = new List<string>();
                        list.Add(f);
                    }
                    catch { /* 单个文件读不到就跳过 */ }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* 目录无权限 */ }
        }

        var result = new List<DupGroup>();
        foreach (var kv in bySize.Where(k => k.Value.Count > 1))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"正在比对 {kv.Value.Count} 个 {Fmt.Human(kv.Key)} 的文件");
            var byHash = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var f in kv.Value)
            {
                var h = QuickHash(f, kv.Key);
                if (h == null) continue;
                if (!byHash.TryGetValue(h, out var list)) byHash[h] = list = new List<string>();
                list.Add(f);
            }
            foreach (var g in byHash.Values.Where(v => v.Count > 1))
                result.Add(new DupGroup { Size = kv.Key, Files = g.OrderBy(x => x).ToList() });
        }

        return result.OrderByDescending(g => g.Size * (g.Files.Count - 1)).ToList();
    }

    private static string? QuickHash(string path, long length)
    {
        try
        {
            const int chunk = 64 * 1024;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            using var sha = SHA256.Create();
            var buf = new byte[chunk];
            int n = fs.Read(buf, 0, (int)Math.Min(chunk, length));
            sha.TransformBlock(buf, 0, n, null, 0);
            if (length > chunk)
            {
                fs.Seek(Math.Max(chunk, length - chunk), SeekOrigin.Begin);
                int m = fs.Read(buf, 0, chunk);
                sha.TransformBlock(buf, 0, m, null, 0);
            }
            var lenBytes = BitConverter.GetBytes(length);
            sha.TransformBlock(lenBytes, 0, lenBytes.Length, null, 0);
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToHexString(sha.Hash!);
        }
        catch { return null; }
    }

    /// <summary>新建任务时快速查一下：目标目录里是否已有同名同大小的文件</summary>
    public static string? FindSameFile(string dir, string fileName, long sizeHint)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
            var path = Path.Combine(dir, fileName);
            if (!File.Exists(path)) return null;
            var fi = new FileInfo(path);
            if (sizeHint > 0 && fi.Length != sizeHint) return null;
            return path;
        }
        catch { return null; }
    }
}
