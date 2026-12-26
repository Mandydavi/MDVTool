using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MDVTool;

public partial class SnifferPage : UserControl
{
    private sealed class RecentItem
    {
        public string Title = "", Sub = "", VideoUrl = "";
    }

    private readonly List<RecentItem> _recent = new();
    private MediaInfo? _info;

    public SnifferPage()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshComponents();
    }

    private void RefreshComponents()
    {
        bool ytdlp = !string.IsNullOrEmpty(MediaEngine.FindYtDlp());
        bool ffmpeg = !string.IsNullOrEmpty(MediaEngine.FindFfmpeg());
        CompYtDlp.Text = ytdlp ? "yt-dlp：已就绪" : "yt-dlp：未检测到（视频页解析需要）";
        CompFfmpeg.Text = ffmpeg ? "ffmpeg：已就绪" : "ffmpeg：未检测到（音视频合并需要）";
        try
        {
            CompYtDlp.Foreground = (Brush)FindResource(ytdlp ? "FlSuccess" : "FlWarning");
            CompFfmpeg.Foreground = (Brush)FindResource(ffmpeg ? "FlSuccess" : "FlWarning");
        }
        catch { }
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateUrlHint();

    private void UrlBox_FocusChanged(object sender, RoutedEventArgs e) => UpdateUrlHint();

    private void UpdateUrlHint() =>
        UrlHint.Visibility = (string.IsNullOrEmpty(UrlBox.Text) && !UrlBox.IsKeyboardFocused)
            ? Visibility.Visible : Visibility.Collapsed;

    private void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Parse_Click(sender, e); e.Handled = true; }
    }

    private async void Parse_Click(object sender, RoutedEventArgs e)
    {
        var url = (UrlBox.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(url)) { AppHost.I.Toast("请先粘贴页面地址"); return; }
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url;

        ResultCard.Visibility = Visibility.Collapsed;
        _info = null;
        ParseBtn.IsEnabled = false;
        ShowStatus("正在解析…", "FlText2");

        try
        {
            var info = await MediaEngine.ResolveAsync(url, "best", _ => { }, CancellationToken.None);
            if (info == null || string.IsNullOrWhiteSpace(info.VideoUrl))
            {
                ShowStatus("解析失败：未发现可下载的媒体资源", "FlDanger");
                return;
            }

            ShowInfo(info, url);
            ShowStatus("解析成功，资源已识别", "FlSuccess");
        }
        catch (Exception ex)
        {
            ShowStatus("解析失败：" + ex.Message, "FlDanger");
        }
        finally
        {
            ParseBtn.IsEnabled = true;
        }
    }

    private void ShowInfo(MediaInfo info, string url)
    {
        _info = info;
        ResultTitle.Text = string.IsNullOrWhiteSpace(info.Title) ? url : info.Title;
        ResultSub.Text = url;
        ResultFormat.Text = info.IsHls ? "HLS（.m3u8）" : info.Ext.ToUpperInvariant();
        ResultRes.Text = info.IsHls ? "由分片决定" : "原始";
        ResultDuration.Text = info.Duration > 0 ? Fmt.Hms(info.Duration) : "—";
        ResultAudio.Text = string.IsNullOrWhiteSpace(info.AudioUrl) ? "已合并" : "独立音轨";
        ResultQuality.Text = info.NeedsMerge ? "音视频分离" : "最佳画质";
        ResultCard.Visibility = Visibility.Visible;

        // 最近解析（去重，最多 8 条）
        _recent.RemoveAll(r => string.Equals(r.VideoUrl, info.VideoUrl, StringComparison.OrdinalIgnoreCase));
        _recent.Insert(0, new RecentItem
        {
            Title = string.IsNullOrWhiteSpace(info.Title) ? info.VideoUrl : info.Title,
            Sub = (info.IsHls ? "HLS" : info.Ext.ToUpperInvariant()) + (info.Duration > 0 ? " · " + Fmt.Hms(info.Duration) : ""),
            VideoUrl = info.VideoUrl
        });
        if (_recent.Count > 8) _recent.RemoveRange(8, _recent.Count - 8);
        RefreshRecent();
    }

    private void RefreshRecent()
    {
        RecentList.Children.Clear();
        RecentCount.Text = _recent.Count.ToString();
        RecentEmpty.Visibility = _recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var r in _recent)
        {
            var item = r;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(8),
                Background = (Brush)FindResource("FlAccentSoft"), Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Controls.VectorIcon
                {
                    Kind = "film", Width = 15, Height = 15,
                    Foreground = (Brush)FindResource("FlAccent"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            grid.Children.Add(icon);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = item.Title, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.VideoUrl
            });
            info.Children.Add(new TextBlock
            {
                Text = item.Sub, FontSize = 11, Foreground = (Brush)FindResource("FlText3"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var btn = new Button
            {
                Content = "加入下载", Style = (Style)FindResource("FlBtnSecondary"),
                Height = 28, Padding = new Thickness(10, 0, 10, 0), FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            btn.Click += (_, _) =>
            {
                var host = Window.GetWindow(this) as FluentWindow;
                host?.OpenAddDialog(item.VideoUrl);
            };
            Grid.SetColumn(btn, 2);
            grid.Children.Add(btn);

            RecentList.Children.Add(new Border
            {
                Background = (Brush)FindResource("FlSurface"),
                BorderBrush = (Brush)FindResource("FlBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = grid
            });
        }
    }

    private void ShowStatus(string text, string brushKey)
    {
        StatusText.Text = text;
        try { StatusIcon.Foreground = (Brush)FindResource(brushKey); } catch { }
        StatusBox.Visibility = Visibility.Visible;
    }

    private void AddToQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_info == null) return;
        var host = Window.GetWindow(this) as FluentWindow;
        host?.OpenAddDialog(_info.VideoUrl);
    }
}
