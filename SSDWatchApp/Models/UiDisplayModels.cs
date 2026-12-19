using System.Windows.Media;

namespace SSDWatch.Models;

/// <summary>
/// 实时活跃进程榜展示模型
/// </summary>
public sealed class ProcessWriteRow
{
    public int Rank { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public decimal IntervalBytes { get; set; }
    public decimal TodayBytes { get; set; }
    public string IntervalText { get; set; } = "0 B";
    public string TodayText { get; set; } = "0 B";
    public bool IsWhitelisted { get; set; }
    public string WhitelistTag => IsWhitelisted ? "白名单" : string.Empty;
    public string ContextMenuWhitelistHeader => IsWhitelisted ? "从白名单移除" : "加入白名单";
}

/// <summary>
/// 物理硬盘健康卡片展示模型
/// </summary>
public sealed class DiskCardViewModel
{
    public int DeviceId { get; set; }
    public string DeviceLabel => $"磁盘 {DeviceId}";
    public string FriendlyName { get; set; } = string.Empty;
    public string InterfaceBadge { get; set; } = string.Empty;
    public string CapacityText { get; set; } = string.Empty;
    public string HealthStatusText { get; set; } = string.Empty;
    public System.Windows.Media.Brush HealthBadgeBackground { get; set; } = System.Windows.Media.Brushes.Transparent;
    public System.Windows.Media.Brush HealthBadgeForeground { get; set; } = System.Windows.Media.Brushes.Gray;

    public string TemperatureText { get; set; } = "未知";
    public System.Windows.Media.Brush TemperatureBrush { get; set; } = System.Windows.Media.Brushes.Gray;

    public string RemainingHealthText { get; set; } = "未知";
    public string WearHintText { get; set; } = string.Empty;
    public double HealthBarPercent { get; set; }
    public System.Windows.Media.Brush HealthBarBrush { get; set; } = System.Windows.Media.Brushes.SeaGreen;

    public string PowerOnHoursText { get; set; } = "-";
    public string TotalWrittenText { get; set; } = "需管理员权限";
    public string SmartSourceHint { get; set; } = string.Empty;
}

/// <summary>
/// 每日统计报表行 & 柱状图条展示模型
/// </summary>
public sealed class DailyReportRow
{
    public string Date { get; set; } = string.Empty;
    public string ShortDate { get; set; } = string.Empty;
    public bool HasData { get; set; }
    public bool HasSmart { get; set; }
    public decimal SmartBytes { get; set; }
    public decimal OsBytes { get; set; }
    public decimal EffectiveBytes { get; set; }
    public int Alerts { get; set; }
    public string TopProcessText { get; set; } = "-";

    public string SmartText { get; set; } = "(无记录)";
    public string OsText { get; set; } = "(无记录)";
    public string EffectiveShortText { get; set; } = string.Empty;
    public string AlertsText => HasData ? Alerts.ToString() : "-";
    public double BarHeight { get; set; }
    public System.Windows.Media.Brush BarBrush { get; set; } = System.Windows.Media.Brushes.CornflowerBlue;
    public string TooltipText { get; set; } = string.Empty;
}

/// <summary>
/// 周期累计写入 Top N 进程展示模型
/// </summary>
public sealed class PeriodProcessRankRow
{
    public int Rank { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public decimal TotalBytes { get; set; }
    public string TotalText { get; set; } = string.Empty;
    public double RatioPercent { get; set; }
    public bool IsWhitelisted { get; set; }
    public string WhitelistTag => IsWhitelisted ? "白名单" : string.Empty;
    public string ContextMenuWhitelistHeader => IsWhitelisted ? "从白名单移除" : "加入白名单";
}

/// <summary>
/// 监控引擎每个采样周期的实时快照
/// </summary>
public sealed class MonitorSnapshot
{
    public bool IsInitialized { get; set; }
    public DateTime Timestamp { get; set; }
    public bool IsRunning { get; set; }
    public bool IsAdmin { get; set; }
    public double CurrentRateMBPerMin { get; set; }
    public double CurrentRateMBPerSec { get; set; }
    public decimal IntervalDiskBytes { get; set; }
    public decimal TodaySmartBytes { get; set; }
    public bool HasTodaySmart { get; set; }
    public decimal TodayOsBytes { get; set; }
    public int TodayAlerts { get; set; }
    public DateTime? LastSavedAt { get; set; }
    public IReadOnlyList<DiskSmartInfo> Disks { get; set; } = Array.Empty<DiskSmartInfo>();
    public IReadOnlyList<ProcessWriteRow> ActiveProcesses { get; set; } = Array.Empty<ProcessWriteRow>();
}
