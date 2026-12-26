using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace MDVTool;

public partial class RulesPage : UserControl
{
    private static readonly string[] Categories = { "", "AI 模型", "压缩包", "视频", "音乐", "图片", "文档", "程序" };
    private AutoRule? _editing;
    private bool _isNew;

    public RulesPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { RefreshList(); EditRule(AppHost.I.Rules.FirstOrDefault()); };
        RulesList.SelectionChanged += (_, _) =>
        {
            if (RulesList.SelectedItem is AutoRule r && !ReferenceEquals(r, _editing))
            {
                _editing = r;
                _isNew = false;
                EditRule(r);
            }
        };
    }

    private void RefreshList()
    {
        var selected = _editing;
        RulesList.ItemsSource = null;
        RulesList.ItemsSource = AppHost.I.Rules;
        if (selected != null) RulesList.SelectedItem = selected;
    }

    private void EditRule(AutoRule? rule)
    {
        _editing = rule;
        _isNew = rule == null;
        if (rule == null)
        {
            EditorTitle.Text = "编辑规则（未选择）";
            RuleNameBox.Text = ""; RuleExtBox.Text = ""; RuleCatCombo.SelectedIndex = 0;
            RuleMinBox.Text = ""; RuleMaxBox.Text = ""; RuleHostBox.Text = ""; RuleNameContainsBox.Text = "";
            ActVerifyCheck.IsChecked = false; ActExtractCheck.IsChecked = false; ActMoveCheck.IsChecked = false;
            MoveTemplateBox.Text = ""; ActLibraryCheck.IsChecked = false; ActNotifyCheck.IsChecked = false;
            return;
        }

        EditorTitle.Text = "编辑规则";
        RuleNameBox.Text = rule.Name;
        RuleExtBox.Text = rule.ExtensionsText;
        int ci = Array.IndexOf(Categories, rule.Category ?? "");
        RuleCatCombo.SelectedIndex = ci >= 0 ? ci : 0;
        RuleMinBox.Text = rule.MinSizeMB > 0 ? rule.MinSizeMB.ToString("0.##") : "";
        RuleMaxBox.Text = rule.MaxSizeMB > 0 ? rule.MaxSizeMB.ToString("0.##") : "";
        RuleHostBox.Text = rule.HostContains;
        RuleNameContainsBox.Text = rule.NameContains;
        ActVerifyCheck.IsChecked = rule.ActionVerify;
        ActExtractCheck.IsChecked = rule.ActionExtract;
        ActMoveCheck.IsChecked = rule.ActionMove;
        MoveTemplateBox.Text = rule.MoveTemplate;
        ActLibraryCheck.IsChecked = rule.ActionAddToLibrary;
        ActNotifyCheck.IsChecked = rule.ActionNotify;
    }

    private void NewRule_Click(object sender, RoutedEventArgs e)
    {
        _editing = new AutoRule { Name = "新规则", Enabled = true };
        _isNew = true;
        EditRule(_editing);
        RuleNameBox.Text = "新规则";
        RuleNameBox.Focus();
        RuleNameBox.SelectAll();
    }

    private void EditRule_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AutoRule r)
        {
            _editing = r;
            _isNew = false;
            EditRule(r);
        }
    }

    private void CancelEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_isNew) _editing = null;
        EditRule(AppHost.I.Rules.FirstOrDefault());
    }

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AutoRule r) return;
        if (MessageBox.Show($"删除规则「{r.Name}」？", "自动化规则", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        AppHost.I.Rules.Remove(r);
        AppHost.I.SaveRules();
        if (ReferenceEquals(_editing, r)) _editing = null;
        RefreshList();
        EditRule(AppHost.I.Rules.FirstOrDefault());
        AppHost.I.Toast("已删除规则：" + r.Name);
    }

    private void RuleSwitch_Click(object sender, RoutedEventArgs e)
    {
        AppHost.I.SaveRules();
        var r = (sender as FrameworkElement)?.DataContext as AutoRule;
        if (r != null) AppHost.I.Toast($"{r.Name}：{(r.Enabled ? "已启用" : "已停用")}");
        RefreshList();
    }

    private void SaveRule_Click(object sender, RoutedEventArgs e)
    {
        if (_editing == null)
        {
            AppHost.I.Toast("请先点「新建规则」或选择一条规则");
            return;
        }

        var name = (RuleNameBox.Text ?? "").Trim();
        if (name.Length == 0) { AppHost.I.Toast("请填写规则名称"); return; }

        double ParseMb(string s) =>
            double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : 0;
        double min = ParseMb(RuleMinBox.Text), max = ParseMb(RuleMaxBox.Text);
        if (max > 0 && min > max) { AppHost.I.Toast("最大大小不能小于最小大小"); return; }

        var rule = _editing;
        rule.Name = name;
        rule.ExtensionsText = RuleExtBox.Text;
        rule.Category = RuleCatCombo.SelectedIndex > 0 && RuleCatCombo.SelectedIndex < Categories.Length
            ? Categories[RuleCatCombo.SelectedIndex] : "";
        rule.MinSizeMB = min;
        rule.MaxSizeMB = max;
        rule.HostContains = (RuleHostBox.Text ?? "").Trim();
        rule.NameContains = (RuleNameContainsBox.Text ?? "").Trim();
        rule.ActionVerify = ActVerifyCheck.IsChecked == true;
        rule.ActionExtract = ActExtractCheck.IsChecked == true;
        rule.ActionMove = ActMoveCheck.IsChecked == true;
        rule.MoveTemplate = (MoveTemplateBox.Text ?? "").Trim();
        rule.ActionAddToLibrary = ActLibraryCheck.IsChecked == true;
        rule.ActionNotify = ActNotifyCheck.IsChecked == true;

        if (_isNew)
        {
            if (!AppHost.I.Rules.Contains(rule)) AppHost.I.Rules.Add(rule);
            _isNew = false;
        }
        AppHost.I.SaveRules();
        RefreshList();
        RulesList.SelectedItem = rule;
        AppHost.I.Toast("已保存规则：" + rule.Name);
    }

    private void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("恢复默认规则会覆盖当前规则列表，继续吗？", "自动化规则", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        AppHost.I.Rules.Clear();
        AppHost.I.Rules.AddRange(RuleStore.Defaults());
        AppHost.I.SaveRules();
        RefreshList();
        EditRule(AppHost.I.Rules.FirstOrDefault());
        AppHost.I.Toast("已恢复默认规则");
    }
}
