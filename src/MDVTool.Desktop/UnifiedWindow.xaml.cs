using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MDVTool.Controls;

namespace MDVTool;

/// <summary>
/// 统一版界面（Bento 新方向）—— 按 docs/design/统一版-新方向.html 落地。
/// 暖白 + 墨蓝 + 香槟金；左侧分组导航 + Bento 工作台 + 全框架模型库 + 真实下载任务。
/// </summary>
public partial class UnifiedWindow : Window
{
    // ==================================================================
    // 颜色 / 样式小工具
    // ==================================================================
    private static Color Col(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush SB(string hex)
    {
        var b = new SolidColorBrush(Col(hex));
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush SInk = SB("#16202e");
    private static readonly SolidColorBrush SMuted = SB("#5c6878");
    private static readonly SolidColorBrush SFaint = SB("#8f9aab");
    private static readonly SolidColorBrush SLine = SB("#e9e4da");
    private static readonly SolidColorBrush SLine2 = SB("#f2eee6");
    private static readonly SolidColorBrush SNavy = SB("#1f2d45");
    private static readonly SolidColorBrush SNavySoft = SB("#eef2f8");
    private static readonly SolidColorBrush STrack = SB("#f0ece4");
    private static readonly SolidColorBrush SSoftBg = SB("#faf9f6");
    private static readonly SolidColorBrush SChipBg = SB("#f2eee6");
    private static readonly SolidColorBrush SGreen = SB("#2f7d5b");
    private static readonly SolidColorBrush SGreenSoft = SB("#e9f4ee");
    private static readonly SolidColorBrush SViolet = SB("#6b5bd0");
    private static readonly SolidColorBrush SVioletSoft = SB("#efeafc");
    private static readonly SolidColorBrush SCyan = SB("#217a8a");
    private static readonly SolidColorBrush SCyanSoft = SB("#e6f4f6");
    private static readonly SolidColorBrush SAmber = SB("#a9761c");
    private static readonly SolidColorBrush SAmberSoft = SB("#faf1e0");
    private static readonly SolidColorBrush SRose = SB("#b0507a");
    private static readonly SolidColorBrush SRoseSoft = SB("#fbeaf1");
    private static readonly SolidColorBrush SRed = SB("#b23b3b");
    private static readonly SolidColorBrush SRedSoft = SB("#fbebeb");
    private static readonly SolidColorBrush SGold = SB("#b08d57");

    // ==================================================================
    // 类型 / 框架定义
    // ==================================================================
    private sealed class TypeDef
    {
        public string Label = "", Icon = "", Fg = "#5c6878", Bg1 = "#f2eee6", Bg2 = "#faf9f6";
    }

    private static readonly Dictionary<string, TypeDef> TypeDefs = new()
    {
        ["llm"] = new() { Label = "LLM / GGUF", Icon = "chip", Fg = "#6b5bd0", Bg1 = "#efeafc", Bg2 = "#f8f5ff" },
        ["ckpt"] = new() { Label = "Checkpoint", Icon = "cube", Fg = "#1f2d45", Bg1 = "#eef2f8", Bg2 = "#f7f9fd" },
        ["lora"] = new() { Label = "LoRA", Icon = "sparkle", Fg = "#a9761c", Bg1 = "#faf1e0", Bg2 = "#fdf8ef" },
        ["vae"] = new() { Label = "VAE", Icon = "image", Fg = "#2f7d5b", Bg1 = "#e9f4ee", Bg2 = "#f5fbf8" },
        ["control"] = new() { Label = "ControlNet", Icon = "layers", Fg = "#217a8a", Bg1 = "#e6f4f6", Bg2 = "#f4fbfc" },
        ["embed"] = new() { Label = "Embedding", Icon = "list", Fg = "#5c6878", Bg1 = "#f2eee6", Bg2 = "#faf9f6" },
        ["audio"] = new() { Label = "语音", Icon = "audio", Fg = "#b0507a", Bg1 = "#fbeaf1", Bg2 = "#fdf5f9" },
        ["vision"] = new() { Label = "视觉", Icon = "eye", Fg = "#217a8a", Bg1 = "#e6f4f6", Bg2 = "#f4fbfc" },
        ["other"] = new() { Label = "其他", Icon = "file", Fg = "#5c6878", Bg1 = "#f2eee6", Bg2 = "#faf9f6" },
    };

    private sealed class FwDef
    {
        public string Key = "", Label = "", Icon = "", Fg = "#1f2d45", Bg = "#eef2f8";
    }

    private static readonly List<FwDef> Fws = new()
    {
        new() { Key = "comfyui", Label = "ComfyUI", Icon = "cube", Fg = "#6b5bd0", Bg = "#efeafc" },
        new() { Key = "ollama", Label = "Ollama", Icon = "chip", Fg = "#217a8a", Bg = "#e6f4f6" },
        new() { Key = "lmstudio", Label = "LM Studio", Icon = "chip", Fg = "#a9761c", Bg = "#faf1e0" },
        new() { Key = "webui", Label = "SD WebUI", Icon = "image", Fg = "#b0507a", Bg = "#fbeaf1" },
        new() { Key = "hf", Label = "HF 缓存", Icon = "layers", Fg = "#2f7d5b", Bg = "#e9f4ee" },
        new() { Key = "local", Label = "本地", Icon = "folder", Fg = "#1f2d45", Bg = "#eef2f8" },
    };

    private sealed class ModelItem
    {
        public string Name = "", Path = "", Framework = "", FwKey = "", TypeKey = "", TypeLabel = "", Quant = "", SizeText = "";
        public long Size;
    }

    private static readonly Dictionary<string, string> Titles = new()
    {
        ["home"] = "工作台", ["downloading"] = "下载中", ["done"] = "已完成", ["queue"] = "队列与限速",
        ["models"] = "模型库", ["sources"] = "模型来源", ["sniffer"] = "资源嗅探", ["tasks"] = "计划任务",
        ["plugins"] = "插件", ["api"] = "API 与 CLI", ["browser"] = "浏览器集成", ["update"] = "更新",
        ["settings"] = "设置", ["about"] = "关于与合规", ["detail"] = "下载详情"
    };

    // ==================================================================
    // 状态
    // ==================================================================
    private readonly List<DownloadTask> _tasks = new();
    private readonly Dictionary<string, CancellationTokenSource> _cts = new();
    private readonly Queue<DownloadTask> _queue = new();
    private readonly Dictionary<string, int> _taskConns = new();
    private readonly SemaphoreSlim _engineGate = new(1, 1);
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    private readonly Dictionary<string, FrameworkElement> _pages = new();
    private readonly Stack<string> _stack = new();

    private List<ModelItem> _models = new();
    private string _fwFilter = "all", _typeFilter = "all", _query = "";
    private ModelItem? _selectedModel;
    private DownloadTask? _detailTask;
    private string _cur = "home";
    private bool _ready;
    private bool _syncingNav;
    private int _running;

    // ==================================================================
    // 构造
    // ==================================================================
    public UnifiedWindow()
    {
        InitializeComponent();

        _pages["home"] = PageHome;
        _pages["downloading"] = PageDownloading;
        _pages["done"] = PageDone;
        _pages["queue"] = PageQueue;
        _pages["models"] = PageModels;
        _pages["sources"] = PageSources;
        _pages["sniffer"] = PageSniffer;
        _pages["tasks"] = PageTasks;
        _pages["plugins"] = PagePlugins;
        _pages["api"] = PageApi;
        _pages["browser"] = PageBrowser;
        _pages["update"] = PageUpdate;
        _pages["settings"] = PageSettings;
        _pages["about"] = PageAbout;
        _pages["detail"] = PageDetail;

        LoadTasks();
        LoadSettingsToUi();
        UpdateVersionUi();
        ShowPage("home", false);
        _ready = true;

        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastBox.Visibility = Visibility.Collapsed; };

        RefreshTaskLists();
        Tick();

        Loaded += async (_, _) =>
        {
            RefreshEngineUi();
            await CheckEngineAsync();
            if (App.Settings.ScanOnStart) await ScanModelsAsync();
            else
            {
                BuildFwChips();
                BuildTypeChips();
                RefreshModelView();
                RefreshSources();
            }
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        _tick.Stop();
        _toastTimer.Stop();
        try { TaskStore.Save(_tasks); } catch { }
        foreach (var c in _cts.Values) { try { c.Cancel(); } catch { } }
        base.OnClosed(e);
    }

    // ==================================================================
    // 导航
    // ==================================================================
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _syncingNav) return;
        if (sender is RadioButton rb && rb.Tag is string key) ShowPage(key);
    }

    private void ShowPage(string key, bool push = true)
    {
        if (!_pages.ContainsKey(key)) return;
        if (push && key != _cur) _stack.Push(_cur);
        foreach (var kv in _pages) kv.Value.Visibility = kv.Key == key ? Visibility.Visible : Visibility.Collapsed;
        _cur = key;
        PageTitle.Text = Titles.TryGetValue(key, out var t) ? t : key;
        BackBtn.Visibility = key == "detail" ? Visibility.Visible : Visibility.Collapsed;
        TopSearch.Visibility = key == "models" ? Visibility.Visible : Visibility.Collapsed;

        _syncingNav = true;
        foreach (var rb in FindChildren<RadioButton>(this))
            if (rb.GroupName == "nav") rb.IsChecked = (rb.Tag as string) == key;
        _syncingNav = false;

        PageScroll.ScrollToTop();

        if (key == "models") RefreshModelView();
        else if (key == "detail") RefreshDetail();
        else if (key == "queue") RefreshQueueUi();
        else if (key == "settings") LoadSettingsToUi();
        else if (key == "sources") RefreshSources();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        var prev = _stack.Count > 0 ? _stack.Pop() : "home";
        ShowPage(prev, false);
    }

    private void Quick_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string key) ShowPage(key);
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in FindChildren<T>(c)) yield return x;
        }
    }

    // ==================================================================
    // 窗口控制
    // ==================================================================
    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2) { ToggleMax(); return; }
        try { DragMove(); } catch { }
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => ToggleMax();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMax() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    // ==================================================================
    // Toast
    // ==================================================================
    private void Toast(string msg)
    {
        ToastText.Text = msg;
        ToastBox.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ==================================================================
    // 引擎（aria2c）
    // ==================================================================
    private async Task CheckEngineAsync()
    {
        try
        {
            if (Aria2.Find() == null) await EnsureEngineAsync();
        }
        catch { /* 静默失败，界面显示「引擎未就绪」 */ }
        RefreshEngineUi();
    }

    private async Task EnsureEngineAsync()
    {
        if (Aria2.Find() != null) return;
        await _engineGate.WaitAsync();
        try
        {
            if (Aria2.Find() != null) return;
            await InstallEngineAsync();
        }
        finally { _engineGate.Release(); }
    }

    private async Task InstallEngineAsync()
    {
        const string url = "https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip";
        var target = System.IO.Path.Combine(AppContext.BaseDirectory, "aria2c.exe");
        var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aria2-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var resp = await ComfyNet.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(tmp);
                await resp.Content.CopyToAsync(fs);
            }
            using (var zip = ZipFile.OpenRead(tmp))
            {
                var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals("aria2c.exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null) throw new InvalidOperationException("压缩包里没有 aria2c.exe");
                var staging = target + ".new";
                entry.ExtractToFile(staging, overwrite: true);
                if (File.Exists(target)) File.Delete(target);
                File.Move(staging, target);
            }
            Aria2.ResetCache();
        }
        catch { /* 下次启动或开始下载时再试 */ }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private void RefreshEngineUi()
    {
        bool ok = Aria2.Find() != null;
        EngineText.Text = ok ? "引擎就绪" : "引擎未就绪";
        EngineDot.Fill = ok ? SGreen : SAmber;
    }

    // ==================================================================
    // 任务：加载 / 展示 / 刷新
    // ==================================================================
    private void LoadTasks()
    {
        try
        {
            foreach (var r in TaskStore.Load())
            {
                var t = new DownloadTask
                {
                    Url = r.Url, Host = r.Host, FileName = r.FileName, Folder = r.Folder,
                    DestPath = r.DestPath, SizeHint = r.SizeHint
                };
                t.Total = r.Total;
                t.Done = r.Done;
                bool finished = Enum.TryParse<TaskStatus>(r.Status, out var st) &&
                                st is TaskStatus.Completed or TaskStatus.Failed or TaskStatus.Canceled;
                t.Status = finished ? st : TaskStatus.Canceled;
                t.Message = finished ? r.Message : "上次退出时未完成，可继续下载";
                _tasks.Add(t);
            }
        }
        catch { /* 历史损坏就当空 */ }
    }

    private List<DownloadTask> ActiveTasks() =>
        _tasks.Where(t => t.Status is TaskStatus.Queued or TaskStatus.Racing or TaskStatus.Connecting
                          or TaskStatus.Downloading or TaskStatus.Verifying).ToList();

    private List<DownloadTask> DoneTasks() =>
        _tasks.Where(t => t.Status == TaskStatus.Completed).OrderByDescending(t => t.AddedAt).ToList();

    private void RefreshTaskLists()
    {
        var active = ActiveTasks();
        var done = DoneTasks();
        SyncRows(HomeDlList, active);
        SyncRows(HomeRecentList, done.Take(5).ToList());
        SyncRows(DlList, active);
        SyncRows(DoneList, done);
        HomeDlCount.Text = $"{active.Count} 个";
        HomeDlEmpty.Visibility = active.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeRecentEmpty.Visibility = done.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DlEmpty.Visibility = active.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DoneEmpty.Visibility = done.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NavCntDl.Text = active.Count.ToString();
        NavCntDone.Text = done.Count.ToString();
        RefreshQueueUi();
    }

    private void SyncRows(StackPanel host, List<DownloadTask> list)
    {
        for (int i = host.Children.Count - 1; i >= 0; i--)
            if (host.Children[i] is TaskRowView rv && !list.Contains(rv.Task)) host.Children.RemoveAt(i);

        for (int i = 0; i < list.Count; i++)
        {
            var t = list[i];
            var existing = host.Children.OfType<TaskRowView>().FirstOrDefault(x => x.Task == t);
            if (existing == null)
            {
                existing = new TaskRowView(t, this);
                host.Children.Add(existing);
            }
            int idx = host.Children.IndexOf(existing);
            if (idx != i)
            {
                host.Children.Remove(existing);
                host.Children.Insert(Math.Min(i, host.Children.Count), existing);
            }
            existing.Update();
        }
    }

    private void Tick()
    {
        double totalBps = _tasks.Where(t => t.Status is TaskStatus.Downloading or TaskStatus.Racing or TaskStatus.Connecting)
            .Sum(t => t.SpeedBps);
        HomeSpeed.Text = (totalBps / 1048576.0).ToString("0.0");

        double todayGb = _tasks.Where(t => t.Status == TaskStatus.Completed && t.AddedAt.Date == DateTime.Today)
            .Sum(t => (double)Math.Max(t.Total, t.Done)) / 1073741824.0;
        HomeToday.Text = todayGb.ToString("0.0");

        int doneCount = _tasks.Count(t => t.Status == TaskStatus.Completed);
        int active = ActiveTasks().Count;
        HomeDone.Text = doneCount.ToString();

        foreach (var rv in HomeDlList.Children.OfType<TaskRowView>()) rv.Update();
        foreach (var rv in HomeRecentList.Children.OfType<TaskRowView>()) rv.Update();
        foreach (var rv in DlList.Children.OfType<TaskRowView>()) rv.Update();
        foreach (var rv in DoneList.Children.OfType<TaskRowView>()) rv.Update();
        if (_cur == "detail") RefreshDetail();

        NavCntDl.Text = active.ToString();
        NavCntDone.Text = doneCount.ToString();
        RefreshQueueUi();
    }

    private void RefreshQueueUi()
    {
        var s = App.Settings;
        int active = ActiveTasks().Count;
        QueueActivePill.Text = $"进行中 {active}";
        QueueDefaultInfo.Text = $"优先级中 · 并发 {Math.Max(1, s.MaxConcurrent)}";
        QueueMaxText.Text = s.MaxConcurrent.ToString();
        QueueLimitText.Text = s.SpeedLimitMBps > 0 ? $"{s.SpeedLimitMBps:0.#} MB/s" : "不限";
        QueueUnlimited.IsChecked = s.SpeedLimitMBps <= 0;
    }

    private void QueueUnlimited_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Settings;
        bool unlimited = QueueUnlimited.IsChecked == true;
        if (unlimited) s.SpeedLimitMBps = 0;
        else if (s.SpeedLimitMBps <= 0) s.SpeedLimitMBps = 32;
        s.Save();
        RefreshQueueUi();
        Toast(unlimited ? "已切换为不限速" : "已启用全局限速");
    }

    // ==================================================================
    // 任务行控件
    // ==================================================================
    private sealed class TaskRowView : Border
    {
        private readonly UnifiedWindow _win;
        private readonly TextBlock _sub, _pct, _name;
        private readonly Border _fill;

        public DownloadTask Task { get; }

        public TaskRowView(DownloadTask t, UnifiedWindow win)
        {
            _win = win;
            Task = t;

            Background = Brushes.White;
            BorderBrush = SLine;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(14);
            Padding = new Thickness(14, 12, 16, 12);
            Margin = new Thickness(0, 0, 0, 10);
            Cursor = Cursors.Hand;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });

            // 类型图标块
            var tile = new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(11),
                Background = SNavySoft, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0)
            };
            var icon = new VectorIcon
            {
                Kind = string.IsNullOrEmpty(t.BadgeIcon) ? "file" : t.BadgeIcon,
                Width = 20, Height = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = t.BadgeBrush ?? SNavy
            };
            tile.Child = icon;
            grid.Children.Add(tile);

            // 名称 + 副标题
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _name = new TextBlock
            {
                Text = string.IsNullOrEmpty(t.FileName) ? "（未命名）" : t.FileName,
                FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = SInk,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _sub = new TextBlock { FontSize = 12, Foreground = SFaint, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            info.Children.Add(_name);
            info.Children.Add(_sub);
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            // 进度条
            var track = new Border
            {
                Width = 170, Height = 7, CornerRadius = new CornerRadius(7),
                Background = STrack, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0)
            };
            _fill = new Border
            {
                Width = 0, Height = 7, CornerRadius = new CornerRadius(7),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new LinearGradientBrush(Col("#3a4a6a"), Col("#1f2d45"), 0)
            };
            track.Child = _fill;
            Grid.SetColumn(track, 2);
            grid.Children.Add(track);

            // 百分比
            _pct = new TextBlock
            {
                FontWeight = FontWeights.Bold, FontSize = 13, Foreground = SInk,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_pct, 3);
            grid.Children.Add(_pct);

            Child = grid;
            MouseLeftButtonUp += (_, _) => _win.OpenDetail(Task);
            Update();
        }

        public void Update()
        {
            var t = Task;
            double pct = t.Pct;
            _fill.Width = Math.Max(0, 170 * pct / 100.0);

            if (t.Status == TaskStatus.Completed)
            {
                _pct.Text = "完成";
                _pct.Foreground = SGreen;
            }
            else if (t.Status == TaskStatus.Failed)
            {
                _pct.Text = "失败";
                _pct.Foreground = SRed;
            }
            else if (t.Status == TaskStatus.Canceled)
            {
                _pct.Text = t.Done > 0 ? $"{pct:0}%" : "—";
                _pct.Foreground = SFaint;
            }
            else
            {
                _pct.Text = pct > 0 ? $"{pct:0}%" : "…";
                _pct.Foreground = SInk;
            }

            string size = t.Total > 0 ? $"{t.DoneText} / {t.TotalText}" : t.DoneText;
            string speed = t.SpeedBps > 1 ? " · " + Fmt.Speed(t.SpeedBps) : "";
            string msg = t.Status is TaskStatus.Failed or TaskStatus.Canceled && !string.IsNullOrWhiteSpace(t.Message)
                ? " · " + t.Message : "";
            _sub.Text = size + speed + msg;
        }
    }

    // ==================================================================
    // 详情页
    // ==================================================================
    private void OpenDetail(DownloadTask t)
    {
        _detailTask = t;
        ShowPage("detail");
    }

    private void DetailTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var tag = (sender as RadioButton)?.Tag as string ?? "t1";
        DetailT1.Visibility = tag == "t1" ? Visibility.Visible : Visibility.Collapsed;
        DetailT2.Visibility = tag == "t2" ? Visibility.Visible : Visibility.Collapsed;
        DetailT3.Visibility = tag == "t3" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshDetail()
    {
        var t = _detailTask;
        if (t == null) return;

        DetailPct.Text = t.Total > 0 ? $"{t.Pct:0}%" : "—";
        DetailStatusText.Text = "· " + (t.Status switch
        {
            TaskStatus.Queued => "排队中",
            TaskStatus.Racing => "多源竞速中",
            TaskStatus.Connecting => "正在连接…",
            TaskStatus.Downloading => "正在接收数据…",
            TaskStatus.Verifying => "校验中…",
            TaskStatus.Completed => "下载完成",
            TaskStatus.Failed => string.IsNullOrWhiteSpace(t.Message) ? "下载失败" : t.Message,
            TaskStatus.Canceled => string.IsNullOrWhiteSpace(t.Message) ? "已取消" : t.Message,
            _ => ""
        });

        double trackW = DetailBarTrack.ActualWidth;
        DetailBar.Width = Math.Max(0, trackW * t.Pct / 100.0);

        DCellSize.Text = t.Total > 0 ? Fmt.Human(t.Total) : "未知";
        DCellDone.Text = Fmt.Human(t.Done);
        DCellSpeed.Text = t.SpeedBps > 1 ? Fmt.Speed(t.SpeedBps) : "—";
        DCellEta.Text = t.Total > 0 && t.SpeedBps > 1 ? Fmt.Hms((t.Total - t.Done) / t.SpeedBps) : "—";
        DCellResume.Text = t.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? "—" : "能够（ETag）";
        DCellThreads.Text = App.Settings.AutoConnections
            ? $"{TurboSources.MaxConnections} 条"
            : $"{App.Settings.Connections} 条";

        RefreshDetailThreads(t);
    }

    private void RefreshDetailThreads(DownloadTask t)
    {
        DetailThreads.Children.Clear();

        var row = new Grid { Margin = new Thickness(14, 11, 14, 11) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });

        row.Children.Add(new TextBlock
        {
            Text = "1", Foreground = SFaint, FontWeight = FontWeights.Bold, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        var track = new Border { Height = 6, CornerRadius = new CornerRadius(6), Background = STrack, VerticalAlignment = VerticalAlignment.Center };
        var g = new Grid();
        double ratio = Math.Clamp(t.Pct / 100.0, 0.0001, 1);
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1 - ratio), GridUnitType.Star) });
        g.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = new LinearGradientBrush(Col("#3a4a6a"), Col("#1f2d45"), 0) });
        track.Child = g;
        Grid.SetColumn(track, 1);
        row.Children.Add(track);

        var state = new TextBlock
        {
            Text = $"{(t.Total > 0 ? Fmt.Human(t.Total) : "未知")} · {(t.Status == TaskStatus.Completed ? "已完成" : t.Status == TaskStatus.Downloading ? "接收中" : "等待中")}",
            Foreground = SFaint, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 0, 0)
        };
        Grid.SetColumn(state, 2);
        row.Children.Add(state);

        var spd = new TextBlock
        {
            Text = t.SpeedBps > 1 ? Fmt.Speed(t.SpeedBps) : "—",
            Foreground = SFaint, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(spd, 3);
        row.Children.Add(spd);

        DetailThreads.Children.Add(row);
    }

    // ==================================================================
    // 模型库：扫描 / 筛选 / 卡片 / 检查器
    // ==================================================================
    private async Task ScanModelsAsync()
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(App.Settings.ModelsDir)) roots.Add(App.Settings.ModelsDir);
        foreach (var d in App.Settings.ModelScanDirs ?? new()) if (!string.IsNullOrWhiteSpace(d)) roots.Add(d);
        roots = roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        ModelScanResult res;
        try { res = await Task.Run(() => ModelScanner.Scan(roots, 5)); }
        catch { res = new ModelScanResult(); }

        _models = res.Hits.Select(ToModelItem).OrderByDescending(m => m.Size).ToList();
        if (_selectedModel == null || !_models.Contains(_selectedModel)) _selectedModel = _models.FirstOrDefault();

        BuildFwChips();
        BuildTypeChips();
        RefreshModelView();
        RefreshSources();
        NavCntModels.Text = _models.Count.ToString();
    }

    private static ModelItem ToModelItem(ModelHit h)
    {
        var (tk, tl) = KindOf(h);
        return new ModelItem
        {
            Name = h.Name, Path = h.Path, Size = h.Size,
            Framework = h.Framework, FwKey = FwKeyOf(h.Framework),
            TypeKey = tk, TypeLabel = tl,
            Quant = QuantOf(h.Name),
            SizeText = Fmt.Human(h.Size)
        };
    }

    private static string FwKeyOf(string fw) => fw switch
    {
        "ComfyUI" => "comfyui",
        "Ollama" => "ollama",
        "LM Studio" => "lmstudio",
        "SD WebUI" => "webui",
        "HF 缓存" => "hf",
        _ => "local"
    };

    private static (string Key, string Label) KindOf(ModelHit h)
    {
        string p = h.Path.Replace('/', '\\').ToLowerInvariant();
        string ext = System.IO.Path.GetExtension(h.Path).ToLowerInvariant();

        if (ext is ".gguf" or ".ggml") return ("llm", "LLM / GGUF");
        if (p.Contains("\\loras\\")) return ("lora", "LoRA");
        if (p.Contains("\\vae\\")) return ("vae", "VAE");
        if (p.Contains("controlnet")) return ("control", "ControlNet");
        if (p.Contains("embedding")) return ("embed", "Embedding");
        if (p.Contains("clip_vision") || p.Contains("\\vision\\")) return ("vision", "视觉");
        if (p.Contains("whisper") || p.Contains("\\audio\\")) return ("audio", "语音");
        if (p.Contains("\\checkpoints\\") || p.Contains("\\stable-diffusion\\")) return ("ckpt", "Checkpoint");

        return h.Kind switch
        {
            "GGUF" => ("llm", "LLM / GGUF"),
            "Checkpoint" => ("ckpt", "Checkpoint"),
            "ONNX" => ("other", "ONNX"),
            _ => ("ckpt", "Checkpoint")
        };
    }

    private static string QuantOf(string name)
    {
        var m = Regex.Match(name, @"(?i)(q\d(?:_[a-z0-9]+)*|fp16|fp32|f16|f32|bf16|int4|int8)");
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : "—";
    }

    private static TypeDef TypeOf(string key) => TypeDefs.TryGetValue(key, out var t) ? t : TypeDefs["other"];

    private Border MakeChip(string text, bool on, Action click)
    {
        var b = new Border
        {
            Height = 30, Padding = new Thickness(11, 0, 11, 0), CornerRadius = new CornerRadius(8),
            BorderBrush = on ? SNavy : SLine, BorderThickness = new Thickness(1),
            Background = on ? SNavy : Brushes.White, Margin = new Thickness(0, 0, 7, 0), Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = on ? Brushes.White : SMuted
            }
        };
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    private void BuildFwChips()
    {
        FwFilters.Children.Clear();
        var counts = _models.GroupBy(m => m.FwKey).ToDictionary(g => g.Key, g => g.Count());

        FwFilters.Children.Add(MakeChip("全部", _fwFilter == "all", () =>
        {
            _fwFilter = "all"; BuildFwChips(); RefreshModelView();
        }));

        foreach (var f in Fws)
        {
            int c = counts.GetValueOrDefault(f.Key);
            if (c == 0) continue;
            string key = f.Key;
            FwFilters.Children.Add(MakeChip($"{f.Label} {c}", _fwFilter == key, () =>
            {
                _fwFilter = key; BuildFwChips(); RefreshModelView();
            }));
        }
    }

    private void BuildTypeChips()
    {
        TypeFilters.Children.Clear();
        var counts = _models.GroupBy(m => m.TypeKey).ToDictionary(g => g.Key, g => g.Count());

        TypeFilters.Children.Add(MakeChip("全部", _typeFilter == "all", () =>
        {
            _typeFilter = "all"; BuildTypeChips(); RefreshModelView();
        }));

        foreach (var kv in TypeDefs)
        {
            if (counts.GetValueOrDefault(kv.Key) == 0) continue;
            string key = kv.Key;
            TypeFilters.Children.Add(MakeChip(kv.Value.Label, _typeFilter == key, () =>
            {
                _typeFilter = key; BuildTypeChips(); RefreshModelView();
            }));
        }
    }

    private void ModelQuery_TextChanged(object sender, TextChangedEventArgs e)
    {
        _query = (ModelQuery.Text ?? "").Trim().ToLowerInvariant();
        ModelQueryHint.Visibility = string.IsNullOrEmpty(ModelQuery.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_ready) RefreshModelView();
    }

    private void RefreshModelView()
    {
        var list = _models.Where(m =>
            (_fwFilter == "all" || m.FwKey == _fwFilter) &&
            (_typeFilter == "all" || m.TypeKey == _typeFilter) &&
            (string.IsNullOrEmpty(_query) ||
             (m.Name + " " + m.Framework + " " + m.TypeLabel + " " + m.Quant + " " + m.Path)
                 .ToLowerInvariant().Contains(_query))).ToList();

        ModelGrid.Children.Clear();
        foreach (var m in list) ModelGrid.Children.Add(BuildModelCard(m));
        ModelEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BuildInspector();
    }

    private Border BuildModelCard(ModelItem m)
    {
        var td = TypeOf(m.TypeKey);
        bool sel = ReferenceEquals(m, _selectedModel);

        var th = new Border
        {
            Height = 82, CornerRadius = new CornerRadius(13, 13, 0, 0),
            Background = new LinearGradientBrush(Col(td.Bg1), Col(td.Bg2), 45)
        };
        var g = new Grid();
        g.Children.Add(new VectorIcon
        {
            Kind = td.Icon, Width = 24, Height = 24, Foreground = SB(td.Fg),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.65
        });
        g.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x1f, 0x2d, 0x45)),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 6, 2),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 8, 8),
            Child = new TextBlock { Text = m.Framework, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
        });
        th.Child = g;

        var bd = new StackPanel { Margin = new Thickness(11, 10, 11, 12) };
        bd.Children.Add(new TextBlock
        {
            Text = m.Name, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = SInk,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = m.Name
        });
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        meta.Children.Add(MakePill(m.TypeLabel, td.Fg, td.Bg1));
        meta.Children.Add(new TextBlock { Text = m.SizeText, FontSize = 10.5, Foreground = SFaint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) });
        meta.Children.Add(new TextBlock { Text = m.Quant, FontSize = 10.5, Foreground = SFaint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) });
        bd.Children.Add(meta);

        var card = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(14),
            BorderBrush = sel ? SNavy : SLine, BorderThickness = new Thickness(sel ? 2 : 1),
            Margin = new Thickness(6), Cursor = Cursors.Hand, ClipToBounds = true,
            Child = new StackPanel { Children = { th, bd } }
        };
        card.MouseLeftButtonUp += (_, _) => { _selectedModel = m; RefreshModelView(); };
        return card;
    }

    private static Border MakePill(string text, string fg, string bg, double marginLeft = 0)
    {
        return new Border
        {
            Background = SB(bg), CornerRadius = new CornerRadius(7), Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(marginLeft, 0, 0, 0),
            Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = SB(fg) }
        };
    }

    private void BuildInspector()
    {
        Inspector.Children.Clear();
        if (_selectedModel == null)
        {
            Inspector.Children.Add(new TextBlock { Text = "选择一个模型", Foreground = SFaint, FontSize = 13, Margin = new Thickness(2, 8, 0, 0) });
            return;
        }

        var m = _selectedModel;
        var td = TypeOf(m.TypeKey);

        Inspector.Children.Add(new TextBlock { Text = "当前选中", FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = SMuted });

        var big = new Border
        {
            Height = 100, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 10, 0, 0),
            Background = new LinearGradientBrush(Col(td.Bg1), Col(td.Bg2), 45),
            Child = new VectorIcon
            {
                Kind = td.Icon, Width = 30, Height = 30, Foreground = SB(td.Fg),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.65
            }
        };
        Inspector.Children.Add(big);

        Inspector.Children.Add(new TextBlock
        {
            Text = m.Name, FontWeight = FontWeights.Bold, FontSize = 14, Foreground = SInk,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = m.Name, Margin = new Thickness(0, 12, 0, 0)
        });

        var pills = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        pills.Children.Add(MakePill(m.TypeLabel, td.Fg, td.Bg1));
        pills.Children.Add(MakePill(m.Framework, "#5c6878", "#f2eee6", 5));
        pills.Children.Add(MakePill(m.Quant, "#5c6878", "#f2eee6", 5));
        Inspector.Children.Add(pills);

        var kv = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        kv.Children.Add(KvLine("大小", m.SizeText));
        kv.Children.Add(KvLine("量化", m.Quant));
        kv.Children.Add(KvLine("路径", m.Path, true));
        Inspector.Children.Add(kv);

        var acts = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var btnOpen = MakeBtn("打开目录", "folder", null);
        btnOpen.Margin = new Thickness(0, 0, 6, 6);
        btnOpen.Click += (_, _) => ModelOpenFolder(m);
        acts.Children.Add(btnOpen);

        var btnCopy = MakeBtn("复制", "copy", null);
        btnCopy.Margin = new Thickness(0, 0, 6, 6);
        btnCopy.Click += (_, _) => ModelCopyPath(m);
        acts.Children.Add(btnCopy);

        var btnMove = MakeBtn("迁移", "move", null);
        btnMove.Margin = new Thickness(0, 0, 6, 6);
        btnMove.Click += (_, _) => Toast("迁移：请选择目标目录（开发中）");
        acts.Children.Add(btnMove);

        var btnDel = MakeBtn("删除", "x", "BtnDangerSm");
        btnDel.Margin = new Thickness(0, 0, 6, 6);
        btnDel.Click += (_, _) => ModelDelete(m);
        acts.Children.Add(btnDel);

        Inspector.Children.Add(acts);
    }

    private Button MakeBtn(string text, string icon, string? styleKey)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new VectorIcon { Kind = icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = sp };
        if (styleKey != null) b.Style = (Style)FindResource(styleKey);
        else b.Style = (Style)FindResource("BtnSm");
        return b;
    }

    private static Border KvLine(string k, string v, bool wrap = false)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        g.Children.Add(new TextBlock { Text = k, Foreground = SFaint, FontSize = 12, VerticalAlignment = VerticalAlignment.Top });

        var vt = new TextBlock
        {
            Text = v, Foreground = SInk, FontSize = 12, FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Right, ToolTip = v,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 0, 0, 0)
        };
        Grid.SetColumn(vt, 1);
        g.Children.Add(vt);

        return new Border
        {
            BorderBrush = SLine2, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 7, 0, 7), Child = g
        };
    }

    private void ModelOpenFolder(ModelItem m)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{m.Path}\"") { UseShellExecute = true });
        }
        catch { Toast("打开目录失败"); }
    }

    private void ModelCopyPath(ModelItem m)
    {
        try { Clipboard.SetText(m.Path); Toast("已复制路径"); }
        catch { Toast("复制失败"); }
    }

    private void ModelDelete(ModelItem m)
    {
        var r = MessageBox.Show(
            $"确定要删除这个模型吗？\n\n{m.Name}\n{m.SizeText}\n\n（将移入回收站）",
            "删除模型", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (r != MessageBoxResult.OK) return;
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                m.Path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Toast("已移入回收站");
            _ = ScanModelsAsync();
        }
        catch (Exception ex) { Toast("删除失败：" + ex.Message); }
    }

    // ==================================================================
    // 模型来源页
    // ==================================================================
    private void RefreshSources()
    {
        SourcesList.Children.Clear();

        foreach (var f in Fws)
        {
            var g = _models.Where(m => m.FwKey == f.Key).ToList();
            if (g.Count == 0) continue;
            string dir = MatchRoot(g[0].Path) ?? System.IO.Path.GetDirectoryName(g[0].Path) ?? "";
            SourcesList.Children.Add(BuildSourceRow(f, dir, g.Count, g.Sum(x => x.Size), true));
        }

        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(App.Settings.ModelsDir)) roots.Add(App.Settings.ModelsDir);
        foreach (var d in App.Settings.ModelScanDirs ?? new()) if (!string.IsNullOrWhiteSpace(d)) roots.Add(d);

        foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (_models.Any(m => m.Path.StartsWith(r, StringComparison.OrdinalIgnoreCase))) continue;
            SourcesList.Children.Add(BuildSourceRow(
                new FwDef { Key = "local", Label = "本地文件夹", Icon = "folder", Fg = "#1f2d45", Bg = "#eef2f8" },
                r, 0, 0, false));
        }
    }

    private static string? MatchRoot(string path)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(App.Settings.ModelsDir)) roots.Add(App.Settings.ModelsDir);
        foreach (var d in App.Settings.ModelScanDirs ?? new()) if (!string.IsNullOrWhiteSpace(d)) roots.Add(d);
        return roots.Where(r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Length).FirstOrDefault();
    }

    private Border BuildSourceRow(FwDef f, string dir, int count, long bytes, bool ok)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = SB(f.Bg),
            Margin = new Thickness(0, 0, 13, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new VectorIcon
            {
                Kind = f.Icon, Width = 20, Height = 20, Foreground = SB(f.Fg),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        g.Children.Add(tile);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock { Text = f.Label, FontWeight = FontWeights.Bold, FontSize = 13.5, Foreground = SInk });
        string sub = count > 0 ? $"{dir} · {count} 个 · {Fmt.Human(bytes)}" : $"{dir} · 未发现模型";
        info.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Foreground = SFaint, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = sub });
        Grid.SetColumn(info, 1);
        g.Children.Add(info);

        var st = new Border
        {
            Background = ok ? SGreenSoft : SAmberSoft, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 3, 7, 3), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            Child = new TextBlock
            {
                Text = ok ? "已连接" : "未发现",
                Foreground = ok ? SGreen : SAmber, FontSize = 10.5, FontWeight = FontWeights.Bold
            }
        };
        Grid.SetColumn(st, 2);
        g.Children.Add(st);

        var btn = new Button { Content = "扫描", Style = (Style)FindResource("BtnSm") };
        btn.Click += async (_, _) => { await ScanModelsAsync(); Toast("已重新扫描"); };
        Grid.SetColumn(btn, 3);
        g.Children.Add(btn);

        return new Border
        {
            Background = Brushes.White, BorderBrush = SLine, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13), Padding = new Thickness(17, 14, 14, 14),
            Margin = new Thickness(7, 6, 7, 6), Child = g
        };
    }

    // ==================================================================
    // 新建下载
    // ==================================================================
    private void TopNew_Click(object sender, RoutedEventArgs e) => OpenNewDialog();

    private void HomeDownload_Click(object sender, RoutedEventArgs e) => OpenNewDialog(HomeUrlBox.Text.Trim());

    private void OpenNewDialog(string? initialUrl = null)
    {
        var dlg = new NewDownloadDialog(initialUrl ?? "") { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var task = CreateTaskFromUrl(dlg.ResultUrl, dlg.ResultDir);
        if (dlg.ResultConnections > 0) _taskConns[task.Id] = dlg.ResultConnections;

        _tasks.Insert(0, task);
        try { TaskStore.Save(_tasks); } catch { }
        RefreshTaskLists();
        ShowPage("downloading");
        Toast("已开始下载：" + task.FileName);
        _queue.Enqueue(task);
        PumpQueue();
    }

    private void HomeUrlBox_TextChanged(object sender, TextChangedEventArgs e) =>
        HomeUrlHint.Visibility = string.IsNullOrEmpty(HomeUrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void HomeUrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) HomeDownload_Click(sender, e);
    }

    private static bool IsModelFile(string fileName)
    {
        string ext = System.IO.Path.GetExtension(fileName).ToLowerInvariant();
        return ext is ".safetensors" or ".ckpt" or ".pt" or ".pth" or ".gguf" or ".ggml" or ".onnx" or ".bin" or ".sft";
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = System.IO.Path.GetDirectoryName(path)!;
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        string ext = System.IO.Path.GetExtension(path);
        for (int i = 1; i < 1000; i++)
        {
            var p = System.IO.Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p)) return p;
        }
        return path;
    }

    private DownloadTask CreateTaskFromUrl(string url, string? dirOverride = null)
    {
        bool magnet = url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        string fileName = "", host = "";

        if (magnet)
        {
            var m = Regex.Match(url, @"[?&]dn=([^&]+)");
            fileName = m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : "磁力任务";
            host = "BitTorrent";
        }
        else
        {
            try
            {
                var info = ComfyNet.Parse(url);
                fileName = info.FileName;
                host = info.Host;
            }
            catch { }
            if (string.IsNullOrWhiteSpace(fileName))
            {
                try { fileName = System.IO.Path.GetFileName(new Uri(url).AbsolutePath); } catch { }
                try { host = new Uri(url).Host; } catch { }
            }
            if (!string.IsNullOrWhiteSpace(fileName)) fileName = Uri.UnescapeDataString(fileName);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "download.bin";
        }

        // 文件名里不能有非法字符
        foreach (var ch in System.IO.Path.GetInvalidFileNameChars()) fileName = fileName.Replace(ch, '_');

        string dir = !string.IsNullOrWhiteSpace(dirOverride)
            ? dirOverride!
            : (IsModelFile(fileName) ? App.Settings.ModelsDir : App.Settings.DownloadDir);
        try { Directory.CreateDirectory(dir); } catch { }
        string dest = UniquePath(System.IO.Path.Combine(dir, fileName));

        return new DownloadTask
        {
            Url = url,
            Host = host,
            FileName = System.IO.Path.GetFileName(dest),
            Folder = dir,
            DestPath = dest
        };
    }

    // ==================================================================
    // 下载执行
    // ==================================================================
    private void PumpQueue()
    {
        int max = Math.Max(1, App.Settings.MaxConcurrent);
        while (_running < max && _queue.Count > 0)
        {
            var t = _queue.Dequeue();
            _running++;
            _ = RunTaskAsync(t);
        }
    }

    private void Log(string s) => Debug.WriteLine("[MDV] " + s);

    private async Task RunTaskAsync(DownloadTask task)
    {
        var cts = new CancellationTokenSource();
        _cts[task.Id] = cts;
        var ct = cts.Token;

        try
        {
            await EnsureEngineAsync();
            task.Status = TaskStatus.Connecting;

            var url = task.Url;
            long total = task.SizeHint;

            if (total <= 0 && !url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var (t, _, _) = await ComfyNet.HeadAsync(url, ct);
                    if (t > 0) { total = t; task.Total = t; task.SizeHint = t; }
                }
                catch { /* HEAD 失败就按未知大小下 */ }
            }

            try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(task.DestPath)!); } catch { }

            if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
                url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            {
                var ok = await Aria2.DownloadTorrentAsync(task, url, System.IO.Path.GetDirectoryName(task.DestPath)!, Log, ct);
                if (ok)
                {
                    task.Status = TaskStatus.Completed;
                    if (task.Total > 0) task.Done = task.Total;
                }
                else
                {
                    task.Status = TaskStatus.Failed;
                    task.Message = "种子下载失败";
                }
            }
            else
            {
                int conns = _taskConns.TryGetValue(task.Id, out var custom) && custom > 0
                    ? custom
                    : (App.Settings.AutoConnections ? 16 : App.Settings.Connections);
                var ok = await Aria2.DownloadAsync(task, url, total, conns, Log, ct);
                if (ok)
                {
                    task.Status = TaskStatus.Completed;
                    if (task.Total > 0) task.Done = task.Total;
                }
                else
                {
                    task.Status = TaskStatus.Failed;
                    task.Message = "下载失败";
                }
            }
        }
        catch (OperationCanceledException)
        {
            task.Status = TaskStatus.Canceled;
            task.Message = "已取消";
        }
        catch (Exception ex)
        {
            task.Status = TaskStatus.Failed;
            task.Message = ex.Message;
        }
        finally
        {
            task.SpeedBps = 0;
            _cts.Remove(task.Id);
            try { TaskStore.Save(_tasks); } catch { }
            _running--;
            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshTaskLists();
                if (_cur == "detail") RefreshDetail();
                PumpQueue();
            }));
        }
    }

    // ==================================================================
    // 资源嗅探
    // ==================================================================
    private void SniffUrlBox_TextChanged(object sender, TextChangedEventArgs e) =>
        SniffUrlHint.Visibility = string.IsNullOrEmpty(SniffUrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void Sniff_Click(object sender, RoutedEventArgs e) => _ = SniffAsync();

    private async Task SniffAsync()
    {
        var url = SniffUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url)) { Toast("请先粘贴页面地址"); return; }

        SniffResults.Children.Clear();
        Toast("正在嗅探…");

        try
        {
            var info = await MediaEngine.ResolveAsync(url, "best", _ => { }, CancellationToken.None);
            if (info == null || string.IsNullOrWhiteSpace(info.VideoUrl))
            {
                Toast("未嗅探到可下载的媒体资源");
                return;
            }
            AddSniffRow(info, url);
            Toast("嗅探完成");
        }
        catch (Exception ex)
        {
            Toast("嗅探失败：" + ex.Message);
        }
    }

    private void AddSniffRow(MediaInfo info, string pageUrl)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        g.Children.Add(new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(11), Background = SNavySoft,
            Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new VectorIcon { Kind = "image", Width = 20, Height = 20, Foreground = SNavy, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });

        var infoPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        infoPanel.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(info.Title) ? info.VideoUrl : info.Title, FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = SInk, TextTrimming = TextTrimming.CharacterEllipsis });
        string sub = $"视频 · {(info.IsHls ? "HLS" : info.Ext.ToUpperInvariant())}";
        if (info.Duration > 0) sub += " · " + Fmt.Hms(info.Duration);
        infoPanel.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = SFaint, Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetColumn(infoPanel, 1);
        g.Children.Add(infoPanel);

        var btn = new Button { Content = "下载", Style = (Style)FindResource("BtnSm"), VerticalAlignment = VerticalAlignment.Center };
        btn.Click += (_, _) => OpenNewDialog(info.VideoUrl);
        Grid.SetColumn(btn, 2);
        g.Children.Add(btn);

        var row = new Border
        {
            Background = Brushes.White, BorderBrush = SLine, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(7, 6, 7, 6), Child = g
        };
        SniffResults.Children.Add(row);
    }

    // ==================================================================
    // 更新
    // ==================================================================
    private void UpdateVersionUi()
    {
        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        string ver = v?.ToString(3) ?? "0.0.0";
        UpdateVersionText.Text = $"v{ver} · 稳定版";
    }

    private async void UpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        Toast("正在检查更新…");
        try
        {
            var info = await UpdateService.CheckAsync(CancellationToken.None);
            if (info == null)
            {
                Toast(string.IsNullOrWhiteSpace(UpdateService.LastError) ? "已是最新版本" : UpdateService.LastError!);
                return;
            }
            UpdateVersionText.Text = $"v{UpdateService.CurrentText} → v{info.Version}";
            Toast($"发现新版本 v{info.Version}");
        }
        catch (Exception ex)
        {
            Toast("检查更新失败：" + ex.Message);
        }
    }

    private void Rollback_Click(object sender, RoutedEventArgs e) => Toast("当前没有可回滚的版本");

    // ==================================================================
    // 设置
    // ==================================================================
    private void LoadSettingsToUi()
    {
        var s = App.Settings;
        SetModelsDir.Text = s.ModelsDir;
        SetDownloadDir.Text = s.DownloadDir;
        SetScanOnStart.IsChecked = s.ScanOnStart;
        SetAutoVerify.IsChecked = s.AutoVerify;
        SetClipboard.IsChecked = s.ClipboardWatch;
        SetTray.IsChecked = s.TrayResident;
        SetAutoUpdate.IsChecked = s.AutoCheckUpdate;
    }

    private void Setting_Switch(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var s = App.Settings;
        s.ScanOnStart = SetScanOnStart.IsChecked == true;
        s.AutoVerify = SetAutoVerify.IsChecked == true;
        s.ClipboardWatch = SetClipboard.IsChecked == true;
        s.TrayResident = SetTray.IsChecked == true;
        s.AutoCheckUpdate = SetAutoUpdate.IsChecked == true;
        s.Save();
        Toast("设置已保存");
    }

    // ==================================================================
    // 其它入口
    // ==================================================================
    private void OpenDownloadDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = App.Settings.DownloadDir;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch { Toast("打开目录失败"); }
    }

    private void OpenClassic_Click(object sender, RoutedEventArgs e)
    {
        try { new MainWindow().Show(); }
        catch (Exception ex) { Toast("无法打开经典界面：" + ex.Message); }
    }
}
