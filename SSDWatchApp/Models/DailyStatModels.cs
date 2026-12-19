using System.Text.Json.Serialization;

namespace SSDWatch.Models;

/// <summary>
/// 每日硬件 SMART 单盘增量记录（与旧版 daily_ssd_stats.json 完全兼容）
/// </summary>
public sealed class SmartDiskDailyRecord
{
    [JsonPropertyName("start_bytes")]
    public decimal StartBytes { get; set; }

    [JsonPropertyName("latest_bytes")]
    public decimal LatestBytes { get; set; }

    [JsonPropertyName("delta_bytes")]
    public decimal DeltaBytes { get; set; }
}

/// <summary>
/// 单日统计记录（与旧版 daily_ssd_stats.json 字段结构完全一致）
/// </summary>
public sealed class DailyStatRecord
{
    [JsonPropertyName("date")]
    public string Date { get; set; } = string.Empty;

    [JsonPropertyName("os_total_bytes")]
    public decimal OsTotalBytes { get; set; }

    [JsonPropertyName("os_disks")]
    public Dictionary<string, decimal> OsDisks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("smart_disks")]
    public Dictionary<string, SmartDiskDailyRecord> SmartDisks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("top_processes")]
    public Dictionary<string, decimal> TopProcesses { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("alert_count")]
    public int AlertCount { get; set; }

    [JsonPropertyName("last_updated")]
    public string LastUpdated { get; set; } = string.Empty;

    public void EnsureDictionaries()
    {
        OsDisks ??= new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        SmartDisks ??= new Dictionary<string, SmartDiskDailyRecord>(StringComparer.OrdinalIgnoreCase);
        TopProcesses ??= new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
    }
}
