using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MDVTool;

public partial class ModelsPage : UserControl
{
    private string _type = "all";
    private string _query = "";
    private bool _ready;

    private static readonly (string Key, string Label)[] TypeOrder =
    {
        ("ckpt", "Checkpoint"), ("lora", "LoRA"), ("vae", "VAE"), ("control", "ControlNet"),
        ("embed", "Embedding"), ("llm", "对话模型 / GGUF"), ("audio", "语音"), ("vision", "视觉"),
        ("upscale", "Upscale"), ("textenc", "Text Encoder"), ("other", "其他")
    };

    public ModelsPage()
    {
        InitializeComponent();
        _ready = true;

        AppHost.I.ModelsChanged += OnModelsChanged;
        Loaded += (_, _) => { DirText.Text = App.Settings.ModelsDir; OnModelsChanged(); };
        Unloaded += (_, _) => AppHost.I.ModelsChanged -= OnModelsChanged;
    }

    private void OnModelsChanged()
    {
        if (!_ready) return;
        var roots = AppHost.I.ModelScanRoots();
        DirText.Text = string.Join("  ·  ", roots);
        DirText.ToolTip = DirText.Text;
        BuildChips();
        Refresh();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        ScanBtn.IsEnabled = false;
        AppHost.I.Toast("正在扫描模型目录…");
        try { await AppHost.I.ScanModelsAsync(); }
        finally { ScanBtn.IsEnabled = true; }
        AppHost.I.Toast($"扫描完成：共 {AppHost.I.Models.Count} 个模型");
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        _query = (SearchBox.Text ?? "").Trim().ToLowerInvariant();
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_ready) Refresh();
    }

    // ==================================================================
    // 筛选 chips
    // ==================================================================
    private Border MakeChip(string text, bool on, Action click)
    {
        var b = new Border
        {
            Height = 28, Padding = new Thickness(11, 0, 11, 0), CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 0, 6, 6), Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        if (on)
        {
            b.Background = (Brush)FindResource("FlAccent");
            b.BorderBrush = (Brush)FindResource("FlAccent");
            ((TextBlock)b.Child).Foreground = (Brush)FindResource("FlAccentText");
        }
        else
        {
            b.Background = (Brush)FindResource("FlSurface");
            b.BorderBrush = (Brush)FindResource("FlBorder");
            ((TextBlock)b.Child).Foreground = (Brush)FindResource("FlText2");
        }
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    private void BuildChips()
    {
        TypeChips.Children.Clear();
        var all = AppHost.I.Models;

        TypeChips.Children.Add(MakeChip("全部", _type == "all", () =>
        {
            _type = "all"; BuildChips(); Refresh();
        }));

        foreach (var (key, label) in TypeOrder)
        {
            int c = all.Count(m => m.TypeKey == key);
            if (c == 0) continue;
            string k = key;
            TypeChips.Children.Add(MakeChip($"{label} {c}", _type == k, () =>
            {
                _type = k; BuildChips(); Refresh();
            }));
        }

        int anomaly = all.Count(m => m.Anomaly);
        TypeChips.Children.Add(MakeChip($"归档异常 {anomaly}", _type == "anomaly", () =>
        {
            _type = "anomaly"; BuildChips(); Refresh();
        }));
    }

    // ==================================================================
    // 列表刷新
    // ==================================================================
    private void Refresh()
    {
        var all = AppHost.I.Models;

        var list = all.Where(m =>
            (_type == "all" || (_type == "anomaly" ? m.Anomaly : m.TypeKey == _type)) &&
            (string.IsNullOrEmpty(_query) ||
             (m.Name + " " + m.Framework + " " + m.TypeLabel + " " + m.Quant + " " + m.Dir)
                 .ToLowerInvariant().Contains(_query))).ToList();

        ModelList.ItemsSource = list;
        EmptyBox.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        StatCount.Text = all.Count.ToString();
        StatSize.Text = Fmt.Human(all.Sum(m => m.Size));
        StatTypes.Text = all.Select(m => m.TypeKey).Distinct().Count().ToString();

        AutoClassText.Text = App.Settings.AutoCategory ? "自动分类 开启" : "自动分类 关闭";
        try
        {
            AutoClassText.Foreground = (Brush)FindResource(App.Settings.AutoCategory ? "FlSuccess" : "FlText3");
        }
        catch { }
    }

    // ==================================================================
    // 行操作
    // ==================================================================
    private void OpenDir_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ModelItem m) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{m.Path}\"") { UseShellExecute = true });
        }
        catch { AppHost.I.Toast("打开目录失败"); }
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ModelItem m) return;
        try { Clipboard.SetText(m.Path); AppHost.I.Toast("已复制路径"); }
        catch { AppHost.I.Toast("复制失败"); }
    }
}
