using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace SSDWatch.Services;

/// <summary>
/// 系统托盘常驻图标与原生右下角警告气泡服务（Win10 LTSC 2021 原生兼容）
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _pauseResumeItem;
    private readonly Icon? _ownedIcon;
    private bool _disposed;

    public event EventHandler? OpenMainWindowRequested;
    public event EventHandler? ToggleWindowRequested;
    public event EventHandler? TogglePauseRequested;
    public event EventHandler? SaveNowRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? AlertBalloonClicked;

    public TrayIconService()
    {
        var menu = new ContextMenuStrip();

        var openItem = new ToolStripMenuItem("打开主界面");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);

        _pauseResumeItem = new ToolStripMenuItem("暂停监控");
        _pauseResumeItem.Click += (_, _) => TogglePauseRequested?.Invoke(this, EventArgs.Empty);

        var saveItem = new ToolStripMenuItem("立即保存统计");
        saveItem.Click += (_, _) => SaveNowRequested?.Invoke(this, EventArgs.Empty);

        var exitItem = new ToolStripMenuItem("退出程序");
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        menu.Items.Add(openItem);
        menu.Items.Add(_pauseResumeItem);
        menu.Items.Add(saveItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _ownedIcon = LoadAppIcon();
        _notifyIcon = new NotifyIcon
        {
            Icon = _ownedIcon ?? SystemIcons.Shield,
            Text = FormatHelper.SafeTrayText("SSD 写入卫士 | 正在初始化..."),
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => ToggleWindowRequested?.Invoke(this, EventArgs.Empty);
        _notifyIcon.BalloonTipClicked += (_, _) => AlertBalloonClicked?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateStatus(bool isRunning, double rateMBPerMin, decimal todayEffectiveBytes)
    {
        if (_disposed) return;

        try
        {
            _pauseResumeItem.Text = isRunning ? "暂停监控" : "恢复监控";

            string todayText = FormatHelper.FormatBytes(todayEffectiveBytes);
            string tooltip = isRunning
                ? $"SSD 写入卫士 | 近1分: {rateMBPerMin:0.#} MB | 今日: {todayText}"
                : $"SSD 写入卫士 (已暂停) | 今日: {todayText}";

            _notifyIcon.Text = FormatHelper.SafeTrayText(tooltip);
        }
        catch
        {
            // 忽略托盘刷新异常
        }
    }

    public void ShowAlertBalloon(string title, string body)
    {
        if (_disposed) return;

        try
        {
            _notifyIcon.BalloonTipIcon = ToolTipIcon.Warning;
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = body.Length > 250 ? body[..249] + "…" : body;
            _notifyIcon.ShowBalloonTip(10000);
        }
        catch
        {
            // 忽略气泡异常
        }
    }

    public void ShowInfoBalloon(string title, string body)
    {
        if (_disposed) return;

        try
        {
            _notifyIcon.BalloonTipIcon = ToolTipIcon.Info;
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = body;
            _notifyIcon.ShowBalloonTip(4000);
        }
        catch
        {
            // 忽略
        }
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            if (File.Exists(AppPaths.ExecutablePath))
            {
                return Icon.ExtractAssociatedIcon(AppPaths.ExecutablePath);
            }
        }
        catch
        {
            // 回退默认图标
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Icon = null;
            _notifyIcon.ContextMenuStrip?.Dispose();
            _notifyIcon.Dispose();
            _ownedIcon?.Dispose();
        }
        catch
        {
            // 忽略释放异常
        }
    }
}
