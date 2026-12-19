using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SSDWatch.Models;
using SSDWatch.Services;

namespace SSDWatch.Views;

public partial class ReportView : System.Windows.Controls.UserControl
{
    private static readonly SolidColorBrush BrushSuccess = Freeze("#34D399");
    private static readonly SolidColorBrush BrushWarn = Freeze("#FBBF24");
    private static readonly SolidColorBrush BrushDanger = Freeze("#F87171");

    public int CurrentDays { get; private set; } = 5;
    public int CurrentTopN { get; private set; } = 5;

    public event EventHandler? RefreshReportRequested;
    public event EventHandler<string>? ToggleWhitelistRequested;

    public ReportView()
    {
        InitializeComponent();
    }

    private static SolidColorBrush Freeze(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public void InitializeDefaults(int defaultDays, int defaultTopN)
    {
        CurrentDays = Math.Clamp(defaultDays, 1, 180);
        CurrentTopN = Math.Clamp(defaultTopN, 1, 30);
        CustomDaysBox.Text = CurrentDays.ToString();
        TopNBox.Text = CurrentTopN.ToString();
        SyncChipSelection(CurrentDays);
    }

    public void RenderReport(ReportSummaryResult report)
    {
        ChartTitleText.Text = $"最近 {report.RequestedDays} 天每日实际写入对比";
        TopProcTitleText.Text = $"最近 {report.RequestedDays} 天累计 I/O 写入排行 Top {CurrentTopN}";

        TotalWrittenText.Text = FormatHelper.FormatBytes(report.TotalEffectiveBytes);
        ValidDaysHintText.Text = $"有效统计 {report.ValidDays} / {report.RequestedDays} 天";
        AvgDailyText.Text = $"{FormatHelper.FormatBytes(report.AvgDailyBytes)}/天";

        if (report.ValidDays == 0 || report.EstimatedYearsFor600Tbw >= 100)
        {
            LifespanText.Text = "充足 (>99 年)";
            LifespanText.Foreground = BrushSuccess;
        }
        else
        {
            LifespanText.Text = $"约 {report.EstimatedYearsFor600Tbw:0.0} 年";
            LifespanText.Foreground = report.EstimatedYearsFor600Tbw < 5
                ? BrushDanger
                : report.EstimatedYearsFor600Tbw < 12
                    ? BrushWarn
                    : BrushSuccess;
        }

        BarChartItems.ItemsSource = report.DailyRows;
        DailyDetailGrid.ItemsSource = report.DailyRows.AsEnumerable().Reverse().ToList();
        PeriodProcessGrid.ItemsSource = report.TopProcesses;
        EmptyPeriodProcHint.Visibility = report.TopProcesses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncChipSelection(int days)
    {
        Chip5.IsChecked = days == 5;
        Chip7.IsChecked = days == 7;
        Chip14.IsChecked = days == 14;
        Chip30.IsChecked = days == 30;
    }

    private void DayChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton rb && int.TryParse(rb.Tag?.ToString(), out int days))
        {
            CurrentDays = days;
            CustomDaysBox.Text = days.ToString();
            RefreshReportRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyCustomDays_Click(object sender, RoutedEventArgs e) => ApplyCustomDays();

    private void CustomDaysBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyCustomDays();
    }

    private void ApplyCustomDays()
    {
        if (int.TryParse(CustomDaysBox.Text.Trim(), out int days))
        {
            CurrentDays = Math.Clamp(days, 1, 180);
            CustomDaysBox.Text = CurrentDays.ToString();
            SyncChipSelection(CurrentDays);
            RefreshReportRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            CustomDaysBox.Text = CurrentDays.ToString();
        }
    }

    private void ApplyTopN_Click(object sender, RoutedEventArgs e) => ApplyTopN();

    private void TopNBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyTopN();
    }

    private void ApplyTopN()
    {
        if (int.TryParse(TopNBox.Text.Trim(), out int topN))
        {
            CurrentTopN = Math.Clamp(topN, 1, 30);
            TopNBox.Text = CurrentTopN.ToString();
            RefreshReportRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            TopNBox.Text = CurrentTopN.ToString();
        }
    }

    private void DataGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        => UiHelpers.ForwardMouseWheelToParent(sender, e);

    private void PeriodProcessGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        => UiHelpers.SelectRowOnRightClick(PeriodProcessGrid, e);

    private void PeriodProcessContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (PeriodProcessGrid.SelectedItem is PeriodProcessRankRow row)
        {
            PeriodWhitelistMenuItem.Header = row.IsWhitelisted
                ? $"将 \"{row.ProcessName}\" 从白名单移除"
                : $"将 \"{row.ProcessName}\" 加入白名单";
            PeriodWhitelistMenuItem.IsEnabled = true;
        }
        else
        {
            PeriodWhitelistMenuItem.Header = "请先选中一个进程";
            PeriodWhitelistMenuItem.IsEnabled = false;
        }
    }

    private void PeriodWhitelistMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (PeriodProcessGrid.SelectedItem is PeriodProcessRankRow row)
        {
            ToggleWhitelistRequested?.Invoke(this, row.ProcessName);
        }
    }
}
