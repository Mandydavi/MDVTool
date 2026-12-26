using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MDVTool;

/// <summary>
/// Fluent「添加下载任务」对话框：
/// 识别协议/站点/文件名、异步探测大小、模型仓库文件清单、分类与保存位置、高级参数折叠。
/// </summary>
public partial class AddDownloadDialog : Window
{
    public string ResultUrl { get; private set; } = "";
    /// <summary>仓库多选时的批量结果（非空时优先于 ResultUrl）</summary>
    public List<string> ResultUrls { get; } = new();
    public string? ResultDir { get; private set; }
    /// <summary>0 = 自动；否则为指定线程数</summary>
    public int ResultConnections { get; private set; }

    private UrlInfo? _info;
    private readonly List<RepoFile> _pickedRepoFiles = new();
    private string _fileName = "";
    private bool _customDir;
    private int _seq;

    public AddDownloadDialog(string initialUrl = "")
    {
        InitializeComponent();
        DirBox.Text = App.Settings.DownloadDir;

        if (!string.IsNullOrWhiteSpace(initialUrl)) UrlBox.Text = initialUrl.Trim();

        Loaded += (_, _) =>
        {
            UrlBox.Focus();
            UrlBox.CaretIndex = UrlBox.Text.Length;
        };
    }

    private void Header_Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) { try { DragMove(); } catch { } }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
        else if (e.Key == Key.Enter) { Start_Click(sender, e); e.Handled = true; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = Directory.Exists(DirBox.Text) ? DirBox.Text : App.Settings.DownloadDir,
            Description = "选择保存位置"
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            DirBox.Text = dlg.SelectedPath;
            _customDir = true;
        }
    }

    // ==================================================================
    // 识别
    // ==================================================================
    private async void UrlBox_TextChanged(object sender, TextChangedEventArgs e) => await DetectAsync();

    private void UrlBox_FocusChanged(object sender, RoutedEventArgs e) => UpdateUrlHint();

    private void UpdateUrlHint() =>
        UrlHint.Visibility = (string.IsNullOrEmpty(UrlBox.Text) && !UrlBox.IsKeyboardFocused)
            ? Visibility.Visible : Visibility.Collapsed;

    private async Task DetectAsync()
    {
        int seq = ++_seq;
        var raw = (UrlBox.Text ?? "").Trim();
        UpdateUrlHint();

        if (raw.Length == 0)
        {
            _info = null; _fileName = ""; _pickedRepoFiles.Clear();
            ProtoText.Text = "未识别";
            DetectLine.Text = "";
            NameText.Text = "—"; SizeText.Text = "—"; TypeText.Text = "—";
            RepoPanel.Visibility = Visibility.Collapsed;
            if (!_customDir && CatCombo.SelectedIndex == 0) DirBox.Text = App.Settings.DownloadDir;
            return;
        }

        bool magnet = raw.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        string url = raw;
        if (!magnet && !Regex.IsMatch(url, "^[a-zA-Z][a-zA-Z0-9+.-]*://")) url = "https://" + url;

        if (magnet)
        {
            var m = Regex.Match(raw, @"[?&]dn=([^&]+)");
            string name = m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : "磁力任务";
            _info = null; _fileName = name; _pickedRepoFiles.Clear();
            ProtoText.Text = "磁力";
            DetectLine.Text = "BitTorrent 磁力任务";
            NameText.Text = name;
            SizeText.Text = "未知（由种子决定）";
            TypeText.Text = "种子任务";
            RepoPanel.Visibility = Visibility.Collapsed;
            if (!_customDir && CatCombo.SelectedIndex == 0) DirBox.Text = App.Settings.DownloadDir;
            return;
        }

        UrlInfo info;
        try { info = ComfyNet.Parse(url); }
        catch (Exception ex)
        {
            ProtoText.Text = "无效";
            DetectLine.Text = "链接无效：" + ex.Message;
            return;
        }

        _info = info;
        _pickedRepoFiles.Clear();

        string proto = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "HTTPS"
            : url.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ? "FTP" : "HTTP";
        ProtoText.Text = proto + " 已识别";

        // 仓库地址：展示可选文件清单，而不是把整个仓库当成单个文件
        if (info.Kind == UrlKind.Repo)
        {
            _fileName = "";
            NameText.Text = "仓库地址";
            SizeText.Text = "—";
            TypeText.Text = "仓库";
            DetectLine.Text = $"{info.FullName} · 正在读取文件清单…";
            RepoPanel.Visibility = Visibility.Visible;
            RepoList.ItemsSource = null;
            RepoHint.Text = "正在读取仓库文件清单…";
            try
            {
                var files = await ComfyNet.ListRepoAsync(info, CancellationToken.None);
                if (seq != _seq) return;
                RepoList.ItemsSource = files;
                RepoHint.Text = $"{files.Count} 个文件，请选择要下载的文件（Ctrl / Shift 多选，或点右上角「全选模型文件」）";
                if (files.Count > 0) RepoList.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                if (seq != _seq) return;
                RepoHint.Text = "读取清单失败：" + ex.Message;
            }
            return;
        }

        RepoPanel.Visibility = Visibility.Collapsed;
        _fileName = string.IsNullOrWhiteSpace(info.FileName) ? "download.bin" : info.FileName;

        var (label, dir) = Classify(_fileName);
        TypeText.Text = label;
        NameText.Text = _fileName;
        DetectLine.Text = string.IsNullOrWhiteSpace(info.Host) ? _fileName : $"{info.Host} · {_fileName}";
        SizeText.Text = "探测中…";
        if (!_customDir && CatCombo.SelectedIndex == 0) DirBox.Text = dir;

        try
        {
            var (total, _, _) = await ComfyNet.HeadAsync(url, CancellationToken.None);
            if (seq != _seq) return;
            SizeText.Text = total > 0 ? Fmt.Human(total) : "未知";
        }
        catch
        {
            if (seq == _seq) SizeText.Text = "未知";
        }
    }

    private void RepoList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_info == null) return;
        _pickedRepoFiles.Clear();
        foreach (var item in RepoList.SelectedItems)
            if (item is RepoFile f) _pickedRepoFiles.Add(f);

        if (_pickedRepoFiles.Count == 0)
        {
            _fileName = "";
            NameText.Text = "—"; SizeText.Text = "—"; TypeText.Text = "—";
            RepoHint.Text = $"{RepoList.Items.Count} 个文件，请选择要下载的文件（Ctrl / Shift 多选，或点右上角「全选模型文件」）";
            return;
        }

        if (_pickedRepoFiles.Count == 1)
        {
            var f = _pickedRepoFiles[0];
            _fileName = f.Name;
            NameText.Text = f.Name;
            SizeText.Text = f.SizeText;
            var (label, dir) = Classify(f.Name);
            TypeText.Text = label;
            DetectLine.Text = $"{_info.FullName} · {f.DirText}";
            if (!_customDir && CatCombo.SelectedIndex == 0) DirBox.Text = dir;
            RepoHint.Text = $"已选 1 个 / 共 {RepoList.Items.Count} 个文件";
            return;
        }

        // 多选：批量下载
        _fileName = "";
        long total = _pickedRepoFiles.Sum(f => f.Size);
        bool allModels = _pickedRepoFiles.All(f => AppHost.IsModelFile(f.Name));
        NameText.Text = $"已选 {_pickedRepoFiles.Count} 个文件";
        SizeText.Text = Fmt.Human(total);
        TypeText.Text = allModels ? "AI 模型（批量）" : "批量下载";
        DetectLine.Text = $"{_info.FullName} · 批量下载 {_pickedRepoFiles.Count} 个文件";
        if (!_customDir && CatCombo.SelectedIndex == 0)
            DirBox.Text = allModels ? App.Settings.ModelsDir : App.Settings.DownloadDir;
        RepoHint.Text = $"已选 {_pickedRepoFiles.Count} 个 / 共 {RepoList.Items.Count} 个文件 · 合计 {Fmt.Human(total)}";
    }

    private void SelectModels_Click(object sender, RoutedEventArgs e)
    {
        if (RepoList.ItemsSource is not IEnumerable<RepoFile> files) return;
        RepoList.UnselectAll();
        int n = 0;
        foreach (var f in files)
        {
            if (!AppHost.IsModelFile(f.Name)) continue;
            RepoList.SelectedItems.Add(f);
            n++;
        }
        if (n == 0) RepoHint.Text = "仓库里没有识别到模型文件（.safetensors / .gguf / .ckpt 等）";
    }

    // ==================================================================
    // 分类 / 保存位置
    // ==================================================================
    private static (string Label, string Dir) Classify(string fileName)
    {
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        string models = App.Settings.ModelsDir;
        string dl = App.Settings.DownloadDir;

        return ext switch
        {
            ".safetensors" or ".ckpt" or ".pt" or ".pth" or ".gguf" or ".ggml" or ".onnx" or ".bin" or ".sft" => ("AI 模型", models),
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => ("压缩包", Path.Combine(dl, "压缩包")),
            ".exe" or ".msi" => ("程序 / 安装包", Path.Combine(dl, "程序")),
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" => ("视频", Path.Combine(dl, "视频")),
            ".mp3" or ".flac" or ".wav" or ".m4a" or ".aac" => ("音频", Path.Combine(dl, "音频")),
            ".pdf" or ".doc" or ".docx" or ".txt" or ".md" or ".xlsx" or ".pptx" => ("文档", Path.Combine(dl, "文档")),
            _ => ("文件", dl)
        };
    }

    private static string DirForCategory(int index, string fileName)
    {
        string models = App.Settings.ModelsDir;
        string dl = App.Settings.DownloadDir;
        return index switch
        {
            1 => models,
            2 => Path.Combine(dl, "压缩包"),
            3 => Path.Combine(dl, "程序"),
            4 => Path.Combine(dl, "视频"),
            5 => Path.Combine(dl, "音频"),
            6 => Path.Combine(dl, "文档"),
            7 => dl,
            _ => Classify(fileName).Dir
        };
    }

    private void CatCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _customDir = false;
        if (string.IsNullOrEmpty(_fileName)) return;

        DirBox.Text = DirForCategory(CatCombo.SelectedIndex, _fileName);

        if (CatCombo.SelectedIndex == 0) TypeText.Text = Classify(_fileName).Label;
        else TypeText.Text = (CatCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "—";
    }

    // ==================================================================
    // 开始
    // ==================================================================
    private void Start_Click(object sender, RoutedEventArgs e)
    {
        var raw = (UrlBox.Text ?? "").Trim();
        if (raw.Length == 0) { UrlBox.Focus(); return; }

        bool magnet = raw.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        string url = raw;
        if (!magnet && !Regex.IsMatch(url, "^[a-zA-Z][a-zA-Z0-9+.-]*://")) url = "https://" + url;

        ResultUrls.Clear();
        if (_info != null && _info.Kind == UrlKind.Repo)
        {
            if (_pickedRepoFiles.Count == 0)
            {
                DetectLine.Text = "请先在文件清单里选择要下载的文件";
                return;
            }
            if (_pickedRepoFiles.Count == 1)
            {
                url = ComfyNet.FileUrlFor(_info, _pickedRepoFiles[0].Path);
            }
            else
            {
                foreach (var f in _pickedRepoFiles)
                    ResultUrls.Add(ComfyNet.FileUrlFor(_info, f.Path));
                ResultDir = string.IsNullOrWhiteSpace(DirBox.Text) ? null : DirBox.Text.Trim();
                ResultConnections = ConnCombo.SelectedIndex switch
                {
                    1 => 4, 2 => 8, 3 => 16, 4 => 32, 5 => 64, _ => 0
                };
                DialogResult = true;
                return;
            }
        }

        ResultUrl = url;
        ResultDir = string.IsNullOrWhiteSpace(DirBox.Text) ? null : DirBox.Text.Trim();
        ResultConnections = ConnCombo.SelectedIndex switch
        {
            1 => 4, 2 => 8, 3 => 16, 4 => 32, 5 => 64, _ => 0
        };
        DialogResult = true;
    }
}
