using System;
using System.Diagnostics;
using System.Globalization;

namespace MDVTool;

/// <summary>
/// 计划任务与带宽调度：
/// - 下载时间窗口（如 02:00–08:00，支持跨午夜）
/// - 每任务定时开始 + 优先级（由 AppHost 队列消费）
/// - 安静模式：临时把总带宽压到更低值
/// - 全部完成后动作：关机 / 睡眠 / 不做
/// </summary>
public static class Scheduler
{
    public static bool TryParseHm(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace('：', ':');
        if (!TimeSpan.TryParseExact(s, new[] { @"h\:mm", @"hh\:mm", @"h\:m" },
                CultureInfo.InvariantCulture, out time)) return false;
        return time >= TimeSpan.Zero && time < TimeSpan.FromDays(1);
    }

    public static string FormatHm(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}";

    /// <summary>当前是否在允许下载的时间窗口内；未启用窗口时恒为 true</summary>
    public static bool InWindow(AppSettings s, DateTime now)
    {
        if (!s.DownloadWindowEnabled) return true;
        if (!TryParseHm(s.WindowStart, out var start) || !TryParseHm(s.WindowEnd, out var end)) return true;
        var t = now.TimeOfDay;
        if (start == end) return true;
        if (start < end) return t >= start && t < end;
        return t >= start || t < end; // 跨午夜，例如 22:00–07:00
    }

    /// <summary>下一个窗口开始时间（用于界面提示）</summary>
    public static DateTime? NextWindowStart(AppSettings s, DateTime now)
    {
        if (!s.DownloadWindowEnabled) return null;
        if (!TryParseHm(s.WindowStart, out var start)) return null;
        var today = now.Date + start;
        return now.TimeOfDay < start ? today : today.AddDays(1);
    }

    public static string WindowText(AppSettings s)
    {
        if (!s.DownloadWindowEnabled) return "不限制下载时间";
        if (!TryParseHm(s.WindowStart, out var a) || !TryParseHm(s.WindowEnd, out var b)) return "时间格式无效";
        return $"{FormatHm(a)} – {FormatHm(b)}" + (a > b ? "（次日）" : "");
    }

    /// <summary>生效的总带宽上限（MB/s）：安静模式会取更小的那个；0 = 不限</summary>
    public static double EffectiveLimitMBps(AppSettings s)
    {
        double normal = s.SpeedLimitMBps > 0 ? s.SpeedLimitMBps : 0;
        if (!s.QuietMode) return normal;
        double quiet = s.QuietLimitMBps > 0 ? s.QuietLimitMBps : 2;
        return normal > 0 ? Math.Min(normal, quiet) : quiet;
    }

    public static bool IsDue(DownloadTask t, DateTime now) => t.ScheduledAt == null || t.ScheduledAt.Value <= now;

    public static string PriorityText(int p) => p >= 2 ? "高" : p <= 0 ? "低" : "普通";

    /// <summary>全部任务完成后执行的动作说明；返回空串表示不执行</summary>
    public static string RunAfterAllDone(AppSettings s)
    {
        var act = (s.AfterAllDone ?? "none").ToLowerInvariant();
        try
        {
            if (act == "shutdown")
            {
                Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 60 /c \"MDV Tool: all downloads finished. Shutting down in 60 seconds.\"")
                { CreateNoWindow = true, UseShellExecute = false });
                return "全部下载已完成，系统将在 60 秒后关机（命令行执行 shutdown /a 可取消）";
            }
            if (act == "sleep")
            {
                Process.Start(new ProcessStartInfo("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0")
                { CreateNoWindow = true, UseShellExecute = false });
                return "全部下载已完成，系统即将进入睡眠";
            }
        }
        catch (Exception ex)
        {
            return "执行完成后动作失败：" + ex.Message;
        }
        return "";
    }
}
