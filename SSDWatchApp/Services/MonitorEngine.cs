using SSDWatch.Models;

namespace SSDWatch.Services;

public sealed class AlertNotificationEventArgs : EventArgs
{
    public AlertRecord Record { get; init; } = new();
    public string PopupTitle { get; init; } = string.Empty;
    public string PopupBody { get; init; } = string.Empty;
    public bool ShowPopup { get; init; }
}

/// <summary>
/// SSD 写入卫士核心双轨监控引擎：
/// - 物理磁盘底层计数器 + 原生 NVMe/SATA SMART 双轨精准记账
/// - 进程 I/O 合并统计与防误报白名单过滤
/// - 极低自身写盘：内存中累计，按间隔/跨天/报警/退出原子落盘
/// </summary>
public sealed class MonitorEngine : IDisposable
{
    private readonly record struct RollingSample(
        DateTime TimestampUtc,
        decimal DiskBytes,
        Dictionary<string, decimal> ProcessDeltas);

    private readonly ConfigService _configService;
    private readonly StatsRepository _statsRepo;
    private readonly AlertLogService _alertLogService;
    private readonly DiskSmartService _diskSmartService;
    private readonly PerfCounterService _perfService;

    private readonly object _stateLock = new();
    private readonly Queue<RollingSample> _rollingWindow = new();
    private AppConfig _config;
    private HashSet<string> _whitelistSet = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private bool _isInitialized;
    private bool _isRunning = true;
    private bool _isPaused;
    private bool _disposed;

    private string _currentDate = DateTime.Today.ToString("yyyy-MM-dd");
    private List<DiskSmartInfo> _latestSmart = new();
    private Dictionary<string, decimal> _prevDisks = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ProcessRawSample> _prevProcs = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, decimal> _lastIntervalProcs = new(StringComparer.OrdinalIgnoreCase);

    private DateTime _lastSaveTime = DateTime.Now;
    private DateTime _lastSmartTime = DateTime.Now;
    private DateTime _lastAlertTime = DateTime.MinValue;
    private DateTime? _lastSavedAt;

    private double _lastRateMBPerMin;
    private double _lastRateMBPerSec;
    private decimal _lastIntervalDiskBytes;

    public bool IsAdmin { get; }
    public bool IsPaused
    {
        get { lock (_stateLock) return _isPaused; }
    }

    public event EventHandler<MonitorSnapshot>? SnapshotUpdated;
    public event EventHandler<AlertNotificationEventArgs>? AlertTriggered;
    public event EventHandler? ConfigChanged;

    public MonitorEngine(
        ConfigService configService,
        StatsRepository statsRepo,
        AlertLogService alertLogService,
        DiskSmartService diskSmartService,
        PerfCounterService perfService)
    {
        _configService = configService;
        _statsRepo = statsRepo;
        _alertLogService = alertLogService;
        _diskSmartService = diskSmartService;
        _perfService = perfService;
        IsAdmin = PrivilegeHelper.IsAdministrator();

        _config = _configService.LoadOrCreate();
        RebuildWhitelistSet(_config);
    }

    public AppConfig GetConfigSnapshot()
    {
        lock (_stateLock) return _config.Clone();
    }

    public HashSet<string> GetWhitelistSnapshot()
    {
        lock (_stateLock) return new HashSet<string>(_whitelistSet, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<DiskSmartInfo> GetLatestDisks()
    {
        lock (_stateLock) return _latestSmart.ToList();
    }

    public void UpdateConfig(AppConfig newConfig)
    {
        newConfig.Normalize();
        _configService.Save(newConfig);

        lock (_stateLock)
        {
            _config = newConfig.Clone();
            RebuildWhitelistSet(_config);
        }

        ConfigChanged?.Invoke(this, EventArgs.Empty);
        EmitSnapshot();
    }

    public bool ToggleWhitelistProcess(string processName, out bool nowWhitelisted)
    {
        var normalized = AppConfig.NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized))
        {
            nowWhitelisted = false;
            return false;
        }

        AppConfig updated;
        lock (_stateLock)
        {
            updated = _config.Clone();
            var idx = updated.IgnoreProcesses.FindIndex(p => p.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                updated.IgnoreProcesses.RemoveAt(idx);
                nowWhitelisted = false;
            }
            else
            {
                updated.IgnoreProcesses.Add(normalized);
                nowWhitelisted = true;
            }
        }

        UpdateConfig(updated);
        return true;
    }

    public void Start()
    {
        if (_cts != null) return;

        _statsRepo.Load();
        _currentDate = DateTime.Today.ToString("yyyy-MM-dd");

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void SetPaused(bool paused)
    {
        bool changed;
        lock (_stateLock)
        {
            changed = _isPaused != paused;
            _isPaused = paused;
            _isRunning = !paused;
        }

        if (changed && !paused)
        {
            // 恢复监控时重新打基准点，避免把暂停期间的累积一次性算作单周期突发写入
            Task.Run(() =>
            {
                var disks = _perfService.GetPhysicalDiskRawSnapshot();
                var procs = _perfService.GetProcessRawSnapshot();
                lock (_stateLock)
                {
                    _prevDisks = disks;
                    _prevProcs = procs;
                    _rollingWindow.Clear();
                }
                EmitSnapshot();
            });
        }
        else if (changed)
        {
            lock (_stateLock)
            {
                _rollingWindow.Clear();
                _lastRateMBPerMin = 0;
                _lastRateMBPerSec = 0;
                _lastIntervalDiskBytes = 0;
            }
            EmitSnapshot();
        }
    }

    public void SaveNow(bool refreshSmartFirst = true)
    {
        try
        {
            if (refreshSmartFirst)
            {
                var smart = _diskSmartService.GetAllDiskSmartStatus();
                lock (_stateLock)
                {
                    _latestSmart = smart;
                    _lastSmartTime = DateTime.Now;
                }
                _statsRepo.EnsureDayRecord(_currentDate, smart);
            }

            _statsRepo.Save();
            lock (_stateLock)
            {
                _lastSaveTime = DateTime.Now;
                _lastSavedAt = _lastSaveTime;
            }
            EmitSnapshot();
        }
        catch
        {
            // 安全兜底
        }
    }

    public Task RefreshHardwareNowAsync()
    {
        return Task.Run(() =>
        {
            var smart = _diskSmartService.GetAllDiskSmartStatus();
            lock (_stateLock)
            {
                _latestSmart = smart;
                _lastSmartTime = DateTime.Now;
            }
            _statsRepo.EnsureDayRecord(_currentDate, smart);
            EmitSnapshot();
        });
    }

    public ReportSummaryResult BuildReport(int days, int topN)
    {
        List<DiskSmartInfo> smart;
        HashSet<string> wl;
        lock (_stateLock)
        {
            smart = _latestSmart.ToList();
            wl = new HashSet<string>(_whitelistSet, StringComparer.OrdinalIgnoreCase);
        }
        return _statsRepo.BuildReport(days, topN, smart, wl);
    }

    public MonitorSnapshot GetCurrentSnapshot()
    {
        List<DiskSmartInfo> smart;
        HashSet<string> wl;
        int topN;
        bool initialized;
        bool running;
        double rateMin, rateSec;
        decimal intervalDisk;
        DateTime? lastSaved;
        Dictionary<string, decimal> intervalProcs;
        string dateKey;

        lock (_stateLock)
        {
            initialized = _isInitialized;
            smart = _latestSmart.ToList();
            wl = new HashSet<string>(_whitelistSet, StringComparer.OrdinalIgnoreCase);
            topN = _config.TopSuspectCount;
            running = _isRunning;
            rateMin = _lastRateMBPerMin;
            rateSec = _lastRateMBPerSec;
            intervalDisk = _lastIntervalDiskBytes;
            lastSaved = _lastSavedAt;
            intervalProcs = new Dictionary<string, decimal>(_lastIntervalProcs, StringComparer.OrdinalIgnoreCase);
            dateKey = _currentDate;
        }

        var today = _statsRepo.GetTodaySnapshot(dateKey, smart);

        // 合并本周期活跃进程和今日累计进程：优先展示本周期有写入的，再补足今日累计 Top 进程
        var allNames = new HashSet<string>(intervalProcs.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var k in today.TodayProcesses.Keys)
            allNames.Add(k);

        var ranked = allNames
            .Select(name =>
            {
                intervalProcs.TryGetValue(name, out var iv);
                today.TodayProcesses.TryGetValue(name, out var td);
                return new { Name = name, Interval = iv, Today = td };
            })
            .Where(x => x.Interval > 0 || x.Today > 0)
            .OrderByDescending(x => x.Interval)
            .ThenByDescending(x => x.Today)
            .Take(Math.Clamp(topN, 1, 30))
            .Select((x, idx) => new ProcessWriteRow
            {
                Rank = idx + 1,
                ProcessName = x.Name,
                IntervalBytes = x.Interval,
                TodayBytes = x.Today,
                IntervalText = x.Interval > 0 ? "+" + FormatHelper.FormatBytes(x.Interval) : "0 B",
                TodayText = FormatHelper.FormatBytes(x.Today),
                IsWhitelisted = wl.Contains(x.Name)
            })
            .ToList();

        return new MonitorSnapshot
        {
            IsInitialized = initialized,
            Timestamp = DateTime.Now,
            IsRunning = running,
            IsAdmin = IsAdmin,
            CurrentRateMBPerMin = rateMin,
            CurrentRateMBPerSec = rateSec,
            IntervalDiskBytes = intervalDisk,
            TodaySmartBytes = today.TodaySmartBytes,
            HasTodaySmart = today.HasSmart,
            TodayOsBytes = today.TodayOsBytes,
            TodayAlerts = today.TodayAlerts,
            LastSavedAt = lastSaved,
            Disks = smart,
            ActiveProcesses = ranked
        };
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            // 启动初始化：读取硬件 SMART、确保当日记录（无缝衔接昨日终点）并建立首帧计数器基准
            var initSmart = _diskSmartService.GetAllDiskSmartStatus();
            var initDisks = _perfService.GetPhysicalDiskRawSnapshot();
            var initProcs = _perfService.GetProcessRawSnapshot();

            lock (_stateLock)
            {
                _isInitialized = true;
                _latestSmart = initSmart;
                _prevDisks = initDisks;
                _prevProcs = initProcs;
                _lastSmartTime = DateTime.Now;
                _lastSaveTime = DateTime.Now;
            }

            _statsRepo.EnsureDayRecord(_currentDate, initSmart);
            _statsRepo.Save();
            lock (_stateLock) { _lastSavedAt = DateTime.Now; }
            EmitSnapshot();

            var prevSampleTime = DateTime.UtcNow;

            while (!ct.IsCancellationRequested)
            {
                int intervalSec;
                lock (_stateLock) intervalSec = Math.Max(2, _config.PollIntervalSec);

                // 分段休眠（每秒检查一次），以便用户修改采样间隔或退出时快速响应
                for (int waited = 0; waited < intervalSec && !ct.IsCancellationRequested; waited++)
                {
                    await Task.Delay(1000, ct);
                    int latestInterval;
                    lock (_stateLock) latestInterval = Math.Max(2, _config.PollIntervalSec);
                    if (waited + 1 >= latestInterval) break;
                }

                if (ct.IsCancellationRequested) break;

                if (IsPaused)
                {
                    prevSampleTime = DateTime.UtcNow;
                    continue;
                }

                var nowUtc = DateTime.UtcNow;
                double elapsedSec = Math.Max(1.0, (nowUtc - prevSampleTime).TotalSeconds);
                prevSampleTime = nowUtc;

                var now = DateTime.Now;
                var dateKey = now.ToString("yyyy-MM-dd");

                // 1. 跨天自动切账
                if (!string.Equals(dateKey, _currentDate, StringComparison.Ordinal))
                {
                    var rolloverSmart = _diskSmartService.GetAllDiskSmartStatus();
                    _statsRepo.EnsureDayRecord(_currentDate, rolloverSmart);
                    _statsRepo.Save();

                    _currentDate = dateKey;
                    _statsRepo.EnsureDayRecord(_currentDate, rolloverSmart);
                    lock (_stateLock)
                    {
                        _latestSmart = rolloverSmart;
                        _lastSmartTime = now;
                        _lastSaveTime = now;
                        _lastSavedAt = now;
                    }
                }

                // 2. 采集物理磁盘真实写入增量
                var currDisks = _perfService.GetPhysicalDiskRawSnapshot();
                var diskDeltas = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                decimal intervalDiskTotal = 0m;

                Dictionary<string, decimal> prevDisksSnapshot;
                lock (_stateLock) prevDisksSnapshot = _prevDisks;

                foreach (var kv in currDisks)
                {
                    decimal delta = 0m;
                    if (prevDisksSnapshot.TryGetValue(kv.Key, out var prevVal) && kv.Value >= prevVal)
                        delta = kv.Value - prevVal;

                    if (delta > 0m)
                    {
                        diskDeltas[kv.Key] = delta;
                        intervalDiskTotal += delta;
                    }
                }

                // 3. 采集进程 I/O 写入增量（处理 PID 复用回退 + 合并同名进程）
                var currProcs = _perfService.GetProcessRawSnapshot();
                var appDelta = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

                Dictionary<string, ProcessRawSample> prevProcsSnapshot;
                lock (_stateLock) prevProcsSnapshot = _prevProcs;

                foreach (var kv in currProcs)
                {
                    var sample = kv.Value;
                    decimal dBytes;
                    if (prevProcsSnapshot.TryGetValue(kv.Key, out var prevSample))
                    {
                        dBytes = sample.WriteBytes >= prevSample.WriteBytes
                            ? sample.WriteBytes - prevSample.WriteBytes
                            : 0m; // PID 复用或计数器重置
                    }
                    else
                    {
                        // 本周期新出现的进程
                        dBytes = sample.WriteBytes;
                    }

                    if (dBytes > 0m)
                    {
                        appDelta[sample.BaseName] = appDelta.TryGetValue(sample.BaseName, out var acc)
                            ? acc + dBytes
                            : dBytes;
                    }
                }

                // 4. 仅在内存中更新当日统计
                _statsRepo.RecordIntervalWrites(_currentDate, now, diskDeltas, intervalDiskTotal, appDelta);

                double mbThisPeriod = (double)(intervalDiskTotal / FormatHelper.MB);
                double mbPerSec = mbThisPeriod / elapsedSec;

                AppConfig cfg;
                HashSet<string> whitelist;
                double rolling60sMBPerMin;
                decimal rollingDiskBytes;
                Dictionary<string, decimal> rolling60sProcs;
                bool isResumeFromSleep;

                lock (_stateLock)
                {
                    cfg = _config.Clone();
                    whitelist = new HashSet<string>(_whitelistSet, StringComparer.OrdinalIgnoreCase);

                    // 若采样间隔远超正常周期（如系统刚从睡眠/休眠唤醒），正常记账但重置滑动窗口，避免唤醒误报
                    isResumeFromSleep = elapsedSec > Math.Max(cfg.PollIntervalSec * 3.0, 60.0);
                    if (isResumeFromSleep)
                    {
                        _rollingWindow.Clear();
                    }

                    _rollingWindow.Enqueue(new RollingSample(nowUtc, intervalDiskTotal, appDelta));

                    // 保留最近 60 秒内的采样点（始终至少保留最新 1 条）
                    var windowCutoff = nowUtc.AddSeconds(-60.5);
                    while (_rollingWindow.Count > 1 && _rollingWindow.Peek().TimestampUtc < windowCutoff)
                    {
                        _rollingWindow.Dequeue();
                    }

                    rollingDiskBytes = 0m;
                    rolling60sProcs = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in _rollingWindow)
                    {
                        rollingDiskBytes += entry.DiskBytes;
                        foreach (var pkv in entry.ProcessDeltas)
                        {
                            rolling60sProcs[pkv.Key] = rolling60sProcs.TryGetValue(pkv.Key, out var cur)
                                ? cur + pkv.Value
                                : pkv.Value;
                        }
                    }

                    // 正常采样间隔 (<= 60s)：直接取近 60 秒真实累计 MB，彻底消除 10 秒毛刺被 ×6 放大误报；
                    // 若用户将采样间隔设为 > 60s，则按分钟折算以保持公平对比
                    rolling60sMBPerMin = elapsedSec > 60.0 && _rollingWindow.Count == 1
                        ? mbThisPeriod * (60.0 / elapsedSec)
                        : (double)(rollingDiskBytes / FormatHelper.MB);

                    _prevDisks = currDisks;
                    _prevProcs = currProcs;
                    _lastIntervalProcs = appDelta;
                    _lastIntervalDiskBytes = intervalDiskTotal;
                    _lastRateMBPerMin = rolling60sMBPerMin;
                    _lastRateMBPerSec = mbPerSec;
                }

                // 5. 防误报判定：
                //    规则1：近 60 秒真实累计写入 >= 每分钟报警阈值（抓持续高频写入）
                //    规则2：单次采样突发写入 >= 突发报警阈值（抓瞬间大块猛写）
                int topN = Math.Clamp(cfg.TopSuspectCount, 1, 30);
                bool sustainedTriggered = !isResumeFromSleep && (rolling60sMBPerMin >= cfg.AlertWriteMBPerMin);
                bool burstTriggered = !isResumeFromSleep && (mbThisPeriod >= cfg.AlertBurstMB);
                bool triggered = sustainedTriggered || burstTriggered;

                // 持续写入超标时使用近 60 秒累计进程榜；单周期突发时使用本周期进程榜
                bool useRollingSource = sustainedTriggered && !burstTriggered;
                var suspectSource = useRollingSource ? rolling60sProcs : appDelta;
                decimal referenceDiskBytes = useRollingSource ? rollingDiskBytes : intervalDiskTotal;
                var suspects = suspectSource
                    .OrderByDescending(kv => kv.Value)
                    .Take(topN)
                    .ToList();

                string topSuspectName = suspects.Count > 0 ? suspects[0].Key : string.Empty;
                bool isWhitelisted = !string.IsNullOrEmpty(topSuspectName) && whitelist.Contains(topSuspectName);

                if (triggered && !isWhitelisted && (now - _lastAlertTime).TotalSeconds >= cfg.AlertCooldownSec)
                {
                    _lastAlertTime = now;
                    _statsRepo.IncrementAlertCount(_currentDate);

                    var suspectLines = suspects
                        .Select(s => $"{s.Key}: +{FormatHelper.FormatBytes(s.Value)}")
                        .ToList();

                    // 若物理盘真实写入明显高于所有可见进程 I/O 总和，自动在最前方标注未归属的内核/缓存刷盘/VSS/已退出进程写入量
                    decimal totalVisibleProcBytes = suspectSource.Values.Sum();
                    decimal unattributedBytes = referenceDiskBytes - totalVisibleProcBytes;
                    if (unattributedBytes >= 30m * FormatHelper.MB && unattributedBytes >= referenceDiskBytes * 0.30m)
                    {
                        suspectLines.Insert(0, $"内核/缓存刷盘/VSS/已退出进程: 约+{FormatHelper.FormatBytes(unattributedBytes)}");
                    }

                    string suspectSummary = suspectLines.Count > 0
                        ? string.Join("; ", suspectLines)
                        : "系统内核/休眠/更新写入";

                    var alertRecord = _alertLogService.AppendAlert(now, rolling60sMBPerMin, mbThisPeriod, topN, suspectSummary);

                    // 报警时发出提示音（后台线程，不卡界面）
                    if (cfg.EnableSoundAlert)
                    {
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Console.Beep(1000, 200);
                                Console.Beep(1300, 200);
                            }
                            catch { }
                        });
                    }

                    // 报警后顺便刷新 SMART 并原子落盘留证
                    var alertSmart = _diskSmartService.GetAllDiskSmartStatus();
                    _statsRepo.EnsureDayRecord(_currentDate, alertSmart);
                    _statsRepo.Save();
                    lock (_stateLock)
                    {
                        _latestSmart = alertSmart;
                        _lastSmartTime = now;
                        _lastSaveTime = now;
                        _lastSavedAt = now;
                    }

                    string reasonTag = (sustainedTriggered && burstTriggered)
                        ? "持续+突发超标"
                        : sustainedTriggered
                            ? "近60秒持续超标"
                            : "单周期突发超标";

                    var popupLines = suspectLines.Take(4).ToList();
                    var popupBody = $"[{reasonTag}] 近60秒: {rolling60sMBPerMin:N0} MB/分 | 本周期: +{mbThisPeriod:N0} MB\n" +
                                    (popupLines.Count > 0
                                        ? "头号嫌疑:\n" + string.Join("\n", popupLines)
                                        : "头号嫌疑: 系统内核/休眠/更新写入");

                    AlertTriggered?.Invoke(this, new AlertNotificationEventArgs
                    {
                        Record = alertRecord,
                        PopupTitle = "SSD 异常高频写入告警",
                        PopupBody = popupBody,
                        ShowPopup = cfg.EnablePopupAlert
                    });
                }

                // 6. 定期更新硬件 SMART（每 5 分钟）与落盘账本（默认每 15 分钟）
                if ((now - _lastSmartTime).TotalMinutes >= 5)
                {
                    var smartNow = _diskSmartService.GetAllDiskSmartStatus();
                    _statsRepo.EnsureDayRecord(_currentDate, smartNow);
                    lock (_stateLock)
                    {
                        _latestSmart = smartNow;
                        _lastSmartTime = now;
                    }
                }

                if ((now - _lastSaveTime).TotalMinutes >= Math.Max(1, cfg.SaveIntervalMin))
                {
                    _statsRepo.Save();
                    lock (_stateLock)
                    {
                        _lastSaveTime = now;
                        _lastSavedAt = now;
                    }
                }

                EmitSnapshot();
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch
        {
            // 防止未捕获后台异常导致进程崩溃
        }
    }

    private void RebuildWhitelistSet(AppConfig cfg)
    {
        _whitelistSet = new HashSet<string>(
            cfg.IgnoreProcesses.Select(AppConfig.NormalizeProcessName).Where(s => !string.IsNullOrEmpty(s)),
            StringComparer.OrdinalIgnoreCase);
    }

    private void EmitSnapshot()
    {
        try
        {
            SnapshotUpdated?.Invoke(this, GetCurrentSnapshot());
        }
        catch
        {
            // 防止订阅方 UI 异常影响引擎
        }
    }

    public void StopAndSave()
    {
        if (_disposed) return;

        try
        {
            _cts?.Cancel();
            try { _loopTask?.Wait(2500); } catch { }

            // 退出或关机前强制更新最后一次 SMART 并原子落盘
            try
            {
                var finalSmart = _diskSmartService.GetAllDiskSmartStatus();
                _statsRepo.EnsureDayRecord(_currentDate, finalSmart);
            }
            catch { }

            _statsRepo.Save();
        }
        catch
        {
            // 忽略退出时异常
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        StopAndSave();
        _disposed = true;
        _cts?.Dispose();
    }
}
