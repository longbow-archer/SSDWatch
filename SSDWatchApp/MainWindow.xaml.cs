using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SSDWatch.Models;
using SSDWatch.Native;
using SSDWatch.Services;

namespace SSDWatch;

public partial class MainWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly MonitorEngine _engine;
    private readonly AlertLogService _alertLogService;
    private readonly Action _requestExit;
    private readonly Action _requestElevatedRestart;
    private readonly Action<string, string> _showInfoBalloon;
    private readonly Action _testAlertNotification;
    private readonly DispatcherTimer _toastTimer;

    private bool _allowRealClose;
    private bool _hasShownMinimizeTip;

    public MainWindow(
        MonitorEngine engine,
        AlertLogService alertLogService,
        Action requestExit,
        Action requestElevatedRestart,
        Action<string, string> showInfoBalloon,
        Action testAlertNotification)
    {
        InitializeComponent();

        _engine = engine;
        _alertLogService = alertLogService;
        _requestExit = requestExit;
        _requestElevatedRestart = requestElevatedRestart;
        _showInfoBalloon = showInfoBalloon;
        _testAlertNotification = testAlertNotification;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
        };

        WireViewEvents();
        InitializeViews();
    }

    private void WireViewEvents()
    {
        // 实时监控页事件
        MonitorPage.PauseResumeRequested += (_, _) =>
        {
            bool nextPaused = !_engine.IsPaused;
            _engine.SetPaused(nextPaused);
            ShowToast(nextPaused ? "已暂停监控" : "已恢复实时监控");
        };

        MonitorPage.SaveNowRequested += async (_, _) =>
        {
            ShowToast("正在刷新硬件 SMART 并保存账本...");
            await Task.Run(() => _engine.SaveNow(refreshSmartFirst: true));
            ShowToast("账本已安全保存至 data\\daily_ssd_stats.json");
        };

        MonitorPage.RefreshHardwareRequested += async (_, _) =>
        {
            ShowToast("正在刷新物理硬盘硬件状态...");
            await _engine.RefreshHardwareNowAsync();
            ShowToast("物理硬盘状态已更新");
        };

        MonitorPage.ElevateRestartRequested += (_, _) => _requestElevatedRestart();
        MonitorPage.NavigateToAlertsRequested += (_, _) => NavigateToAlerts();
        MonitorPage.ToggleWhitelistRequested += (_, procName) => HandleWhitelistToggle(procName);

        // 每日统计页事件
        ReportPage.RefreshReportRequested += (_, _) => RefreshReportView();
        ReportPage.ToggleWhitelistRequested += (_, procName) => HandleWhitelistToggle(procName);

        // 报警记录页事件
        AlertsPage.RefreshRequested += (_, _) => RefreshAlertsView();
        AlertsPage.OpenLogDirRequested += (_, _) => OpenDataDirectory();
        AlertsPage.ClearRequested += (_, _) =>
        {
            var confirm = System.Windows.MessageBox.Show(
                "确定要清空全部历史报警记录（alerts.log）吗？此操作不可恢复。",
                "确认清空报警记录",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm == MessageBoxResult.Yes)
            {
                _alertLogService.ClearAll();
                RefreshAlertsView();
                ShowToast("已清空历史报警记录");
            }
        };

        // 参数设置页事件
        SettingsPage.SaveConfigRequested += (_, newCfg) =>
        {
            _engine.UpdateConfig(newCfg);
            ReportPage.InitializeDefaults(newCfg.DefaultReportDays, newCfg.TopSuspectCount);
            if (ReportPage.Visibility == Visibility.Visible)
                RefreshReportView();
            ShowToast("配置已保存并立即生效，无需重启");
        };

        SettingsPage.StatusToastRequested += (_, msg) => ShowToast(msg);
        SettingsPage.TestAlertRequested += (_, _) => _testAlertNotification();
    }

    private void InitializeViews()
    {
        var cfg = _engine.GetConfigSnapshot();
        ReportPage.InitializeDefaults(cfg.DefaultReportDays, cfg.TopSuspectCount);
        SettingsPage.LoadFromConfig(cfg);
        MonitorPage.UpdateSnapshot(_engine.GetCurrentSnapshot(), cfg.TopSuspectCount);
        RefreshAlertsView();
    }

    public void ApplyMonitorSnapshot(MonitorSnapshot snapshot)
    {
        var cfg = _engine.GetConfigSnapshot();
        MonitorPage.UpdateSnapshot(snapshot, cfg.TopSuspectCount);

        if (snapshot.TodayAlerts > 0)
        {
            NavAlertBadge.Visibility = Visibility.Visible;
            NavAlertBadgeText.Text = snapshot.TodayAlerts > 99 ? "99+" : snapshot.TodayAlerts.ToString();
        }
        else
        {
            NavAlertBadge.Visibility = Visibility.Collapsed;
        }

        // 若当前停留在每日统计页，保持实时联动更新
        if (ReportPage.Visibility == Visibility.Visible)
            RefreshReportView();
    }

    public void OnAlertLogged()
    {
        RefreshAlertsView();
    }

    public void NavigateToAlerts()
    {
        ShowAndActivate();
        NavAlerts.IsChecked = true;
    }

    public void ShowAndActivate()
    {
        if (!IsVisible)
            Show();

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void PrepareForRealClose()
    {
        _allowRealClose = true;
    }

    public void ShowToast(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowToast(message));
            return;
        }

        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HandleWhitelistToggle(string processName)
    {
        if (_engine.ToggleWhitelistProcess(processName, out bool nowWhitelisted))
        {
            SettingsPage.LoadFromConfig(_engine.GetConfigSnapshot());
            if (ReportPage.Visibility == Visibility.Visible)
                RefreshReportView();

            ShowToast(nowWhitelisted
                ? $"已将 \"{processName}\" 加入白名单并立即生效"
                : $"已将 \"{processName}\" 从白名单移除");
        }
    }

    private void RefreshReportView()
    {
        var report = _engine.BuildReport(ReportPage.CurrentDays, ReportPage.CurrentTopN);
        ReportPage.RenderReport(report);
    }

    private void RefreshAlertsView()
    {
        var alerts = _alertLogService.LoadAllDescending();
        AlertsPage.RenderAlerts(alerts);
    }

    private void NavMonitor_Checked(object sender, RoutedEventArgs e)
    {
        if (MonitorPage == null) return;
        ShowPage(MonitorPage);
        MonitorPage.UpdateSnapshot(_engine.GetCurrentSnapshot(), _engine.GetConfigSnapshot().TopSuspectCount);
    }

    private void NavReport_Checked(object sender, RoutedEventArgs e)
    {
        if (ReportPage == null) return;
        ShowPage(ReportPage);
        RefreshReportView();
    }

    private void NavAlerts_Checked(object sender, RoutedEventArgs e)
    {
        if (AlertsPage == null) return;
        ShowPage(AlertsPage);
        RefreshAlertsView();
    }

    private void NavSettings_Checked(object sender, RoutedEventArgs e)
    {
        if (SettingsPage == null) return;
        ShowPage(SettingsPage);
        SettingsPage.LoadFromConfig(_engine.GetConfigSnapshot());
        SettingsPage.RefreshAutoStartStatusAsync();
    }

    private void ShowPage(UIElement activePage)
    {
        MonitorPage.Visibility = ReferenceEquals(activePage, MonitorPage) ? Visibility.Visible : Visibility.Collapsed;
        ReportPage.Visibility = ReferenceEquals(activePage, ReportPage) ? Visibility.Visible : Visibility.Collapsed;
        AlertsPage.Visibility = ReferenceEquals(activePage, AlertsPage) ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = ReferenceEquals(activePage, SettingsPage) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenDataDirButton_Click(object sender, RoutedEventArgs e) => OpenDataDirectory();

    private static void OpenDataDirectory()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{AppPaths.DataDir}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"打开目录失败：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        EnableDarkTitleBar();

        var hwnd = new WindowInteropHelper(this).Handle;
        SingleInstanceNative.AllowWakeMessageFromLowerIntegrity(hwnd);
        if (HwndSource.FromHwnd(hwnd) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == SingleInstanceNative.WM_SSDWATCH_WAKE)
        {
            Dispatcher.BeginInvoke(ShowAndActivate);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void EnableDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int dark = 1;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref dark, sizeof(int));
            }
        }
        catch
        {
            // 低版本系统安全忽略
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowRealClose)
        {
            var cfg = _engine.GetConfigSnapshot();
            if (cfg.MinimizeToTrayOnClose)
            {
                e.Cancel = true;
                Hide();
                if (!_hasShownMinimizeTip)
                {
                    _hasShownMinimizeTip = true;
                    _showInfoBalloon("SSD 写入卫士仍在后台运行", "已最小化至系统托盘继续守护硬盘，双击托盘图标可随时恢复窗口。");
                }
                return;
            }

            // 用户关闭了“最小化到托盘”，点 X 直接优雅退出整个程序
            e.Cancel = true;
            _requestExit();
            return;
        }

        base.OnClosing(e);
    }
}
