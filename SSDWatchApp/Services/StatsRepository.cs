using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows.Media;
using SSDWatch.Models;

namespace SSDWatch.Services;

public sealed class ReportSummaryResult
{
    public int RequestedDays { get; set; }
    public int ValidDays { get; set; }
    public decimal TotalEffectiveBytes { get; set; }
    public decimal AvgDailyBytes { get; set; }
    public double EstimatedYearsFor600Tbw { get; set; }
    public List<DailyReportRow> DailyRows { get; set; } = new();
    public List<PeriodProcessRankRow> TopProcesses { get; set; } = new();
}

/// <summary>
/// 轻量级每日写入账本仓库：内存中维护，仅按策略原子落盘，自动保留最近 180 天，完全兼容旧版 JSON 结构
/// </summary>
public sealed class StatsRepository
{
    private const int RetentionDays = 180;
    private const int MaxStoredProcessesPerDay = 30;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly SolidColorBrush BarNormalBrush = CreateFrozenBrush("#3B82F6");
    private static readonly SolidColorBrush BarWarnBrush = CreateFrozenBrush("#F59E0B");
    private static readonly SolidColorBrush BarDangerBrush = CreateFrozenBrush("#EF4444");
    private static readonly SolidColorBrush BarEmptyBrush = CreateFrozenBrush("#263244");

    private readonly object _sync = new();
    private Dictionary<string, DailyStatRecord> _stats = new(StringComparer.Ordinal);

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public void Load()
    {
        lock (_sync)
        {
            _stats = new Dictionary<string, DailyStatRecord>(StringComparer.Ordinal);
            if (!File.Exists(AppPaths.StatsPath))
                return;

            try
            {
                var raw = File.ReadAllText(AppPaths.StatsPath, Encoding.UTF8);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, DailyStatRecord>>(raw, JsonOptions);
                if (parsed != null)
                {
                    foreach (var kv in parsed)
                    {
                        if (kv.Value == null) continue;
                        kv.Value.Date = string.IsNullOrWhiteSpace(kv.Value.Date) ? kv.Key : kv.Value.Date;
                        kv.Value.EnsureDictionaries();
                        _stats[kv.Key] = kv.Value;
                    }
                }
            }
            catch
            {
                // 文件损坏时保底不崩溃
            }
        }
    }

    /// <summary>
    /// 确保当日记录存在，并自动从最近历史日期的 SMART 终点值无缝衔接重启/关机期间的写入
    /// </summary>
    public DailyStatRecord EnsureDayRecord(string dateKey, IReadOnlyList<DiskSmartInfo> smartList)
    {
        lock (_sync)
        {
            if (!_stats.TryGetValue(dateKey, out var day))
            {
                day = new DailyStatRecord
                {
                    Date = dateKey,
                    LastUpdated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                };
                day.EnsureDictionaries();
                _stats[dateKey] = day;
            }
            else
            {
                day.EnsureDictionaries();
            }

            // 查找最近一个历史日期的 SMART 终点值
            Dictionary<string, SmartDiskDailyRecord>? prevSmartMap = null;
            foreach (var prevKey in _stats.Keys.Where(k => string.CompareOrdinal(k, dateKey) < 0).OrderByDescending(k => k, StringComparer.Ordinal))
            {
                var prevDay = _stats[prevKey];
                if (prevDay.SmartDisks != null && prevDay.SmartDisks.Count > 0)
                {
                    prevSmartMap = prevDay.SmartDisks;
                    break;
                }
            }

            foreach (var s in smartList)
            {
                if (!s.SmartAvailable) continue;
                var key = s.LedgerKey;

                if (!day.SmartDisks.TryGetValue(key, out var entry))
                {
                    decimal startBytes = s.TotalWrittenBytes;
                    if (prevSmartMap != null && prevSmartMap.TryGetValue(key, out var prevEntry))
                    {
                        if (prevEntry.LatestBytes > 0 && s.TotalWrittenBytes >= prevEntry.LatestBytes)
                            startBytes = prevEntry.LatestBytes;
                    }

                    day.SmartDisks[key] = new SmartDiskDailyRecord
                    {
                        StartBytes = startBytes,
                        LatestBytes = s.TotalWrittenBytes,
                        DeltaBytes = Math.Max(0m, s.TotalWrittenBytes - startBytes)
                    };
                }
                else
                {
                    if (s.TotalWrittenBytes >= entry.StartBytes)
                    {
                        entry.LatestBytes = s.TotalWrittenBytes;
                        entry.DeltaBytes = s.TotalWrittenBytes - entry.StartBytes;
                    }
                }
            }

            return day;
        }
    }

    public void RecordIntervalWrites(
        string dateKey,
        DateTime now,
        Dictionary<string, decimal> diskDeltas,
        decimal intervalDiskTotal,
        Dictionary<string, decimal> processDeltas)
    {
        lock (_sync)
        {
            if (!_stats.TryGetValue(dateKey, out var day))
            {
                day = new DailyStatRecord { Date = dateKey };
                day.EnsureDictionaries();
                _stats[dateKey] = day;
            }

            foreach (var kv in diskDeltas)
            {
                if (kv.Value <= 0) continue;
                day.OsDisks[kv.Key] = day.OsDisks.TryGetValue(kv.Key, out var cur) ? cur + kv.Value : kv.Value;
            }

            day.OsTotalBytes += intervalDiskTotal;
            day.LastUpdated = now.ToString("yyyy-MM-dd HH:mm:ss");

            foreach (var kv in processDeltas)
            {
                if (kv.Value <= 0) continue;
                day.TopProcesses[kv.Key] = day.TopProcesses.TryGetValue(kv.Key, out var cur) ? cur + kv.Value : kv.Value;
            }
        }
    }

    public int IncrementAlertCount(string dateKey)
    {
        lock (_sync)
        {
            if (_stats.TryGetValue(dateKey, out var day))
            {
                day.AlertCount++;
                return day.AlertCount;
            }
            return 0;
        }
    }

    public (decimal TodaySmartBytes, bool HasSmart, decimal TodayOsBytes, int TodayAlerts, Dictionary<string, decimal> TodayProcesses)
        GetTodaySnapshot(string dateKey, IReadOnlyList<DiskSmartInfo> liveSmartList)
    {
        lock (_sync)
        {
            if (!_stats.TryGetValue(dateKey, out var day))
                return (0m, false, 0m, 0, new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase));

            decimal smartSum = 0m;
            bool hasSmart = false;
            if (day.SmartDisks != null && day.SmartDisks.Count > 0)
            {
                foreach (var kv in day.SmartDisks)
                {
                    decimal delta = kv.Value.DeltaBytes;
                    var live = liveSmartList.FirstOrDefault(d => d.SmartAvailable && d.LedgerKey.Equals(kv.Key, StringComparison.OrdinalIgnoreCase));
                    if (live != null && live.TotalWrittenBytes >= kv.Value.StartBytes)
                        delta = live.TotalWrittenBytes - kv.Value.StartBytes;

                    smartSum += delta;
                    hasSmart = true;
                }
            }

            return (
                smartSum,
                hasSmart,
                day.OsTotalBytes,
                day.AlertCount,
                new Dictionary<string, decimal>(day.TopProcesses ?? new(), StringComparer.OrdinalIgnoreCase)
            );
        }
    }

    /// <summary>
    /// 原子存盘（写临时文件再替换），仅保留最近 180 天与每日 Top 30 进程
    /// </summary>
    public void Save()
    {
        lock (_sync)
        {
            try
            {
                // 裁剪超过 180 天的旧记录
                if (_stats.Count > RetentionDays)
                {
                    var oldKeys = _stats.Keys
                        .OrderBy(k => k, StringComparer.Ordinal)
                        .Take(_stats.Count - RetentionDays)
                        .ToList();
                    foreach (var k in oldKeys)
                        _stats.Remove(k);
                }

                // 每天仅保留前 30 名进程，避免 JSON 膨胀
                foreach (var day in _stats.Values)
                {
                    if (day.TopProcesses != null && day.TopProcesses.Count > MaxStoredProcessesPerDay)
                    {
                        day.TopProcesses = day.TopProcesses
                            .OrderByDescending(kv => kv.Value)
                            .Take(MaxStoredProcessesPerDay)
                            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                    }
                }

                // 按日期有序输出，便于阅读与排错
                var ordered = new SortedDictionary<string, DailyStatRecord>(_stats, StringComparer.Ordinal);
                Directory.CreateDirectory(AppPaths.DataDir);
                var json = JsonSerializer.Serialize(ordered, JsonOptions);
                var tmpPath = AppPaths.StatsPath + ".tmp";
                File.WriteAllText(tmpPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tmpPath, AppPaths.StatsPath, overwrite: true);
            }
            catch
            {
                // 静默兜底，防止磁盘瞬时占用引起崩溃
            }
        }
    }

    /// <summary>
    /// 生成最近 N 天统计报表（纯内存计算，不触发写盘）
    /// </summary>
    public ReportSummaryResult BuildReport(
        int days,
        int topN,
        IReadOnlyList<DiskSmartInfo> liveSmartList,
        HashSet<string> whitelist,
        double maxBarHeightPx = 150.0)
    {
        days = Math.Clamp(days, 1, RetentionDays);
        topN = Math.Clamp(topN, 1, 30);

        var today = DateTime.Today;
        var todayKey = today.ToString("yyyy-MM-dd");
        var rows = new List<DailyReportRow>(days);
        var periodProcs = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        lock (_sync)
        {
            for (int i = days - 1; i >= 0; i--)
            {
                var dt = today.AddDays(-i);
                var dKey = dt.ToString("yyyy-MM-dd");
                bool hasRec = _stats.TryGetValue(dKey, out var rec);

                decimal smartSum = 0m;
                bool hasSmart = false;
                decimal osSum = 0m;
                int alerts = 0;
                string topProcText = "-";

                if (hasRec && rec != null)
                {
                    osSum = rec.OsTotalBytes;
                    alerts = rec.AlertCount;

                    if (rec.SmartDisks != null && rec.SmartDisks.Count > 0)
                    {
                        foreach (var kv in rec.SmartDisks)
                        {
                            decimal delta = kv.Value.DeltaBytes;
                            if (dKey == todayKey)
                            {
                                var live = liveSmartList.FirstOrDefault(d =>
                                    d.SmartAvailable && d.LedgerKey.Equals(kv.Key, StringComparison.OrdinalIgnoreCase));
                                if (live != null && live.TotalWrittenBytes >= kv.Value.StartBytes)
                                    delta = live.TotalWrittenBytes - kv.Value.StartBytes;
                            }
                            smartSum += delta;
                            hasSmart = true;
                        }
                    }

                    if (rec.TopProcesses != null && rec.TopProcesses.Count > 0)
                    {
                        var first = rec.TopProcesses.OrderByDescending(kv => kv.Value).FirstOrDefault();
                        if (!string.IsNullOrEmpty(first.Key))
                            topProcText = $"{first.Key} ({FormatHelper.FormatBytes(first.Value)})";

                        foreach (var kv in rec.TopProcesses)
                        {
                            periodProcs[kv.Key] = periodProcs.TryGetValue(kv.Key, out var cur) ? cur + kv.Value : kv.Value;
                        }
                    }
                }

                decimal effective = (hasSmart && smartSum > 0) ? smartSum : osSum;
                rows.Add(new DailyReportRow
                {
                    Date = dKey,
                    ShortDate = dt.ToString("MM-dd"),
                    HasData = hasRec,
                    HasSmart = hasSmart,
                    SmartBytes = smartSum,
                    OsBytes = osSum,
                    EffectiveBytes = effective,
                    Alerts = alerts,
                    TopProcessText = topProcText,
                    SmartText = hasRec ? (hasSmart ? FormatHelper.FormatBytes(smartSum) : "N/A") : "(无记录)",
                    OsText = hasRec ? FormatHelper.FormatBytes(osSum) : "(无记录)",
                    EffectiveShortText = hasRec ? FormatHelper.FormatBytesCompact(effective) : ""
                });
            }
        }

        decimal maxBytes = rows.Count > 0 ? rows.Max(r => r.EffectiveBytes) : 0m;
        if (maxBytes <= 0) maxBytes = FormatHelper.GB;

        const decimal WarnThreshold = 40m * FormatHelper.GB;
        const decimal DangerThreshold = 100m * FormatHelper.GB;

        foreach (var r in rows)
        {
            if (!r.HasData)
            {
                r.BarHeight = 4;
                r.BarBrush = BarEmptyBrush;
                r.TooltipText = $"{r.Date}\n当日无监控记录";
                continue;
            }

            double ratio = (double)(r.EffectiveBytes / maxBytes);
            r.BarHeight = r.EffectiveBytes > 0 ? Math.Max(6, ratio * maxBarHeightPx) : 4;
            r.BarBrush = r.EffectiveBytes >= DangerThreshold
                ? BarDangerBrush
                : r.EffectiveBytes >= WarnThreshold
                    ? BarWarnBrush
                    : BarNormalBrush;

            r.TooltipText =
                $"日期：{r.Date}\n" +
                $"硬件 SMART 实际写入：{r.SmartText}\n" +
                $"系统物理盘写入：{r.OsText}\n" +
                $"报警次数：{r.Alerts}\n" +
                $"当日头号进程：{r.TopProcessText}";
        }

        int validDays = rows.Count(r => r.HasData);
        decimal totalEffective = rows.Where(r => r.HasData).Sum(r => r.EffectiveBytes);
        decimal avgDaily = validDays > 0 ? totalEffective / validDays : 0m;
        double avgDailyGB = (double)(avgDaily / FormatHelper.GB);
        double years600Tbw = avgDailyGB > 0.01 ? Math.Round((600.0 * 1024.0) / (avgDailyGB * 365.0), 1) : 999.0;

        var topList = periodProcs
            .OrderByDescending(kv => kv.Value)
            .Take(topN)
            .ToList();

        decimal maxProc = topList.Count > 0 ? topList[0].Value : 1m;
        if (maxProc <= 0) maxProc = 1m;

        var procRows = topList.Select((kv, idx) => new PeriodProcessRankRow
        {
            Rank = idx + 1,
            ProcessName = kv.Key,
            TotalBytes = kv.Value,
            TotalText = FormatHelper.FormatBytes(kv.Value),
            RatioPercent = Math.Clamp((double)(kv.Value / maxProc) * 100.0, 2.0, 100.0),
            IsWhitelisted = whitelist.Contains(kv.Key)
        }).ToList();

        return new ReportSummaryResult
        {
            RequestedDays = days,
            ValidDays = validDays,
            TotalEffectiveBytes = totalEffective,
            AvgDailyBytes = avgDaily,
            EstimatedYearsFor600Tbw = years600Tbw,
            DailyRows = rows,
            TopProcesses = procRows
        };
    }
}
