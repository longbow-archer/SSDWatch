using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SSDWatch.Models;
using SSDWatch.Services;

namespace SSDWatch.Views;

public partial class MonitorView : System.Windows.Controls.UserControl
{
    // 暗色主题专用高对比语义色板
    private static readonly SolidColorBrush BrushSuccess = Freeze("#34D399");
    private static readonly SolidColorBrush BrushSuccessSoft = Freeze("#064E3B");
    private static readonly SolidColorBrush BrushSuccessBorder = Freeze("#065F46");
    private static readonly SolidColorBrush BrushSuccessText = Freeze("#6EE7B7");

    private static readonly SolidColorBrush BrushWarn = Freeze("#FBBF24");
    private static readonly SolidColorBrush BrushWarnSoft = Freeze("#451A03");
    private static readonly SolidColorBrush BrushWarnBorder = Freeze("#92400E");
    private static readonly SolidColorBrush BrushWarnText = Freeze("#FCD34D");

    private static readonly SolidColorBrush BrushDanger = Freeze("#F87171");
    private static readonly SolidColorBrush BrushDangerSoft = Freeze("#450A0A");
    private static readonly SolidColorBrush BrushDangerText = Freeze("#FCA5A5");

    private static readonly SolidColorBrush BrushPrimary = Freeze("#60A5FA");
    private static readonly SolidColorBrush BrushPrimarySoft = Freeze("#172554");
    private static readonly SolidColorBrush BrushPrimaryBorder = Freeze("#1E40AF");
    private static readonly SolidColorBrush BrushPrimaryText = Freeze("#93C5FD");

    private static readonly SolidColorBrush BrushTextPrimary = Freeze("#F1F5F9");

    public event EventHandler? PauseResumeRequested;
    public event EventHandler? SaveNowRequested;
    public event EventHandler? RefreshHardwareRequested;
    public event EventHandler? ElevateRestartRequested;
    public event EventHandler? NavigateToAlertsRequested;
    public event EventHandler<string>? ToggleWhitelistRequested;

    public MonitorView()
    {
        InitializeComponent();
    }

    private static SolidColorBrush Freeze(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public void UpdateSnapshot(MonitorSnapshot snapshot, int topNConfig)
    {
        // 运行状态
        if (snapshot.IsRunning)
        {
            RunStatusBadge.Background = BrushSuccessSoft;
            RunStatusBadge.BorderBrush = BrushSuccessBorder;
            RunStatusDot.Fill = BrushSuccess;
            RunStatusText.Text = "监控运行中";
            RunStatusText.Foreground = BrushSuccessText;
            PauseResumeButton.Content = "暂停监控";
        }
        else
        {
            RunStatusBadge.Background = BrushWarnSoft;
            RunStatusBadge.BorderBrush = BrushWarnBorder;
            RunStatusDot.Fill = BrushWarn;
            RunStatusText.Text = "已暂停监控";
            RunStatusText.Foreground = BrushWarnText;
            PauseResumeButton.Content = "恢复监控";
        }

        // 权限状态
        if (snapshot.IsAdmin)
        {
            AdminStatusBadge.Background = BrushPrimarySoft;
            AdminStatusBadge.BorderBrush = BrushPrimaryBorder;
            AdminStatusText.Text = "管理员权限 · 已解锁 NVMe SMART";
            AdminStatusText.Foreground = BrushPrimaryText;
            ElevateBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            AdminStatusBadge.Background = BrushWarnSoft;
            AdminStatusBadge.BorderBrush = BrushWarnBorder;
            AdminStatusText.Text = "普通权限 · 仅系统物理盘统计";
            AdminStatusText.Foreground = BrushWarnText;
            ElevateBanner.Visibility = Visibility.Visible;
        }

        LastSavedText.Text = snapshot.LastSavedAt.HasValue
            ? $"上次存盘：{snapshot.LastSavedAt.Value:HH:mm:ss}"
            : string.Empty;

        // 硬盘健康卡片
        DiskLoadingPlaceholder.Visibility = (!snapshot.IsInitialized && snapshot.Disks.Count == 0)
            ? Visibility.Visible
            : Visibility.Collapsed;
        DiskCardsControl.ItemsSource = snapshot.Disks.Select(d => BuildDiskCard(d, snapshot.IsAdmin)).ToList();

        // 今日概览
        CurrentRateMinText.Text = $"{snapshot.CurrentRateMBPerMin:N1} MB/分";
        CurrentRateSecText.Text = $"{snapshot.CurrentRateMBPerSec:N2} MB/秒 · 本周期 +{FormatHelper.FormatBytes(snapshot.IntervalDiskBytes)}";

        if (!snapshot.IsInitialized)
        {
            TodaySmartText.Text = "读取中...";
            TodaySmartText.Foreground = BrushTextPrimary;
            TodaySmartHintText.Text = "正在初始化硬件健康数据";
        }
        else if (snapshot.HasTodaySmart)
        {
            TodaySmartText.Text = FormatHelper.FormatBytes(snapshot.TodaySmartBytes);
            TodaySmartText.Foreground = BrushTextPrimary;
            TodaySmartHintText.Text = "硬件 SMART 精准增量（含重启衔接）";
        }
        else
        {
            TodaySmartText.Text = snapshot.IsAdmin ? "不支持 SMART" : "需管理员权限";
            TodaySmartText.Foreground = BrushWarn;
            TodaySmartHintText.Text = snapshot.IsAdmin
                ? "当前硬盘未返回 SMART 写入计数"
                : "点击上方橙色按钮解锁 NVMe SMART";
        }

        TodayOsText.Text = FormatHelper.FormatBytes(snapshot.TodayOsBytes);

        TodayAlertsText.Text = $"{snapshot.TodayAlerts} 次";
        TodayAlertsText.Foreground = snapshot.TodayAlerts > 0 ? BrushDanger : BrushSuccess;

        // 活跃进程表
        ActiveProcessGrid.ItemsSource = snapshot.ActiveProcesses;
        ProcessCountHintText.Text = $"当前显示前 {topNConfig} 名";
        EmptyProcessHint.Visibility = snapshot.ActiveProcesses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static DiskCardViewModel BuildDiskCard(DiskSmartInfo d, bool isAdmin)
    {
        var (badgeBg, badgeFg) = d.HealthStatus switch
        {
            "健康" => (BrushSuccessSoft, BrushSuccessText),
            "警告" => (BrushWarnSoft, BrushWarnText),
            "异常" => (BrushDangerSoft, BrushDangerText),
            _ => (BrushPrimarySoft, BrushPrimaryText)
        };

        string tempText = d.TemperatureC.HasValue ? $"{d.TemperatureC.Value} °C" : "未知";
        var tempBrush = !d.TemperatureC.HasValue
            ? BrushTextPrimary
            : d.TemperatureC.Value >= 65
                ? BrushDanger
                : d.TemperatureC.Value >= 52
                    ? BrushWarn
                    : BrushSuccess;

        int? remHealth = d.RemainingHealthPercent;
        string healthText = remHealth.HasValue ? $"{remHealth.Value}%" : "未知";
        string wearHint = d.WearPercent.HasValue ? $"(已损耗 {d.WearPercent.Value}%)" : string.Empty;
        double barVal = remHealth ?? 0;
        var barBrush = !remHealth.HasValue
            ? BrushPrimary
            : remHealth.Value <= 20
                ? BrushDanger
                : remHealth.Value <= 50
                    ? BrushWarn
                    : BrushSuccess;

        string tbwText = d.SmartAvailable
            ? FormatHelper.FormatBytes(d.TotalWrittenBytes)
            : (isAdmin ? "暂不支持直读" : "需管理员权限");

        string ifaceBadge = d.MediaType != "未知" && d.BusType != "其他"
            ? $"{d.BusType} · {d.MediaType}"
            : (d.BusType != "其他" ? d.BusType : d.MediaType);

        return new DiskCardViewModel
        {
            DeviceId = d.DeviceId,
            FriendlyName = d.FriendlyName,
            InterfaceBadge = ifaceBadge,
            CapacityText = FormatHelper.FormatCapacity(d.SizeBytes),
            HealthStatusText = d.HealthStatus,
            HealthBadgeBackground = badgeBg,
            HealthBadgeForeground = badgeFg,
            TemperatureText = tempText,
            TemperatureBrush = tempBrush,
            RemainingHealthText = healthText,
            WearHintText = wearHint,
            HealthBarPercent = barVal,
            HealthBarBrush = barBrush,
            PowerOnHoursText = FormatHelper.FormatHours(d.PowerOnHours),
            TotalWrittenText = tbwText,
            SmartSourceHint = d.SmartSource
        };
    }

    private void PauseResumeButton_Click(object sender, RoutedEventArgs e)
        => PauseResumeRequested?.Invoke(this, EventArgs.Empty);

    private void SaveNowButton_Click(object sender, RoutedEventArgs e)
        => SaveNowRequested?.Invoke(this, EventArgs.Empty);

    private void RefreshDisksButton_Click(object sender, RoutedEventArgs e)
        => RefreshHardwareRequested?.Invoke(this, EventArgs.Empty);

    private void ElevateButton_Click(object sender, RoutedEventArgs e)
        => ElevateRestartRequested?.Invoke(this, EventArgs.Empty);

    private void AlertsCard_Click(object sender, MouseButtonEventArgs e)
        => NavigateToAlertsRequested?.Invoke(this, EventArgs.Empty);

    private void ActiveProcessGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        => UiHelpers.SelectRowOnRightClick(ActiveProcessGrid, e);

    private void ActiveProcessGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        => UiHelpers.ForwardMouseWheelToParent(sender, e);

    private void ProcessContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (ActiveProcessGrid.SelectedItem is ProcessWriteRow row)
        {
            ToggleWhitelistMenuItem.Header = row.IsWhitelisted
                ? $"将 \"{row.ProcessName}\" 从白名单移除"
                : $"将 \"{row.ProcessName}\" 加入白名单";
            ToggleWhitelistMenuItem.IsEnabled = true;
        }
        else
        {
            ToggleWhitelistMenuItem.Header = "请先选中一个进程";
            ToggleWhitelistMenuItem.IsEnabled = false;
        }
    }

    private void ToggleWhitelistMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveProcessGrid.SelectedItem is ProcessWriteRow row)
        {
            ToggleWhitelistRequested?.Invoke(this, row.ProcessName);
        }
    }
}
