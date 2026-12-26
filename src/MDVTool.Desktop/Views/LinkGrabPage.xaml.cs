using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace MDVTool;

public partial class LinkGrabPage : UserControl
{
    private readonly List<GrabLink> _all = new();
    private string _filter = "downloadable";

    public LinkGrabPage()
    {
        InitializeComponent();
        BuildFilters();
        ResultList.SelectionChanged += (_, _) => UpdateCount();
        Loaded += (_, _) => UpdateCount();
    }

    private void BuildFilters()
    {
        FilterPanel.Children.Clear();
        foreach (var (key, label) in LinkGrabber.Filters)
        {
            var rb = new RadioButton
            {
                Content = label,
                Tag = key,
                GroupName = "grabFilter",
                Style = (Style)FindResource("FlChip"),
                IsChecked = key == _filter
            };
            rb.Checked += (_, _) =>
            {
                _filter = key;
                ApplyFilter(selectAll: true);
            };
            FilterPanel.Children.Add(rb);
        }
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e) =>
        // 用 Hidden 而不是 Collapsed：保留占位高度，输入时下方按钮不会跳位
        InputHint.Visibility = string.IsNullOrEmpty(InputBox.Text) ? Visibility.Visible : Visibility.Hidden;

    // ==================================================================
    // 抓取
    // ==================================================================
    private void PasteClipboard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = Clipboard.GetText() ?? "";
            if (string.IsNullOrWhiteSpace(text)) { AppHost.I.Toast("剪贴板里没有文本"); return; }
            InputBox.Text = text.Trim();
            GrabText_Click(sender, e);
        }
        catch { AppHost.I.Toast("读取剪贴板失败"); }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        InputBox.Text = "";
        _all.Clear();
        ResultList.ItemsSource = null;
        ResultEmpty.Visibility = Visibility.Visible;
        GrabStatus.Text = "";
        UpdateCount();
    }

    private void GrabText_Click(object sender, RoutedEventArgs e)
    {
        var text = InputBox.Text ?? "";
        var links = LinkGrabber.FromText(text);
        if (links.Count == 0)
        {
            GrabStatus.Text = "没有找到链接（支持 http / https / ftp / magnet）";
            return;
        }
        Merge(links);
        GrabStatus.Text = $"从文本中提取到 {links.Count} 条链接";
    }

    private async void GrabPage_Click(object sender, RoutedEventArgs e)
    {
        var raw = (InputBox.Text ?? "").Trim();
        var first = LinkGrabber.FromText(raw).FirstOrDefault();
        var url = first?.Url ?? raw;
        if (string.IsNullOrWhiteSpace(url) || !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            GrabStatus.Text = "请先在第一行粘贴一个网页地址（http/https）";
            return;
        }

        GrabStatus.Text = "正在抓取网页…";
        try
        {
            var html = await LinkGrabber.FetchPageAsync(url, CancellationToken.None);
            var links = LinkGrabber.FromHtml(html, url);
            if (links.Count == 0)
            {
                GrabStatus.Text = "网页里没有发现可提取的链接";
                return;
            }
            Merge(links);
            GrabStatus.Text = $"从网页中提取到 {links.Count} 条链接（页面 {html.Length / 1024} KB）";
        }
        catch (Exception ex)
        {
            GrabStatus.Text = "抓取网页失败：" + ex.Message;
        }
    }

    private void Merge(List<GrabLink> links)
    {
        foreach (var l in links)
            if (!_all.Any(x => string.Equals(x.Url, l.Url, StringComparison.OrdinalIgnoreCase)))
                _all.Add(l);
        ApplyFilter(selectAll: true);
    }

    private void ApplyFilter(bool selectAll)
    {
        var list = LinkGrabber.ApplyFilter(_all, _filter);
        ResultList.ItemsSource = list;
        ResultEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (selectAll && list.Count > 0)
        {
            ResultList.SelectAll();
            // 只默认选中可下载资源，网页链接不自动勾选
            if (_filter == "all")
            {
                foreach (var l in list.Where(x => !x.IsDownloadable).ToList())
                    ResultList.SelectedItems.Remove(l);
            }
        }
        UpdateCount();
    }

    private void UpdateCount()
    {
        int total = _all.Count;
        int shown = ResultList.Items.Count;
        int selected = ResultList.SelectedItems.Count;
        CountText.Text = $"共 {total} 条 · 当前 {shown} 条 · 已选 {selected} 条";
        AddButtonText.Text = selected > 0 ? $"加入下载（{selected}）" : "加入下载";
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        ResultList.SelectAll();
        UpdateCount();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        ResultList.UnselectAll();
        UpdateCount();
    }

    private void AddSelected_Click(object sender, RoutedEventArgs e)
    {
        var picked = ResultList.SelectedItems.OfType<GrabLink>().ToList();
        if (picked.Count == 0)
        {
            AppHost.I.Toast("请先在列表里选择要下载的链接");
            return;
        }

        int added = 0;
        foreach (var l in picked)
        {
            try
            {
                if (AppHost.I.Tasks.Any(t => string.Equals(t.Url, l.Url, StringComparison.OrdinalIgnoreCase) &&
                                             t.Status is TaskStatus.Queued or TaskStatus.Downloading or TaskStatus.Connecting or TaskStatus.Racing or TaskStatus.Verifying or TaskStatus.Completed))
                    continue;
                var task = AppHost.I.CreateTask(l.Url);
                AppHost.I.StartTask(task);
                added++;
            }
            catch (Exception ex)
            {
                AppHost.I.Log($"加入下载失败 {l.Url}：{ex.Message}");
            }
        }

        AppHost.I.Toast(added > 0 ? $"已加入下载 {added} 个任务" : "选中的链接都已在下载列表中");
        if (added > 0 && Window.GetWindow(this) is FluentWindow w) w.NavigateTo("download");
    }
}
