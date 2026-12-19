using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SSDWatch.Models;
using SSDWatch.Services;

namespace SSDWatch.Views;

public partial class SettingsView : System.Windows.Controls.UserControl
{
    private static readonly SolidColorBrush BrushSuccessSoft = Freeze("#064E3B");
    private static readonly SolidColorBrush BrushSuccessBorder = Freeze("#065F46");
    private static readonly SolidColorBrush BrushSuccessText = Freeze("#6EE7B7");
    private static readonly SolidColorBrush BrushNeutralSoft = Freeze("#1E293B");
    private static readonly SolidColorBrush BrushNeutralBorder = Freeze("#334155");
    private static readonly SolidColorBrush BrushNeutralText = Freeze("#94A3B8");

    private readonly ObservableCollection<string> _whitelistItems = new();
    private bool _suppressAutoStartEvent;

    public event EventHandler<AppConfig>? SaveConfigRequested;
    public event EventHandler<string>? StatusToastRequested;
    public event EventHandler? TestAlertRequested;

    public SettingsView()
    {
        InitializeComponent();
        WhitelistItemsControl.ItemsSource = _whitelistItems;
    }

    private static SolidColorBrush Freeze(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public void LoadFromConfig(AppConfig config)
    {
        AlertWriteMBPerMinBox.Text = config.AlertWriteMBPerMin.ToString("0.#", CultureInfo.InvariantCulture);
        AlertBurstMBBox.Text = config.AlertBurstMB.ToString("0.#", CultureInfo.InvariantCulture);
        AlertCooldownSecBox.Text = config.AlertCooldownSec.ToString(CultureInfo.InvariantCulture);
        PollIntervalSecBox.Text = config.PollIntervalSec.ToString(CultureInfo.InvariantCulture);
        TopSuspectCountBox.Text = config.TopSuspectCount.ToString(CultureInfo.InvariantCulture);

        DefaultReportDaysBox.Text = config.DefaultReportDays.ToString(CultureInfo.InvariantCulture);
        SaveIntervalMinBox.Text = config.SaveIntervalMin.ToString(CultureInfo.InvariantCulture);

        EnablePopupAlertToggle.IsChecked = config.EnablePopupAlert;
        EnableSoundAlertToggle.IsChecked = config.EnableSoundAlert;
        MinimizeToTrayToggle.IsChecked = config.MinimizeToTrayOnClose;

        _whitelistItems.Clear();
        foreach (var item in config.IgnoreProcesses)
            _whitelistItems.Add(item);

        UpdateEmptyWhitelistHint();
    }

    public async void RefreshAutoStartStatusAsync()
    {
        AutoStartToggle.IsEnabled = false;
        bool enabled = await Task.Run(StartupTaskService.IsEnabled);
        ApplyAutoStartUiState(enabled);
        AutoStartToggle.IsEnabled = true;
    }

    private void ApplyAutoStartUiState(bool enabled)
    {
        _suppressAutoStartEvent = true;
        AutoStartToggle.IsChecked = enabled;
        _suppressAutoStartEvent = false;

        if (enabled)
        {
            AutoStartBadge.Background = BrushSuccessSoft;
            AutoStartBadge.BorderBrush = BrushSuccessBorder;
            AutoStartStatusText.Text = "已启用";
            AutoStartStatusText.Foreground = BrushSuccessText;
        }
        else
        {
            AutoStartBadge.Background = BrushNeutralSoft;
            AutoStartBadge.BorderBrush = BrushNeutralBorder;
            AutoStartStatusText.Text = "未启用";
            AutoStartStatusText.Foreground = BrushNeutralText;
        }
    }

    private async void AutoStartToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressAutoStartEvent) return;

        bool targetEnable = AutoStartToggle.IsChecked == true;
        AutoStartToggle.IsEnabled = false;
        AutoStartStatusText.Text = targetEnable ? "正在注册..." : "正在移除...";

        var (ok, msg, actualState) = await Task.Run(() =>
        {
            bool res = targetEnable
                ? StartupTaskService.Enable(out string m)
                : StartupTaskService.Disable(out m);
            bool state = StartupTaskService.IsEnabled();
            return (res, m, state);
        });

        ApplyAutoStartUiState(actualState);
        AutoStartToggle.IsEnabled = true;

        if (ok)
        {
            StatusToastRequested?.Invoke(this, msg);
        }
        else
        {
            System.Windows.MessageBox.Show(msg, "开机自启设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AddWhitelistButton_Click(object sender, RoutedEventArgs e) => TryAddWhitelistEntry();

    private void NewWhitelistBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter) TryAddWhitelistEntry();
    }

    private void TryAddWhitelistEntry()
    {
        var name = AppConfig.NormalizeProcessName(NewWhitelistBox.Text);
        if (string.IsNullOrEmpty(name)) return;

        if (!_whitelistItems.Any(p => p.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            _whitelistItems.Add(name);
            UpdateEmptyWhitelistHint();
        }
        NewWhitelistBox.Clear();
    }

    private void RemoveWhitelistItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string name)
        {
            _whitelistItems.Remove(name);
            UpdateEmptyWhitelistHint();
        }
    }

    private void UpdateEmptyWhitelistHint()
    {
        EmptyWhitelistHint.Visibility = _whitelistItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(AlertWriteMBPerMinBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double rateMin) || rateMin < 10)
        {
            ShowValidationError("「每分钟报警写入阈值」请输入不小于 10 的有效数字。");
            return;
        }
        if (!double.TryParse(AlertBurstMBBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double burstMb) || burstMb < 10)
        {
            ShowValidationError("「单次采样突发报警阈值」请输入不小于 10 的有效数字。");
            return;
        }
        if (!int.TryParse(AlertCooldownSecBox.Text.Trim(), out int cooldownSec) || cooldownSec < 5)
        {
            ShowValidationError("「两次报警冷却间隔」请输入不小于 5 的整数。");
            return;
        }
        if (!int.TryParse(PollIntervalSecBox.Text.Trim(), out int pollSec) || pollSec < 2 || pollSec > 300)
        {
            ShowValidationError("「监控采样间隔」请输入 2 ~ 300 之间的整数。");
            return;
        }
        if (!int.TryParse(TopSuspectCountBox.Text.Trim(), out int topCount) || topCount < 1 || topCount > 30)
        {
            ShowValidationError("「嫌疑进程显示数量」请输入 1 ~ 30 之间的整数。");
            return;
        }
        if (!int.TryParse(DefaultReportDaysBox.Text.Trim(), out int reportDays) || reportDays < 1 || reportDays > 180)
        {
            ShowValidationError("「历史报表默认统计天数」请输入 1 ~ 180 之间的整数。");
            return;
        }
        if (!int.TryParse(SaveIntervalMinBox.Text.Trim(), out int saveMin) || saveMin < 1 || saveMin > 180)
        {
            ShowValidationError("「账本自动存盘间隔」请输入 1 ~ 180 之间的整数。");
            return;
        }

        // 若输入框内还有未点添加的白名单文本，贴心顺带加入
        if (!string.IsNullOrWhiteSpace(NewWhitelistBox.Text))
            TryAddWhitelistEntry();

        var cfg = new AppConfig
        {
            AlertWriteMBPerMin = rateMin,
            AlertBurstMB = burstMb,
            AlertCooldownSec = cooldownSec,
            PollIntervalSec = pollSec,
            TopSuspectCount = topCount,
            DefaultReportDays = reportDays,
            SaveIntervalMin = saveMin,
            EnablePopupAlert = EnablePopupAlertToggle.IsChecked == true,
            EnableSoundAlert = EnableSoundAlertToggle.IsChecked == true,
            MinimizeToTrayOnClose = MinimizeToTrayToggle.IsChecked == true,
            IgnoreProcesses = _whitelistItems.ToList()
        };

        cfg.Normalize();
        LoadFromConfig(cfg);
        SaveConfigRequested?.Invoke(this, cfg);
    }

    private void TestAlertButton_Click(object sender, RoutedEventArgs e)
        => TestAlertRequested?.Invoke(this, EventArgs.Empty);

    private void ResetDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        var result = System.Windows.MessageBox.Show(
            "确定要恢复所有参数与白名单为默认设置并立即生效吗？\n（不会影响开机自启状态和历史统计账本）",
            "恢复默认设置",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        var def = AppConfig.CreateDefault();
        LoadFromConfig(def);
        SaveConfigRequested?.Invoke(this, def);
    }

    private static void ShowValidationError(string message)
    {
        System.Windows.MessageBox.Show(message, "参数校验提示", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
