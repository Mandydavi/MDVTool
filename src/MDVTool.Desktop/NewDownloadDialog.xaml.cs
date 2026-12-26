using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MDVTool;

/// <summary>
/// 「新建下载」独立窗口（暖白 + 墨蓝）。点「开始下载」后由主窗口读取 Result* 创建任务。
/// </summary>
public partial class NewDownloadDialog : Window
{
    public string ResultUrl { get; private set; } = "";
    public string? ResultDir { get; private set; }
    /// <summary>0 = 自动；否则为指定线程数</summary>
    public int ResultConnections { get; private set; }

    private string _fileName = "";
    private bool _customDir;

    public NewDownloadDialog(string initialUrl = "")
    {
        InitializeComponent();
        DirBox.Text = App.Settings.DownloadDir;

        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            UrlBox.Text = initialUrl.Trim();
        }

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

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateDetect();

    private void CatCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _customDir = false;
        DirBox.Text = DirForCategory(CatCombo.SelectedIndex, _fileName);
    }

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

    private void UpdateDetect()
    {
        var raw = (UrlBox.Text ?? "").Trim();

        if (raw.Length == 0)
        {
            _fileName = "";
            ProtoText.Text = "HTTP";
            DetectText.Text = "等待输入链接…";
            ExtText.Text = "FILE";
            NameText.Text = "等待输入链接";
            HostText.Text = "—";
            if (!_customDir && CatCombo.SelectedIndex == 0) DirBox.Text = App.Settings.DownloadDir;
            return;
        }

        bool magnet = raw.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        string url = raw;
        if (!magnet && !Regex.IsMatch(url, "^[a-zA-Z][a-zA-Z0-9+.-]*://")) url = "https://" + url;

        string fileName = "", host = "";
        if (magnet)
        {
            var m = Regex.Match(raw, @"[?&]dn=([^&]+)");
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
                try { fileName = Path.GetFileName(new Uri(url).AbsolutePath); } catch { }
                try { host = new Uri(url).Host; } catch { }
            }
            if (!string.IsNullOrWhiteSpace(fileName)) fileName = Uri.UnescapeDataString(fileName);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "download.bin";
        }

        _fileName = fileName;
        string ext = Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();

        ProtoText.Text = magnet ? "磁力"
            : url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "HTTPS"
            : url.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ? "FTP"
            : "HTTP";
        DetectText.Text = string.IsNullOrWhiteSpace(host) ? fileName : $"{fileName} · {host}";
        ExtText.Text = ext.Length == 0 ? "FILE" : (ext.Length > 4 ? ext.Substring(0, 4) : ext);
        NameText.Text = fileName;
        HostText.Text = string.IsNullOrWhiteSpace(host) ? "—" : host;

        if (!_customDir && CatCombo.SelectedIndex == 0) DirBox.Text = SuggestDir(fileName);
    }

    private static string SuggestDir(string fileName)
    {
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        string models = App.Settings.ModelsDir;
        string dl = App.Settings.DownloadDir;

        return ext switch
        {
            ".safetensors" or ".ckpt" or ".pt" or ".pth" or ".gguf" or ".ggml" or ".onnx" or ".bin" or ".sft" => models,
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => Path.Combine(dl, "压缩包"),
            ".exe" or ".msi" => Path.Combine(dl, "程序"),
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" => Path.Combine(dl, "视频"),
            ".mp3" or ".flac" or ".wav" or ".m4a" or ".aac" => Path.Combine(dl, "音频"),
            ".pdf" or ".doc" or ".docx" or ".txt" or ".md" or ".xlsx" or ".pptx" => Path.Combine(dl, "文档"),
            _ => dl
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
            _ => SuggestDir(fileName)
        };
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        var raw = (UrlBox.Text ?? "").Trim();
        if (raw.Length == 0)
        {
            UrlBox.Focus();
            return;
        }

        bool magnet = raw.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        string url = raw;
        if (!magnet && !Regex.IsMatch(url, "^[a-zA-Z][a-zA-Z0-9+.-]*://")) url = "https://" + url;

        ResultUrl = url;
        ResultDir = string.IsNullOrWhiteSpace(DirBox.Text) ? null : DirBox.Text.Trim();
        ResultConnections = ConnCombo.SelectedIndex switch
        {
            1 => 4, 2 => 8, 3 => 16, 4 => 32, 5 => 64, _ => 0
        };
        DialogResult = true;
    }
}
