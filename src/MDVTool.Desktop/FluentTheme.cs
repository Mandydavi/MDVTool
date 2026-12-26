using System;
using System.Windows;
using Microsoft.Win32;

namespace MDVTool;

/// <summary>
/// Fluent 2.0 主题管理：Auto / Light / Dark。
/// 默认跟随 Windows；运行中监听系统主题变化并动态替换资源字典（无需重启）。
/// </summary>
public static class FluentTheme
{
    /// <summary>auto / light / dark</summary>
    public static string Mode { get; private set; } = "auto";
    public static bool IsDark { get; private set; }

    /// <summary>主题实际应用后触发（用于刷新依赖颜色值的自绘控件）</summary>
    public static event Action? Changed;

    private static bool _hooked;
    private const string LightSource = "Themes/Fluent.Light.xaml";
    private const string DarkSource = "Themes/Fluent.Dark.xaml";

    public static void Init()
    {
        if (!_hooked)
        {
            _hooked = true;
            try
            {
                SystemEvents.UserPreferenceChanged += (_, e) =>
                {
                    if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
                    {
                        if (Mode == "auto") Apply("auto");
                    }
                };
            }
            catch { /* 无系统事件时退化：启动时读一次 */ }
        }
        Apply(App.Settings.ThemeMode);
    }

    public static void Apply(string? mode)
    {
        Mode = string.IsNullOrWhiteSpace(mode) ? "auto" : mode!.Trim().ToLowerInvariant();
        if (Mode is not ("auto" or "light" or "dark")) Mode = "auto";

        bool dark = Mode switch
        {
            "dark" => true,
            "light" => false,
            _ => IsSystemDark()
        };

        IsDark = dark;
        SwapDict(dark ? DarkSource : LightSource);
        Changed?.Invoke();
    }

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch { }
        return false;
    }

    private static void SwapDict(string source)
    {
        var app = Application.Current;
        if (app == null) return;

        var md = app.Resources.MergedDictionaries;
        var uri = new Uri(source, UriKind.Relative);
        for (int i = 0; i < md.Count; i++)
        {
            var s = md[i].Source?.OriginalString ?? "";
            if (s.StartsWith("Themes/Fluent.", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("Controls", StringComparison.OrdinalIgnoreCase))
            {
                md[i] = new ResourceDictionary { Source = uri };
                return;
            }
        }
        md.Add(new ResourceDictionary { Source = uri });
    }
}
