using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MDVTool;

public sealed class ModelHit
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public string Framework { get; init; } = "其他";
    public string Kind { get; init; } = "模型";
    public string Type { get; init; } = "";
}

public sealed class ModelScanResult
{
    public List<ModelHit> Hits { get; } = new();
    public List<string> ScannedDirs { get; } = new();
    public List<string> MissingDirs { get; } = new();

    public long TotalBytes => Hits.Sum(h => h.Size);

    /// <summary>按框架汇总：框架 → (数量, 字节)</summary>
    public List<(string Framework, int Count, long Bytes)> ByFramework() =>
        Hits.GroupBy(h => h.Framework)
            .Select(g => (g.Key, g.Count(), g.Sum(x => x.Size)))
            .OrderByDescending(x => x.Item3)
            .ToList();

    /// <summary>按类型汇总：Checkpoint / LoRA / VAE …</summary>
    public List<(string Kind, int Count, long Bytes)> ByKind() =>
        Hits.GroupBy(h => h.Kind)
            .Select(g => (g.Key, g.Count(), g.Sum(x => x.Size)))
            .OrderByDescending(x => x.Item2)
            .ToList();
}

/// <summary>
/// 模型扫描：只认扩展名 + 目录关键字，不依赖任何框架的元数据文件。
/// 目的是"用户把扫描目录加上，就能看到自己都有哪些模型、分别归到哪个框架"。
/// </summary>
public static class ModelScanner
{
    private static readonly Dictionary<string, string> ExtKind = new(StringComparer.OrdinalIgnoreCase)
    {
        [".safetensors"] = "Checkpoint",
        [".ckpt"] = "Checkpoint",
        [".pt"] = "PyTorch",
        [".pth"] = "PyTorch",
        [".bin"] = "Bin",
        [".gguf"] = "GGUF",
        [".ggml"] = "GGUF",
        [".onnx"] = "ONNX",
        [".tflite"] = "TFLite",
        [".sft"] = "Checkpoint",
    };

    /// <summary>目录名里出现这些词，就认为属于哪个框架（从深到浅匹配）</summary>
    private static readonly (string Keyword, string Framework)[] PathHints =
    {
        ("comfy", "ComfyUI"),
        ("ollama", "Ollama"),
        ("lm-studio", "LM Studio"),
        ("lmstudio", "LM Studio"),
        ("huggingface", "HF 缓存"),
        ("\\hub\\", "HF 缓存"),
        ("stable-diffusion", "SD WebUI"),
        ("sd-webui", "SD WebUI"),
        ("fooocus", "Fooocus"),
        ("invokeai", "InvokeAI"),
    };

    public static ModelScanResult Scan(IEnumerable<string> roots, int maxDepth = 4, Action<string>? log = null)
    {
        var result = new ModelScanResult();

        foreach (var raw in roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string root = Environment.ExpandEnvironmentVariables(raw.Trim());
            try
            {
                if (!Directory.Exists(root))
                {
                    result.MissingDirs.Add(root);
                    continue;
                }
                result.ScannedDirs.Add(root);
                Walk(root, root, 0, maxDepth, result.Hits, log);
            }
            catch (Exception ex)
            {
                log?.Invoke($"[模型扫描] {root} 失败：{ex.Message}");
            }
        }

        return result;
    }

    private static void Walk(string root, string dir, int depth, int maxDepth,
                             List<ModelHit> hits, Action<string>? log)
    {
        if (depth > maxDepth) return;

        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir); }
        catch { files = Array.Empty<string>(); }

        foreach (var f in files)
        {
            string ext = System.IO.Path.GetExtension(f);
            if (!ExtKind.TryGetValue(ext, out var kind)) continue;

            long size = 0;
            try { size = new FileInfo(f).Length; } catch { }
            if (size < 1024 * 64) continue;   // 太小的多半是占位/配置

            string rel = f.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? f[root.Length..].TrimStart('\\', '/')
                : f;

            hits.Add(new ModelHit
            {
                Name = System.IO.Path.GetFileName(f),
                Path = f,
                Size = size,
                Kind = kind,
                // 用完整路径判断框架：ComfyUI 的关键字通常出现在根目录名里，而不是相对路径里
                Framework = FrameworkOf(f),
                Type = ext.TrimStart('.').ToUpperInvariant(),
            });
        }

        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(dir); }
        catch { return; }

        foreach (var d in dirs)
        {
            string name = System.IO.Path.GetFileName(d);
            if (name.StartsWith(".")) continue;
            Walk(root, d, depth + 1, maxDepth, hits, log);
        }
    }

    private static string FrameworkOf(string relativePath)
    {
        string p = "\\" + relativePath.Replace('/', '\\').ToLowerInvariant();
        foreach (var (kw, fw) in PathHints)
            if (p.Contains(kw)) return fw;
        return "其他";
    }
}
