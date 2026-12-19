using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SSDWatch.Views;

internal static class UiHelpers
{
    /// <summary>
    /// 右键点击 DataGrid 行时自动先选中该行，确保右键菜单精准对应鼠标下的进程
    /// </summary>
    public static void SelectRowOnRightClick(DataGrid grid, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject dep) return;

        while (dep != null && dep is not DataGridRow)
            dep = VisualTreeHelper.GetParent(dep);

        if (dep is DataGridRow row)
        {
            row.IsSelected = true;
            grid.SelectedItem = row.Item;
            row.Focus();
        }
    }

    /// <summary>
    /// 当 DataGrid 位于外层 ScrollViewer 中时，若自身无需滚动或已滚到底/顶，将滚轮事件顺畅转发给外层页面
    /// </summary>
    public static void ForwardMouseWheelToParent(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject dep) return;

        var innerScroll = FindVisualChild<ScrollViewer>(dep);
        if (innerScroll != null && innerScroll.ScrollableHeight > 0)
        {
            bool scrollingUp = e.Delta > 0;
            bool atTop = innerScroll.VerticalOffset <= 0;
            bool atBottom = innerScroll.VerticalOffset >= innerScroll.ScrollableHeight - 0.5;
            if ((scrollingUp && !atTop) || (!scrollingUp && !atBottom))
                return; // 让 DataGrid 内部正常滚动
        }

        e.Handled = true;
        var parentEvent = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        };

        if (VisualTreeHelper.GetParent(dep) is UIElement parent)
            parent.RaiseEvent(parentEvent);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T target) return target;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }
}
