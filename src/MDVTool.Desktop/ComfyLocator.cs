using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MDVTool;

/// <summary>
/// 自动探测 ComfyUI 的模型目录。
/// 每个用户的安装位置都不一样，所以按「ComfyUI 配置 → extra_model_paths.yaml → 常见位置 → 各固定磁盘顶层/二级目录」的顺序找，
/// 只做有限深度的目录列举，不做全盘遍历。
/// </summary>
public static class ComfyLocator
{
    public sealed class Found
    {
        public string ModelsDir { get; init; } = "";
        public string Source { get; init; } = "";
    }

    public static List<Found> DetectAll()
    {
        var list = new List<Found>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? modelsDir, string source)
        {
            if (string.IsNullOrWhiteSpace(modelsDir)) return;
            try
            {
                var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(modelsDir.Trim()));
                if (!Directory.Exists(full)) return;
                if (!seen.Add(full)) return;
                list.Add(new Found { ModelsDir = full, Source = source });
            }
            catch { }
        }

        // 1) ComfyUI Desktop（Electron）的配置：%APPDATA%\ComfyUI\config.json
        try
        {
            string cfg = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ComfyUI", "config.json");
            if (File.Exists(cfg))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var name in new[] { "modelsDir", "modelsPath", "basePath" })
                    {
                        if (!doc.RootElement.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) continue;
                        var val = (v.GetString() ?? "").Trim();
                        if (val.Length == 0) continue;
                        Add(Path.Combine(val, "models"), "ComfyUI 配置");
                        Add(val, "ComfyUI 配置");
                    }
                }
            }
        }
        catch { }

        // 2) extra_model_paths.yaml：只取 base_path 指向的目录
        foreach (var yaml in CandidateYaml())
        {
            try
            {
                if (!File.Exists(yaml)) continue;
                foreach (var line in File.ReadLines(yaml))
                {
                    var t = line.Trim();
                    if (!t.StartsWith("base_path:", StringComparison.OrdinalIgnoreCase)) continue;
                    var val = t.Substring("base_path:".Length).Trim().Trim('"', '\'');
                    if (val.Length == 0) continue;
                    Add(Path.Combine(val, "models"), "extra_model_paths.yaml");
                    Add(val, "extra_model_paths.yaml");
                }
            }
            catch { }
        }

        // 3) 常见安装位置
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var p in new[]
        {
            Path.Combine(home, "ComfyUI", "models"),
            Path.Combine(home, "Documents", "ComfyUI", "models"),
            Path.Combine(home, "Desktop", "ComfyUI", "models"),
            Path.Combine(home, "Downloads", "ComfyUI", "models"),
            Path.Combine(home, "ComfyUI-Shared", "models"),
            Path.Combine(local, "ComfyUI", "models"),
            @"C:\Comfy-Desktop\ComfyUI-Shared\models",
            @"D:\Comfy-Desktop\ComfyUI-Shared\models",
            @"E:\Comfy-Desktop\ComfyUI-Shared\models",
        }) Add(p, "常见位置");

        // 4) 各固定磁盘：顶层目录名含 comfy，或顶层下一级目录名含 comfy（如 D:\AI\ComfyUI）
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                }
                catch { continue; }

                string root = drive.RootDirectory.FullName;
                IEnumerable<string> tops;
                try { tops = Directory.EnumerateDirectories(root); } catch { continue; }

                foreach (var top in tops)
                {
                    string name = Path.GetFileName(top);
                    if (name.Length == 0 || name.StartsWith("$")) continue;
                    if (name.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Program Files", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("ProgramData", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Users", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Recovery", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) continue;

                    if (name.IndexOf("comfy", StringComparison.OrdinalIgnoreCase) >= 0)
                        AddComfyRoots(Add, top, root + "顶层目录");

                    // 再下一层（只列举直接子目录，不做递归）
                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(top))
                        {
                            string sn = Path.GetFileName(sub);
                            if (sn.IndexOf("comfy", StringComparison.OrdinalIgnoreCase) >= 0)
                                AddComfyRoots(Add, sub, root + "二级目录");
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        return list;
    }

    private static void AddComfyRoots(Action<string?, string> add, string dir, string source)
    {
        add(Path.Combine(dir, "models"), source);
        add(Path.Combine(dir, "ComfyUI", "models"), source);
        add(Path.Combine(dir, "ComfyUI-Shared", "models"), source);
        add(Path.Combine(dir, "ComfyUI_windows_portable", "ComfyUI", "models"), source);
    }

    private static IEnumerable<string> CandidateYaml()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(appData, "ComfyUI", "extra_model_paths.yaml");
        yield return Path.Combine(home, "ComfyUI", "extra_model_paths.yaml");
        yield return Path.Combine(home, "ComfyUI", "extra_model_paths.yaml.example");
    }

    /// <summary>返回第一个探测到的模型目录；没找到返回 null</summary>
    public static Found? DetectFirst() => DetectAll().FirstOrDefault();
}
