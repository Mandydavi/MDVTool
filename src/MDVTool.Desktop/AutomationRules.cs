using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace MDVTool;

/// <summary>一条自动化规则：条件（全部满足）→ 动作（按 校验 → 解压 → 移动 → 通知 顺序执行）</summary>
public sealed class AutoRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;

    // ---------------- 条件 ----------------
    /// <summary>扩展名列表，例如 [".safetensors",".gguf"]；空 = 任意</summary>
    public List<string> Extensions { get; set; } = new();
    /// <summary>分类名（视频/音乐/程序/压缩包/文档/图片/其他文件/AI 模型）；空 = 任意</summary>
    public string Category { get; set; } = "";
    public double MinSizeMB { get; set; }
    public double MaxSizeMB { get; set; }
    public string HostContains { get; set; } = "";
    public string NameContains { get; set; } = "";

    // ---------------- 动作 ----------------
    public bool ActionVerify { get; set; }
    public bool ActionExtract { get; set; }
    public bool ActionMove { get; set; }
    /// <summary>移动目录模板，支持 {models} {downloads} {category} {modelType} {ext} {name} {date}</summary>
    public string MoveTemplate { get; set; } = "";
    public bool ActionNotify { get; set; }
    public bool ActionAddToLibrary { get; set; }

    [JsonIgnore]
    public string ExtensionsText
    {
        get => string.Join(" ", Extensions);
        set => Extensions = (value ?? "")
            .Split(new[] { ' ', ',', ';', '，', '；' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.StartsWith('.') ? x : "." + x)
            .Select(x => x.ToLowerInvariant())
            .Distinct()
            .ToList();
    }

    [JsonIgnore]
    public string ConditionText
    {
        get
        {
            var parts = new List<string>();
            if (Extensions.Count > 0) parts.Add("扩展名 " + string.Join(" / ", Extensions));
            if (!string.IsNullOrWhiteSpace(Category)) parts.Add("分类 = " + Category);
            if (MinSizeMB > 0) parts.Add($"≥ {MinSizeMB:0.#} MB");
            if (MaxSizeMB > 0) parts.Add($"≤ {MaxSizeMB:0.#} MB");
            if (!string.IsNullOrWhiteSpace(HostContains)) parts.Add("来源含 " + HostContains);
            if (!string.IsNullOrWhiteSpace(NameContains)) parts.Add("文件名含 " + NameContains);
            return parts.Count == 0 ? "任意文件" : string.Join("，", parts);
        }
    }

    [JsonIgnore]
    public string ActionText
    {
        get
        {
            var parts = new List<string>();
            if (ActionVerify) parts.Add("完整性校验");
            if (ActionExtract) parts.Add("解压压缩包");
            if (ActionMove) parts.Add("移动到 " + (string.IsNullOrWhiteSpace(MoveTemplate) ? "默认归类目录" : MoveTemplate));
            if (ActionAddToLibrary) parts.Add("刷新模型库索引");
            if (ActionNotify) parts.Add("发送通知");
            return parts.Count == 0 ? "无动作" : string.Join(" → ", parts);
        }
    }

    public bool Matches(DownloadTask t)
    {
        if (Extensions.Count > 0)
        {
            var ext = Path.GetExtension(t.FileName ?? "").ToLowerInvariant();
            if (!Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) return false;
        }
        if (!string.IsNullOrWhiteSpace(Category))
        {
            bool isModel = AppHost.IsModelFile(t.FileName ?? "");
            var cat = isModel ? "AI 模型" : CategoryRouter.CategoryOf(t.FileName ?? "");
            if (!string.Equals(cat, Category.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        }
        long size = 0;
        try { if (File.Exists(t.DestPath)) size = new FileInfo(t.DestPath).Length; else size = t.Total; } catch { size = t.Total; }
        double mb = size / 1048576.0;
        if (MinSizeMB > 0 && mb < MinSizeMB) return false;
        if (MaxSizeMB > 0 && mb > MaxSizeMB) return false;
        if (!string.IsNullOrWhiteSpace(HostContains) &&
            (t.Host ?? "").IndexOf(HostContains.Trim(), StringComparison.OrdinalIgnoreCase) < 0) return false;
        if (!string.IsNullOrWhiteSpace(NameContains) &&
            (t.FileName ?? "").IndexOf(NameContains.Trim(), StringComparison.OrdinalIgnoreCase) < 0) return false;
        return true;
    }
}

public static class RuleStore
{
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MDVTool", "rules.json");

    public static List<AutoRule> Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var list = JsonSerializer.Deserialize<List<AutoRule>>(File.ReadAllText(FilePath));
                if (list != null)
                {
                    foreach (var r in list) r.Extensions ??= new();
                    return list;
                }
            }
        }
        catch { /* 损坏就回到默认规则 */ }
        return Defaults();
    }

    public static void Save(List<AutoRule> rules)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(rules, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch { /* 保存失败不影响下载 */ }
    }

    public static List<AutoRule> Defaults() => new()
    {
        new AutoRule
        {
            Id = "model-archive",
            Name = "AI 模型自动归档",
            Enabled = true,
            Extensions = new List<string> { ".safetensors", ".gguf", ".ckpt", ".pt", ".pth" },
            ActionVerify = true,
            ActionMove = true,
            MoveTemplate = @"{models}\{modelType}",
            ActionAddToLibrary = true
        },
        new AutoRule
        {
            Id = "zip-extract",
            Name = "压缩包自动解压",
            Enabled = false,
            Extensions = new List<string> { ".zip" },
            ActionExtract = true
        },
        new AutoRule
        {
            Id = "done-notify",
            Name = "下载完成后通知",
            Enabled = true,
            ActionNotify = true
        }
    };
}

/// <summary>下载完成后的自动处理引擎</summary>
public static class RuleEngine
{
    /// <summary>按顺序执行所有命中的启用规则，返回可读的处理记录</summary>
    public static async Task<string> RunAsync(DownloadTask task, List<AutoRule> rules, Action<string> log, CancellationToken ct)
    {
        if (task.Status is TaskStatus.Failed or TaskStatus.Canceled) return "";
        var lines = new List<string>();
        foreach (var rule in rules.Where(r => r.Enabled))
        {
            if (!rule.Matches(task)) continue;
            var done = new List<string>();

            if (rule.ActionVerify && task.VerifyState == VerifyState.NotChecked && File.Exists(task.DestPath))
            {
                var vr = await Checksum.VerifyTaskAsync(task, null, ct);
                done.Add(vr.State switch
                {
                    VerifyState.Verified => "校验通过",
                    VerifyState.Mismatch => "校验失败",
                    _ => "无校验依据"
                });
                if (vr.State == VerifyState.Mismatch) log($"[规则:{rule.Name}] 校验失败：{vr.Message}");
            }

            if (rule.ActionExtract)
            {
                var msg = await Task.Run(() => Extract(task), ct);
                if (!string.IsNullOrEmpty(msg)) done.Add(msg);
            }

            if (rule.ActionMove)
            {
                var msg = Move(task, rule);
                if (!string.IsNullOrEmpty(msg)) done.Add(msg);
            }

            if (rule.ActionAddToLibrary) done.Add("已加入模型库索引");
            if (rule.ActionNotify) done.Add("已通知");

            if (done.Count > 0)
            {
                lines.Add($"{rule.Name}：{string.Join("，", done)}");
                log($"[规则] {rule.Name} → {string.Join("，", done)}");
            }
            if (rule.ActionNotify)
                AppHost.I.Toast($"{rule.Name}：{task.FileName}");
        }

        var summary = string.Join("\n", lines);
        task.RuleSummary = summary;
        task.RefreshAll();
        if (rules.Any(r => r.Enabled && r.ActionAddToLibrary && r.Matches(task)))
            _ = AppHost.I.ScanModelsAsync();
        return summary;
    }

    private static string Extract(DownloadTask task)
    {
        try
        {
            var path = task.DestPath;
            if (!File.Exists(path)) return "";
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".zip") return $"{ext} 暂不支持自动解压（仅支持 ZIP）";

            var target = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                target = AppHost.UniquePath(target);
            Directory.CreateDirectory(target);

            int ok = 0, failed = 0;
            using var zip = ZipFile.OpenRead(path);
            foreach (var e in zip.Entries)
            {
                var dest = Path.GetFullPath(Path.Combine(target, e.FullName));
                if (!dest.StartsWith(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue; // 防目录穿越
                if (string.IsNullOrEmpty(e.Name)) { Directory.CreateDirectory(dest); continue; }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    e.ExtractToFile(dest, overwrite: true);
                    ok++;
                }
                catch { failed++; }
            }
            return failed == 0 ? $"已解压 {ok} 个文件到 {Path.GetFileName(target)}" : $"已解压 {ok} 个文件，{failed} 个失败";
        }
        catch (Exception ex)
        {
            return "解压失败：" + ex.Message;
        }
    }

    public static string ExpandTemplate(string template, DownloadTask task)
    {
        bool isModel = AppHost.IsModelFile(task.FileName ?? "");
        var tpl = string.IsNullOrWhiteSpace(template)
            ? (isModel ? @"{models}\{modelType}" : @"{downloads}\{category}")
            : template;

        var modelType = ComfyFolders.GuessFromName(task.FileName ?? "") ?? "checkpoints";
        return tpl
            .Replace("{models}", App.Settings.ModelsDir, StringComparison.OrdinalIgnoreCase)
            .Replace("{downloads}", App.Settings.DownloadDir, StringComparison.OrdinalIgnoreCase)
            .Replace("{category}", CategoryRouter.CategoryOf(task.FileName ?? ""), StringComparison.OrdinalIgnoreCase)
            .Replace("{modelType}", modelType, StringComparison.OrdinalIgnoreCase)
            .Replace("{ext}", Path.GetExtension(task.FileName ?? "").TrimStart('.'), StringComparison.OrdinalIgnoreCase)
            .Replace("{name}", Path.GetFileNameWithoutExtension(task.FileName ?? ""), StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", DateTime.Now.ToString("yyyy-MM-dd"), StringComparison.OrdinalIgnoreCase);
    }

    private static string Move(DownloadTask task, AutoRule rule)
    {
        try
        {
            if (!File.Exists(task.DestPath)) return ""; // BT 目录或多文件任务不移动

            var curDir = Path.GetDirectoryName(task.DestPath) ?? "";
            var isModel = AppHost.IsModelFile(task.FileName ?? "");

            // 模型已在 models 根目录且猜不出子目录时不强行搬到 checkpoints
            if (isModel && string.IsNullOrWhiteSpace(ComfyFolders.GuessFromName(task.FileName ?? "")) &&
                !string.IsNullOrWhiteSpace(curDir) &&
                curDir.StartsWith(Path.GetFullPath(App.Settings.ModelsDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return "";

            var dir = Path.GetFullPath(ExpandTemplate(rule.MoveTemplate, task));
            if (string.Equals(Path.GetFullPath(curDir).TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return "";

            Directory.CreateDirectory(dir);
            var dest = AppHost.UniquePath(Path.Combine(dir, Path.GetFileName(task.DestPath)));
            File.Move(task.DestPath, dest);

            task.DestPath = dest;
            task.FileName = Path.GetFileName(dest);
            task.Folder = dir;
            task.RefreshAll();
            return $"已移动到 {Path.GetFileName(dir)}";
        }
        catch (Exception ex)
        {
            return "移动失败：" + ex.Message;
        }
    }
}
