namespace SSDWatch.Models;

/// <summary>
/// 物理硬盘硬件体检信息
/// </summary>
public sealed class DiskSmartInfo
{
    public int DeviceId { get; set; }
    public string FriendlyName { get; set; } = "未知硬盘";
    public string MediaType { get; set; } = "未知";
    public string BusType { get; set; } = "未知";
    public string HealthStatus { get; set; } = "未知";
    public ulong SizeBytes { get; set; }
    public double SizeGB => Math.Round(SizeBytes / 1073741824.0, 0);

    public bool SmartAvailable { get; set; }
    public string SmartSource { get; set; } = "None";
    public decimal TotalWrittenBytes { get; set; }
    public decimal TotalReadBytes { get; set; }
    public int? TemperatureC { get; set; }
    public int? AvailableSpare { get; set; }
    public int? WearPercent { get; set; }
    public ulong? PowerOnHours { get; set; }
    public string? ErrorHint { get; set; }

    /// <summary>
    /// 与旧版脚本一致的磁盘账本键名，保证无缝衔接历史记录
    /// </summary>
    public string LedgerKey => $"Disk{DeviceId} ({FriendlyName})";

    public int? RemainingHealthPercent =>
        WearPercent.HasValue ? Math.Clamp(100 - WearPercent.Value, 0, 100) : null;
}

/// <summary>
/// 历史异常写入报警记录条目
/// </summary>
public sealed class AlertRecord
{
    public string Timestamp { get; set; } = string.Empty;
    public double RateMBPerMin { get; set; }
    public double BurstMB { get; set; }
    public string SuspectsSummary { get; set; } = string.Empty;
    public string RawLine { get; set; } = string.Empty;

    public string RateText => RateMBPerMin > 0 ? $"{RateMBPerMin:N1} MB/分" : "-";
    public string BurstText => BurstMB > 0 ? $"+{BurstMB:N1} MB" : "-";
}
