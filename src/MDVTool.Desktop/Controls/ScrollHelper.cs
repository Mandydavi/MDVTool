using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MDVTool.Controls;

/// <summary>
/// 让放在外层 ScrollViewer 里的 ListBox / ItemsControl 不再「吃掉」鼠标滚轮：
/// 滚轮事件转发给最近的父级 ScrollViewer，页面就能正常滚动。
/// 用法：&lt;ListBox ctrl:ScrollHelper.ForwardWheel="True"/&gt;
/// </summary>
public static class ScrollHelper
{
    public static readonly DependencyProperty ForwardWheelProperty = DependencyProperty.RegisterAttached(
        "ForwardWheel", typeof(bool), typeof(ScrollHelper),
        new PropertyMetadata(false, OnForwardWheelChanged));

    public static bool GetForwardWheel(DependencyObject d) => (bool)d.GetValue(ForwardWheelProperty);
    public static void SetForwardWheel(DependencyObject d, bool value) => d.SetValue(ForwardWheelProperty, value);

    private static void OnForwardWheelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el) return;
        if (e.NewValue is true) el.PreviewMouseWheel += OnPreviewMouseWheel;
        else el.PreviewMouseWheel -= OnPreviewMouseWheel;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject d) return;

        var sv = FindParent<ScrollViewer>(d);
        if (sv == null) return;

        // 一格的滚轮 delta = 120，按 1/3 换算成像素偏移，和系统滚动速度接近
        double step = e.Delta / 3.0;
        double target = Math.Clamp(sv.VerticalOffset - step, 0, Math.Max(0, sv.ScrollableHeight));
        sv.ScrollToVerticalOffset(target);
        e.Handled = true;
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}
