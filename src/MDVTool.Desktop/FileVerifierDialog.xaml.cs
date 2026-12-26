using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MDVTool;

/// <summary>发布安全中心 · 文件验证器：拖入文件 → 校验官方发布清单签名、SHA-256、大小与 Windows 数字签名</summary>
public partial class FileVerifierDialog : Window
{
    private string _file = "";
    private string _manifestSource = ReleaseVerifier.DefaultManifestUrl;
    private bool _manifestIsLocal;
    private ReleaseManifest? _manifest;
    private string? _manifestError;
    private FileVerifyResult? _last;
    private bool _busy;

    public FileVerifierDialog()
    {
        InitializeComponent();
        UpdateManifestText();
    }

    private void Header_Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) { try { DragMove(); } catch { } }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private Brush Res(string key) => (Brush)FindResource(key);

    // ==================================================================
    // 选择文件 / 拖放
    // ==================================================================
    private void SelectFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择需要验证的文件",
            Filter = "发布文件|*.exe;*.zip;*.msi;*.7z;*.rar;*.json|所有文件|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) == true) SetFile(dlg.FileName);
    }

    private void DropCard_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropCard_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            SetFile(files[0]);
    }

    private void SetFile(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { AppHost.I.Toast("文件不存在"); return; }
            _file = fi.FullName;
            FileText.Text = fi.Name;
            FileSub.Text = $"{Fmt.Human(fi.Length)} · {fi.DirectoryName}";
            ResultCard.Visibility = Visibility.Collapsed;
            CopyBtn.IsEnabled = false;
        }
        catch (Exception ex)
        {
            AppHost.I.Toast("读取文件失败：" + ex.Message);
        }
    }

    private void PickManifest_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择本地发布清单（release-manifest.json）",
            Filter = "发布清单|*.json|所有文件|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != true) return;
        _manifestSource = dlg.FileName;
        _manifestIsLocal = true;
        _manifest = null;
        UpdateManifestText();
        ResultCard.Visibility = Visibility.Collapsed;
    }

    private void UpdateManifestText()
    {
        ManifestText.Text = _manifestIsLocal ? "本地清单：" + _manifestSource : "GitHub 最新稳定版 release-manifest.json";
    }

    // ==================================================================
    // 验证
    // ==================================================================
    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (string.IsNullOrWhiteSpace(_file)) { AppHost.I.Toast("请先选择或拖入需要验证的文件"); return; }

        _busy = true;
        VerifyBtn.IsEnabled = false;
        VerdictText.Text = "正在验证…";
        VerdictIcon.Foreground = Res("FlText2");
        VerdictText.Foreground = Res("FlText2");
        VerdictSummary.Text = "正在读取发布清单并计算 SHA-256…";
        VersionBadge.Visibility = Visibility.Collapsed;
        LinesPanel.Children.Clear();
        ResultCard.Visibility = Visibility.Visible;
        CopyBtn.IsEnabled = false;

        try
        {
            if (_manifest == null)
            {
                var (m, err) = await ReleaseVerifier.LoadManifestAsync(_manifestSource, CancellationToken.None);
                _manifest = m;
                _manifestError = err;
            }

            var result = await ReleaseVerifier.VerifyFileAsync(_file, _manifest, _manifestError, CancellationToken.None);
            _last = result;
            Render(result);
            CopyBtn.IsEnabled = true;
        }
        catch (Exception ex)
        {
            VerdictText.Text = "无法验证";
            VerdictSummary.Text = "验证过程出错：" + ex.Message;
        }
        finally
        {
            _busy = false;
            VerifyBtn.IsEnabled = true;
        }
    }

    private void Render(FileVerifyResult r)
    {
        var (title, colorKey, icon) = r.Verdict switch
        {
            FileVerdict.Official => ("官方原版", "FlSuccess", "check-circle"),
            FileVerdict.Modified => ("文件已修改", "FlDanger", "alert-circle"),
            _ => ("无法验证", "FlWarning", "alert-circle")
        };
        VerdictText.Text = title;
        VerdictText.Foreground = Res(colorKey);
        VerdictIcon.Kind = icon;
        VerdictIcon.Foreground = Res(colorKey);
        VerdictSummary.Text = r.Summary;

        if (!string.IsNullOrWhiteSpace(r.ManifestVersion))
        {
            VersionBadgeText.Text = "发布版本 v" + r.ManifestVersion;
            VersionBadge.Visibility = Visibility.Visible;
        }
        else VersionBadge.Visibility = Visibility.Collapsed;

        LinesPanel.Children.Clear();
        foreach (var line in r.Lines)
        {
            var color = line.State switch
            {
                "ok" => Res("FlSuccess"),
                "fail" => Res("FlDanger"),
                "warn" => Res("FlWarning"),
                _ => Res("FlText2")
            };
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new TextBlock
            {
                Text = line.Label, FontSize = 12, Foreground = Res("FlText3"), VerticalAlignment = VerticalAlignment.Top
            });
            var val = new TextBlock
            {
                Text = line.Value, FontSize = 12, Foreground = color, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(val, 1);
            grid.Children.Add(val);
            LinesPanel.Children.Add(grid);
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_last == null) return;
            Clipboard.SetText(_last.ToText());
            AppHost.I.Toast("验证结果已复制到剪贴板");
        }
        catch { }
    }
}
