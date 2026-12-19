using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using SSDWatch.Native;
using SSDWatch.Services;

namespace SSDWatch;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\SSDWatch_SingleInstance_Mutex_v1";

    private Mutex? _singleInstanceMutex;
    private MonitorEngine? _engine;
    private TrayIconService? _trayIcon;
    private AlertLogService? _alertLogService;
    private MainWindow? _mainWindow;
    private bool _isShuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool startSilent = e.Args.Any(a =>
            a.Equals("--silent", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("-silent", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/silent", StringComparison.OrdinalIgnoreCase));

        bool isElevatedRestart = e.Args.Any(a =>
            a.Equals("--elevated-restart", StringComparison.OrdinalIgnoreCase));

        // 严格单实例检测（跨普通权限/管理员权限均有效），未拿到锁前绝不创建托盘图标
        if (!AcquireSingleInstanceLock(isElevatedRestart))
        {
            SingleInstanceNative.BroadcastWakeExistingInstance();
            Shutdown();
            return;
        }

        // 确保便携 data 目录并兼容导入旧版 .ps1 账本
        AppPaths.EnsureDataDirectoryAndMigrateLegacy();

        // 监听系统关机/注销及睡眠/休眠事件，确保落盘不丢数据
        SessionEnding += OnAppSessionEnding;
        SystemEvents.SessionEnding += OnSystemSessionEnding;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        var configService = new ConfigService();
        var statsRepo = new StatsRepository();
        _alertLogService = new AlertLogService();
        var diskSmartService = new DiskSmartService();
        var perfService = new PerfCounterService();

        _engine = new MonitorEngine(configService, statsRepo, _alertLogService, diskSmartService, perfService);
        _trayIcon = new TrayIconService();

        _mainWindow = new MainWindow(
            _engine,
            _alertLogService,
            requestExit: ExitApplicationGracefully,
            requestElevatedRestart: RestartAsAdmin,
            showInfoBalloon: (title, body) => _trayIcon.ShowInfoBalloon(title, body),
            testAlertNotification: TriggerTestAlert);

        MainWindow = _mainWindow;

        // 预先确保创建隐藏 HWND，使 --silent 静默启动时也能接收跨权限窗口唤醒消息与深色标题栏
        new WindowInteropHelper(_mainWindow).EnsureHandle();

        WireEngineAndTrayEvents();

        // 启动后台监控引擎
        _engine.Start();

        if (!startSilent)
        {
            _mainWindow.Show();
        }
    }

    private void WireEngineAndTrayEvents()
    {
        if (_engine == null || _trayIcon == null || _mainWindow == null) return;

        _engine.SnapshotUpdated += (_, snapshot) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isShuttingDown) return;
                _mainWindow.ApplyMonitorSnapshot(snapshot);
                decimal todayEffective = (snapshot.HasTodaySmart && snapshot.TodaySmartBytes > 0)
                    ? snapshot.TodaySmartBytes
                    : snapshot.TodayOsBytes;
                _trayIcon.UpdateStatus(snapshot.IsRunning, snapshot.CurrentRateMBPerMin, todayEffective);
            });
        };

        _engine.AlertTriggered += (_, args) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isShuttingDown) return;
                _mainWindow.OnAlertLogged();
                if (args.ShowPopup)
                {
                    _trayIcon.ShowAlertBalloon(args.PopupTitle, args.PopupBody);
                }
            });
        };

        _trayIcon.OpenMainWindowRequested += (_, _) =>
            Dispatcher.BeginInvoke(() => _mainWindow.ShowAndActivate());

        _trayIcon.ToggleWindowRequested += (_, _) =>
            Dispatcher.BeginInvoke(() =>
            {
                if (_mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
                    _mainWindow.Hide();
                else
                    _mainWindow.ShowAndActivate();
            });

        _trayIcon.TogglePauseRequested += (_, _) =>
            Dispatcher.BeginInvoke(() =>
            {
                bool nextPaused = !_engine.IsPaused;
                _engine.SetPaused(nextPaused);
                _mainWindow.ShowToast(nextPaused ? "已暂停监控" : "已恢复实时监控");
            });

        _trayIcon.SaveNowRequested += (_, _) =>
            Task.Run(() =>
            {
                _engine.SaveNow(refreshSmartFirst: true);
                Dispatcher.BeginInvoke(() => _mainWindow.ShowToast("今日统计账本已立即保存"));
            });

        _trayIcon.AlertBalloonClicked += (_, _) =>
            Dispatcher.BeginInvoke(() => _mainWindow.NavigateToAlerts());

        _trayIcon.ExitRequested += (_, _) =>
            Dispatcher.BeginInvoke(ExitApplicationGracefully);
    }

    private void TriggerTestAlert()
    {
        if (_engine == null || _trayIcon == null) return;
        var cfg = _engine.GetConfigSnapshot();
        if (cfg.EnableSoundAlert)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    Console.Beep(1000, 180);
                    Console.Beep(1300, 180);
                }
                catch { }
            });
        }

        if (cfg.EnablePopupAlert)
        {
            _trayIcon.ShowAlertBalloon(
                "SSD 写入卫士 · 测试提醒",
                "这是一条测试告警气泡，说明右下角弹窗提醒工作正常（不会写入报警日志）。");
        }
        else
        {
            _mainWindow?.ShowToast("当前「右下角气泡弹窗报警」开关处于关闭状态");
        }
    }

    private void RestartAsAdmin()
    {
        if (PrivilegeHelper.TryRestartElevated(out string? err))
        {
            ExitApplicationGracefully();
        }
        else if (!string.IsNullOrEmpty(err))
        {
            _mainWindow?.ShowToast(err);
        }
    }

    private void OnAppSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        PerformFinalSaveAndCleanTray();
    }

    private void OnSystemSessionEnding(object sender, SessionEndingEventArgs e)
    {
        PerformFinalSaveAndCleanTray();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            // 进入睡眠/休眠前立即原子落盘，防止异常断电丢数据
            _ = Task.Run(() => _engine?.SaveNow(refreshSmartFirst: true));
        }
    }

    private void PerformFinalSaveAndCleanTray()
    {
        try { _trayIcon?.Dispose(); } catch { }
        try { _engine?.StopAndSave(); } catch { }
    }

    private void ExitApplicationGracefully()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        // 第一时间销毁托盘图标，避免在保存账本期间残留幽灵图标
        try { _trayIcon?.Dispose(); } catch { }

        try
        {
            SessionEnding -= OnAppSessionEnding;
            SystemEvents.SessionEnding -= OnSystemSessionEnding;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
        catch { }

        try { _engine?.Dispose(); } catch { }

        if (_mainWindow != null)
        {
            _mainWindow.PrepareForRealClose();
            try { _mainWindow.Close(); } catch { }
        }

        ReleaseSingleInstanceLock();
        Shutdown();
    }

    private bool AcquireSingleInstanceLock(bool waitForPreviousExit)
    {
        var deadline = waitForPreviousExit ? DateTime.UtcNow.AddSeconds(7) : DateTime.UtcNow;

        while (true)
        {
            try
            {
                var mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
                if (createdNew)
                {
                    _singleInstanceMutex = mutex;
                    return true;
                }

                if (waitForPreviousExit && DateTime.UtcNow < deadline)
                {
                    try
                    {
                        var remaining = deadline - DateTime.UtcNow;
                        if (remaining > TimeSpan.Zero && mutex.WaitOne(remaining, exitContext: false))
                        {
                            _singleInstanceMutex = mutex;
                            return true;
                        }
                    }
                    catch (AbandonedMutexException)
                    {
                        _singleInstanceMutex = mutex;
                        return true;
                    }
                }

                mutex.Dispose();
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                // 已有管理员（高完整性级别）实例在当前会话中运行！
                if (!waitForPreviousExit || DateTime.UtcNow >= deadline)
                    return false;
                Thread.Sleep(250);
            }
            catch
            {
                // 兜底：通过同会话进程名检测避免多开
                return !HasOtherInstanceInCurrentSession();
            }
        }
    }

    private static bool HasOtherInstanceInCurrentSession()
    {
        try
        {
            using var cur = Process.GetCurrentProcess();
            return Process.GetProcessesByName(cur.ProcessName)
                .Any(p =>
                {
                    try { return p.Id != cur.Id && p.SessionId == cur.SessionId; }
                    catch { return false; }
                    finally { p.Dispose(); }
                });
        }
        catch
        {
            return false;
        }
    }

    private void ReleaseSingleInstanceLock()
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }
        _singleInstanceMutex = null;
    }
}
