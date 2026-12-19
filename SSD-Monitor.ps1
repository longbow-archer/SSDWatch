#Requires -Version 5.1
<#
.SYNOPSIS
    Windows 10 固态硬盘实时写入监控与每日消耗记账脚本
.EXAMPLE
    .\SSD-Monitor.ps1
    .\SSD-Monitor.ps1 -AlertMBPerMin 200 -TopSuspects 8
    .\SSD-Monitor.ps1 -Silent
#>
param(
    [switch]$Silent,                # 静默模式（不刷控制台输出，适合开机后台常驻）
    [int]$AlertMBPerMin = 0,        # 可选：临时覆盖 config.json 的每分钟报警写入量(MB)
    [int]$TopSuspects = 0,          # 可选：临时覆盖 config.json 的嫌疑进程显示数量
    [string]$DataDir = $PSScriptRoot
)

. (Join-Path $PSScriptRoot "SSD-SmartHelper.ps1")

$ConfigPath = Join-Path $DataDir "config.json"
$StatsPath  = Join-Path $DataDir "daily_ssd_stats.json"
$AlertLog   = Join-Path $DataDir "alerts.log"

$cfg = Load-OrCreateConfig -ConfigPath $ConfigPath
if ($AlertMBPerMin -gt 0) { $cfg.AlertWriteMBPerMin = $AlertMBPerMin }
if ($TopSuspects -gt 0)   { $cfg.TopSuspectCount    = $TopSuspects }

# 初始化 WinForms 托盘图标（Win10 LTSC 2021 100% 稳定弹窗）
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$notifyIcon = New-Object System.Windows.Forms.NotifyIcon
$notifyIcon.Icon = [System.Drawing.SystemIcons]::Shield
$notifyIcon.Text = "SSD 写入看门狗运行中"
$notifyIcon.Visible = $true

function Send-WinAlert {
    param([string]$Title, [string]$Body, [bool]$Popup, [bool]$Sound)
    if ($Sound) {
        try { [console]::Beep(1000, 220); [console]::Beep(1300, 220) } catch {}
    }
    if ($Popup) {
        try {
            $notifyIcon.BalloonTipIcon  = [System.Windows.Forms.ToolTipIcon]::Warning
            $notifyIcon.BalloonTipTitle = $Title
            $notifyIcon.BalloonTipText  = $Body
            $notifyIcon.ShowBalloonTip(10000)
        } catch {}
    }
}

function Load-DailyStats {
    if (-not (Test-Path $StatsPath)) { return @{} }
    try {
        $obj = Get-Content -Path $StatsPath -Raw -Encoding UTF8 | ConvertFrom-Json | ConvertTo-DeepHashtable
        if ($obj -is [hashtable]) { return $obj }
    } catch {}
    return @{}
}

function Save-DailyStats {
    param([hashtable]$Stats)
    try {
        # 只保留最近 180 天，防止账本无限膨胀
        $sortedKeys = $Stats.Keys | Sort-Object
        if ($sortedKeys.Count -gt 180) {
            $toRemove = $sortedKeys | Select-Object -First ($sortedKeys.Count - 180)
            foreach ($k in $toRemove) { $Stats.Remove($k) }
        }
        $tmpPath = "$StatsPath.tmp"
        $Stats | ConvertTo-Json -Depth 6 | Set-Content -Path $tmpPath -Encoding UTF8
        Move-Item -Path $tmpPath -Destination $StatsPath -Force
    } catch {}
}

function Ensure-DayRecord {
    param([hashtable]$Stats, [string]$DateKey, $SmartList)
    if (-not $Stats.ContainsKey($DateKey)) {
        $Stats[$DateKey] = @{
            date             = $DateKey
            os_total_bytes   = [decimal]0
            os_disks         = @{}
            smart_disks      = @{}
            top_processes    = @{}
            alert_count      = 0
            last_updated     = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss")
        }
    }
    $day = $Stats[$DateKey]

    # 查找最近一个历史日期的 SMART 终点值，无缝衔接关机/重启期间的写入
    $prevDates = $Stats.Keys | Where-Object { $_ -lt $DateKey } | Sort-Object -Descending
    $prevSmartMap = @{}
    foreach ($pd in $prevDates) {
        if ($Stats[$pd].smart_disks -and $Stats[$pd].smart_disks.Count -gt 0) {
            $prevSmartMap = $Stats[$pd].smart_disks
            break
        }
    }

    foreach ($s in $SmartList) {
        if (-not $s.SmartAvailable) { continue }
        $key = "Disk$($s.DeviceId) ($($s.FriendlyName))"
        if (-not $day.smart_disks.ContainsKey($key)) {
            $startBytes = $s.TotalWrittenBytes
            if ($prevSmartMap.ContainsKey($key)) {
                $prevLatest = [decimal]$prevSmartMap[$key].latest_bytes
                if ($prevLatest -gt 0 -and $s.TotalWrittenBytes -ge $prevLatest) {
                    $startBytes = $prevLatest
                }
            }
            $day.smart_disks[$key] = @{
                start_bytes  = $startBytes
                latest_bytes = $s.TotalWrittenBytes
                delta_bytes  = ($s.TotalWrittenBytes - $startBytes)
            }
        } else {
            $entry = $day.smart_disks[$key]
            if ($s.TotalWrittenBytes -ge [decimal]$entry.start_bytes) {
                $entry.latest_bytes = $s.TotalWrittenBytes
                $entry.delta_bytes  = ($s.TotalWrittenBytes - [decimal]$entry.start_bytes)
            }
        }
    }
    return $day
}

function Get-PhysicalDiskRawSnapshot {
    $map = @{}
    $rows = Get-CimInstance -ClassName Win32_PerfRawData_PerfDisk_PhysicalDisk -ErrorAction SilentlyContinue
    foreach ($r in $rows) {
        if ($r.Name -eq "_Total") { continue }
        $map[$r.Name] = [decimal]$r.DiskWriteBytesPersec
    }
    return $map
}

function Get-ProcessRawSnapshot {
    $map = @{}
    $rows = Get-CimInstance -ClassName Win32_PerfRawData_PerfProc_Process -ErrorAction SilentlyContinue
    foreach ($r in $rows) {
        if ($r.Name -eq "_Total" -or $r.Name -eq "Idle") { continue }
        $baseName = ($r.Name -replace '#\d+$', '')
        $pidKey = "$($r.IDProcess)|$baseName"
        $map[$pidKey] = @{
            Name  = $baseName
            Bytes = [decimal]$r.IOWriteBytesPersec
        }
    }
    return $map
}

# ================= 主监控循环 =================
$isAdmin = Test-IsAdmin
$stats   = Load-DailyStats
$smartNow = Get-AllDiskSmartStatus
$currentDate = (Get-Date).ToString("yyyy-MM-dd")
$todayRec = Ensure-DayRecord -Stats $stats -DateKey $currentDate -SmartList $smartNow
Save-DailyStats -Stats $stats

if (-not $Silent) {
    Write-Host "==================================================================" -ForegroundColor Cyan
    Write-Host "  Win10 SSD 写入看门狗已启动  |  管理员权限: $(if($isAdmin){'是 (已开启原生NVMe SMART)'}else{'否 (仅OS物理盘统计)'})" -ForegroundColor Cyan
    Write-Host "  报警阈值: >= $($cfg.AlertWriteMBPerMin) MB/分 或 单周期 >= $($cfg.AlertBurstMB) MB | 嫌疑进程Top: $($cfg.TopSuspectCount)" -ForegroundColor Gray
    Write-Host "  配置文件: $ConfigPath (修改后1分钟内自动热生效，按 Ctrl+C 安全退出)" -ForegroundColor Gray
    Write-Host "==================================================================" -ForegroundColor Cyan
}

$prevDisks  = Get-PhysicalDiskRawSnapshot
$prevProcs  = Get-ProcessRawSnapshot
$lastSave   = Get-Date
$lastSmart  = Get-Date
$lastCfgChk = Get-Date
$lastAlert  = (Get-Date).AddDays(-1)
$cfgMtime   = (Get-Item $ConfigPath).LastWriteTime

try {
    while ($true) {
        $interval = [math]::Max(2, [int]$cfg.PollIntervalSec)
        Start-Sleep -Seconds $interval
        $now = Get-Date
        $dateKey = $now.ToString("yyyy-MM-dd")

        # 1. 热重载 config.json（每 60 秒检查一次文件修改时间）
        if (($now - $lastCfgChk).TotalSeconds -ge 60) {
            $lastCfgChk = $now
            $curMtime = (Get-Item $ConfigPath -ErrorAction SilentlyContinue).LastWriteTime
            if ($curMtime -and $curMtime -ne $cfgMtime) {
                $cfgMtime = $curMtime
                $cfg = Load-OrCreateConfig -ConfigPath $ConfigPath
                if ($AlertMBPerMin -gt 0) { $cfg.AlertWriteMBPerMin = $AlertMBPerMin }
                if ($TopSuspects -gt 0)   { $cfg.TopSuspectCount    = $TopSuspects }
                if (-not $Silent) {
                    Write-Host "[$($now.ToString('HH:mm:ss'))] 检测到 config.json 更新：阈值=$($cfg.AlertWriteMBPerMin)MB/分, 突发=$($cfg.AlertBurstMB)MB, Top=$($cfg.TopSuspectCount)" -ForegroundColor Yellow
                }
            }
        }

        # 2. 跨天自动切账
        if ($dateKey -ne $currentDate) {
            $smartNow = Get-AllDiskSmartStatus
            [void](Ensure-DayRecord -Stats $stats -DateKey $currentDate -SmartList $smartNow)
            Save-DailyStats -Stats $stats
            $currentDate = $dateKey
            $todayRec = Ensure-DayRecord -Stats $stats -DateKey $currentDate -SmartList $smartNow
        }

        # 3. 计算物理磁盘真实写入增量
        $currDisks = Get-PhysicalDiskRawSnapshot
        $intervalDiskTotal = [decimal]0
        foreach ($dk in $currDisks.Keys) {
            $delta = [decimal]0
            if ($prevDisks.ContainsKey($dk) -and $currDisks[$dk] -ge $prevDisks[$dk]) {
                $delta = $currDisks[$dk] - $prevDisks[$dk]
            }
            if ($delta -gt 0) {
                $intervalDiskTotal += $delta
                if (-not $todayRec.os_disks.ContainsKey($dk)) { $todayRec.os_disks[$dk] = [decimal]0 }
                $todayRec.os_disks[$dk] = [decimal]$todayRec.os_disks[$dk] + $delta
            }
        }
        $prevDisks = $currDisks
        $todayRec.os_total_bytes = [decimal]$todayRec.os_total_bytes + $intervalDiskTotal
        $todayRec.last_updated   = $now.ToString("yyyy-MM-dd HH:mm:ss")

        # 4. 计算各应用进程组写入增量
        $currProcs = Get-ProcessRawSnapshot
        $appDelta = @{}
        foreach ($pk in $currProcs.Keys) {
            $name = $currProcs[$pk].Name
            $curB = $currProcs[$pk].Bytes
            $dBytes = if ($prevProcs.ContainsKey($pk) -and $curB -ge $prevProcs[$pk].Bytes) {
                $curB - $prevProcs[$pk].Bytes
            } elseif (-not $prevProcs.ContainsKey($pk)) {
                $curB
            } else {
                [decimal]0
            }

            if ($dBytes -gt 0) {
                if (-not $appDelta.ContainsKey($name)) { $appDelta[$name] = [decimal]0 }
                $appDelta[$name] += $dBytes
                if (-not $todayRec.top_processes.ContainsKey($name)) { $todayRec.top_processes[$name] = [decimal]0 }
                $todayRec.top_processes[$name] = [decimal]$todayRec.top_processes[$name] + $dBytes
            }
        }
        $prevProcs = $currProcs

        # 5. 折算速率并判断是否触发报警
        $mbThisPeriod = [double]($intervalDiskTotal / 1MB)
        $mbPerMin     = $mbThisPeriod * (60.0 / $interval)
        $topN         = [math]::Max(1, [int]$cfg.TopSuspectCount)
        $suspects     = $appDelta.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First $topN

        # 过滤白名单：如果头号嫌疑人在白名单中，则跳过弹窗打扰
        $ignoreList = @($cfg.IgnoreProcesses | ForEach-Object { $_.ToLower() })
        $topSuspectName = if ($suspects) { ($suspects | Select-Object -First 1).Key.ToLower() } else { "" }
        $isWhitelisted  = ($topSuspectName -ne "" -and $ignoreList -contains $topSuspectName)

        $triggered = ($mbPerMin -ge [double]$cfg.AlertWriteMBPerMin) -or ($mbThisPeriod -ge [double]$cfg.AlertBurstMB)

        if ($triggered -and -not $isWhitelisted) {
            if (($now - $lastAlert).TotalSeconds -ge [double]$cfg.AlertCooldownSec) {
                $lastAlert = $now
                $todayRec.alert_count = [int]$todayRec.alert_count + 1

                $suspectLines = @()
                foreach ($s in $suspects) {
                    $suspectLines += "$($s.Key): +$(Format-ByteSize $s.Value)"
                }
                $suspectSummary = if ($suspectLines.Count -gt 0) { $suspectLines -join "; " } else { "系统内核/休眠/更新写入" }

                $logLine = "[$($now.ToString('yyyy-MM-dd HH:mm:ss'))] 异常写入! 物理盘=$([math]::Round($mbPerMin,1)) MB/分 (本周期+$([math]::Round($mbThisPeriod,1)) MB) | Top$topN 嫌疑: $suspectSummary"
                Add-Content -Path $AlertLog -Value $logLine -Encoding UTF8

                $popupBody = ("物理盘速率: {0:N0} MB/分 (本周期 +{1:N0} MB)`n头号嫌疑:`n{2}" -f $mbPerMin, $mbThisPeriod, ($suspectLines -join "`n"))
                Send-WinAlert -Title "⚠️ SSD 异常高频写入告警" -Body $popupBody -Popup ([bool]$cfg.EnablePopupAlert) -Sound ([bool]$cfg.EnableSoundAlert)

                if (-not $Silent) {
                    Write-Host "`n$logLine" -ForegroundColor Red
                }
                # 报警后顺便更新 SMART 并落盘留证
                $smartNow = Get-AllDiskSmartStatus
                $todayRec = Ensure-DayRecord -Stats $stats -DateKey $currentDate -SmartList $smartNow
                Save-DailyStats -Stats $stats
                $lastSave  = $now
                $lastSmart = $now
            }
        } elseif (-not $Silent) {
            $brief = ($suspects | Select-Object -First 3 | ForEach-Object { "$($_.Key):$(Format-ByteSize $_.Value)" }) -join ", "
            if (-not $brief) { $brief = "空闲" }
            Write-Host ("[{0}] 物理盘 +{1,-9} ({2,5:N0} MB/分) | 今日累计: {3,-9} | 活跃: {4}" -f `
                $now.ToString("HH:mm:ss"), (Format-ByteSize $intervalDiskTotal), $mbPerMin, (Format-ByteSize $todayRec.os_total_bytes), $brief)
        }

        # 6. 定期更新硬件 SMART（每 5 分钟）与落盘账本（默认每 15 分钟）
        if (($now - $lastSmart).TotalMinutes -ge 5) {
            $lastSmart = $now
            $smartNow = Get-AllDiskSmartStatus
            $todayRec = Ensure-DayRecord -Stats $stats -DateKey $currentDate -SmartList $smartNow
        }

        if (($now - $lastSave).TotalMinutes -ge [math]::Max(1, [int]$cfg.SaveIntervalMin)) {
            $lastSave = $now
            # 每天仅保留前 30 名进程，避免 JSON 冗余
            if ($todayRec.top_processes.Count -gt 30) {
                $keep = @{}
                $todayRec.top_processes.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 30 | ForEach-Object {
                    $keep[$_.Key] = $_.Value
                }
                $todayRec.top_processes = $keep
            }
            Save-DailyStats -Stats $stats
        }
    }
} finally {
    # 安全退出时强制更新最后一次 SMART 并存盘，清理托盘图标
    try {
        $smartNow = Get-AllDiskSmartStatus
        [void](Ensure-DayRecord -Stats $stats -DateKey $currentDate -SmartList $smartNow)
        Save-DailyStats -Stats $stats
    } catch {}
    $notifyIcon.Visible = $false
    $notifyIcon.Dispose()
    if (-not $Silent) { Write-Host "`n监控已安全停止，今日数据已保存。" -ForegroundColor Green }
}