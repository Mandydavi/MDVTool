using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MDVTool;

/// <summary>首次启动时确认模型保存位置（不同用户的 ComfyUI 路径各不相同）</summary>
public partial class ModelsSetupDialog : Window
{
    private readonly List<ComfyLocator.Found> _candidates;
    public string? ChosenDir { get; private set; }

    public ModelsSetupDialog(List<ComfyLocator.Found> candidates, string currentDir)
    {
        InitializeComponent();
        _candidates = candidates ?? new List<ComfyLocator.Found>();
        CandidateList.ItemsSource = _candidates;
        NoFoundHint.Visibility = _candidates.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DirBox.Text = _candidates.Count > 0 ? _candidates[0].ModelsDir : (currentDir ?? "");
        if (_candidates.Count > 0) CandidateList.SelectedIndex = 0;
    }

    private void Header_Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) { try { DragMove(); } catch { } }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void CandidateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CandidateList.SelectedItem is ComfyLocator.Found f) DirBox.Text = f.ModelsDir;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = Directory.Exists(DirBox.Text) ? DirBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Description = "选择模型根目录（ComfyUI 的 models 目录）"
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) DirBox.Text = dlg.SelectedPath;
    }

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        ChosenDir = null;
        DialogResult = true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var dir = (DirBox.Text ?? "").Trim();
        if (dir.Length == 0)
        {
            AppHost.I.Toast("请选择一个目录，或点「稍后再说」使用默认目录");
            return;
        }
        try { Directory.CreateDirectory(dir); } catch { AppHost.I.Toast("无法创建目录：" + dir); return; }
        ChosenDir = dir;
        DialogResult = true;
    }
}
