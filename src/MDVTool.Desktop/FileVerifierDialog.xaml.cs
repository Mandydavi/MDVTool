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
    private bool _loadingVersions;
    private const string LatestItem = "最新版本（latest）";
    private const string LocalItem = "本地清单文件…";

    public FileVerifierDialog()
    {
        InitializeComponent();
        UpdateManifestText();
        Loaded += async (_, _) => await LoadVersionsAsync();
    }

    private async Task LoadVersionsAsync()
    {
        _loadingVersions = true;
        var tags = await ReleaseVerifier.ListReleaseTagsAsync(CancellationToken.None);
        VersionCombo.Items.Clear();
        VersionCombo.Items.Add(LatestItem);
        foreach (var t in tags) VersionCombo.Items.Add(t);
        VersionCombo.Items.Add(LocalItem);
        VersionCombo.SelectedIndex = 0;
        _loadingVersions = false;
    }

    private void VersionCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingVersions || VersionCombo.SelectedItem is not string item) return;
        if (item == LocalItem)
        {
            PickLocalManifest();
            if (!_manifestIsLocal)
            {
                _loadingVersions = true;
                VersionCombo.SelectedIndex = 0;
                _loadingVersions = false;
            }
            return;
        }
        _manifestIsLocal = false;
        _manifestSource = item == LatestItem
            ? ReleaseVerifier.DefaultManifestUrl
            : ReleaseVerifier.ManifestUrlForTag(item);
        _manifest = null;
        _manifestError = null;
        UpdateManifestText();
        ResultCard.Visibility = Visibility.Collapsed;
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
        PickLocalManifest();
        if (_manifestIsLocal && VersionCombo.Items.Count > 0)
        {
            _loadingVersions = true;
            VersionCombo.SelectedIndex = VersionCombo.Items.Count - 1;
            _loadingVersions = false;
        }
    }

    private void PickLocalManifest()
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
        _manifestError = null;
        UpdateManifestText();
        ResultCard.Visibility = Visibility.Collapsed;
    }

    private void UpdateManifestText()
    {
        if (_manifestIsLocal) ManifestText.Text = "本地清单：" + _manifestSource;
        else if (_manifestSource == ReleaseVerifier.DefaultManifestUrl) ManifestText.Text = "GitHub 最新稳定版 Release 附件 release-manifest.json";
        else ManifestText.Text = "Release 附件：" + _manifestSource;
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
