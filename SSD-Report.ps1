#Requires -Version 5.1
<#
.SYNOPSIS
    统计并显示最近 N 天固态硬盘每天的实际写入量与嫌疑软件排行
.EXAMPLE
    .\SSD-Report.ps1                 # 默认统计最近 5 天（可在 config.json 修改）
    .\SSD-Report.ps1 -Days 7         # 统计最近 7 天
    .\SSD-Report.ps1 -Days 14 -Top 10
#>
param(
    [int]$Days = 0,
    [int]$Top = 0,
    [switch]$Interactive,
    [string]$DataDir = $PSScriptRoot
)

. (Join-Path $PSScriptRoot "SSD-SmartHelper.ps1")

$ConfigPath = Join-Path $DataDir "config.json"
$StatsPath  = Join-Path $DataDir "daily_ssd_stats.json"
$cfg = Load-OrCreateConfig -ConfigPath $ConfigPath

if ($Days -le 0) { $Days = [int]$cfg.DefaultReportDays }
if ($Top  -le 0) { $Top  = [int]$cfg.TopSuspectCount }

if ($Interactive) {
    $inDays = Read-Host "请输入要统计最近几天 (直接回车默认 $Days 天)"
    if ($inDays -match '^\d+$' -and [int]$inDays -gt 0) { $Days = [int]$inDays }
}

Clear-Host
Write-Host "================================================================================" -ForegroundColor Cyan
Write-Host "                 固态硬盘 (SSD) 健康状态 & 最近 $Days 天写入统计报表" -ForegroundColor Cyan
Write-Host "                 生成时间: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')   管理员权限: $(if(Test-IsAdmin){'是'}else{'否'})" -ForegroundColor Gray
Write-Host "================================================================================" -ForegroundColor Cyan

# ---------- 1. 硬件实时体检面板 ----------
Write-Host "`n[1] 物理硬盘实时硬件状态" -ForegroundColor Yellow
$smartList = Get-AllDiskSmartStatus
if (-not (Test-IsAdmin)) {
    Write-Host "    提示：以管理员身份运行可直读 NVMe 原生 SMART 总写入量(TBW)、温度和健康度。" -ForegroundColor DarkYellow
}
foreach ($d in $smartList) {
    $healthLife = if ($null -ne $d.WearPercent) { "$([math]::Max(0, 100 - $d.WearPercent))% (已损耗 $($d.WearPercent)%)" } else { "未知" }
    $tempStr    = if ($null -ne $d.TemperatureC) { "$($d.TemperatureC)°C" } else { "未知" }
    $tbwStr     = if ($d.SmartAvailable) { Format-ByteSize $d.TotalWrittenBytes } else { "需管理员/SMART支持" }
    $pohStr     = if ($null -ne $d.PowerOnHours) { "$($d.PowerOnHours) 小时" } else { "-" }

    Write-Host ("  Disk {0} | {1} [{2}/{3}, {4}GB]" -f $d.DeviceId, $d.FriendlyName, $d.MediaType, $d.BusType, $d.SizeGB) -ForegroundColor White
    Write-Host ("         健康度: {0,-22} | 温度: {1,-6} | 累计总写入: {2,-12} | 通电: {3}" -f $healthLife, $tempStr, $tbwStr, $pohStr) -ForegroundColor Gray
}

# ---------- 2. 读取每日历史账本 ----------
Write-Host "`n[2] 最近 $Days 天每日实际写入量统计" -ForegroundColor Yellow
if (-not (Test-Path $StatsPath)) {
    Write-Host "  尚未找到历史记录文件 ($StatsPath)。" -ForegroundColor Red
    Write-Host "  请先运行 SSD-Monitor.ps1 开始记录，之后即可随时查看最近 $Days 天报表！" -ForegroundColor Gray
    if ($Interactive) { Read-Host "`n按回车退出" }
    exit
}

$stats = Get-Content -Path $StatsPath -Raw -Encoding UTF8 | ConvertFrom-Json | ConvertTo-DeepHashtable

# 把今日此刻最新的 SMART 值也临时合入展示（不改原文件，保证看到的是此刻最新数）
$todayKey = (Get-Date).ToString("yyyy-MM-dd")
$rows = @()
$periodProcs = @{}

for ($i = $Days - 1; $i -ge 0; $i--) {
    $dKey = (Get-Date).AddDays(-$i).ToString("yyyy-MM-dd")
    $rec = if ($stats.ContainsKey($dKey)) { $stats[$dKey] } else { $null }

    $smartSum = [decimal]0
    $hasSmart = $false
    $osSum    = [decimal]0
    $alerts   = 0
    $topProc  = "-"

    if ($rec) {
        $osSum  = [decimal]$rec.os_total_bytes
        $alerts = [int]$rec.alert_count

        if ($rec.smart_disks -and $rec.smart_disks.Count -gt 0) {
            foreach ($sk in $rec.smart_disks.Keys) {
                $sd = $rec.smart_disks[$sk]
                $delta = [decimal]$sd.delta_bytes
                # 如果是今天且当前读到了更新的 SMART，实时补算差值
                if ($dKey -eq $todayKey) {
                    $liveMatch = $smartList | Where-Object { $_.SmartAvailable -and ("Disk$($_.DeviceId) ($($_.FriendlyName))" -eq $sk) } | Select-Object -First 1
                    if ($liveMatch -and $liveMatch.TotalWrittenBytes -ge [decimal]$sd.start_bytes) {
                        $delta = $liveMatch.TotalWrittenBytes - [decimal]$sd.start_bytes
                    }
                }
                $smartSum += $delta
                $hasSmart = $true
            }
        }

        if ($rec.top_processes -and $rec.top_processes.Count -gt 0) {
            $firstP = $rec.top_processes.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 1
            if ($firstP) { $topProc = "$($firstP.Key) ($(Format-ByteSize $firstP.Value))" }
            foreach ($kv in $rec.top_processes.GetEnumerator()) {
                if (-not $periodProcs.ContainsKey($kv.Key)) { $periodProcs[$kv.Key] = [decimal]0 }
                $periodProcs[$kv.Key] += [decimal]$kv.Value
            }
        }
    }

    # 实际展示用的主数值：有硬件 SMART 差值时优先采用（最权威），否则采用 OS 物理盘写入
    $effectiveBytes = if ($hasSmart -and $smartSum -gt 0) { $smartSum } else { $osSum }

    $rows += [PSCustomObject]@{
        Date        = $dKey
        HasData     = ($null -ne $rec)
        HasSmart    = $hasSmart
        SmartBytes  = $smartSum
        OsBytes     = $osSum
        Effective   = $effectiveBytes
        Alerts      = $alerts
        TopProc     = $topProc
    }
}

$maxBytes = ($rows | Measure-Object -Property Effective -Maximum).Maximum
if ($maxBytes -le 0) { $maxBytes = 1GB }

Write-Host ("  {0,-12} {1,13} {2,13} {3,6}  {4,-22}  {5}" -f "日期", "硬件SMART写入", "系统物理盘写", "报警", "写入柱状图", "当日头号进程") -ForegroundColor DarkCyan
Write-Host ("  " + ("-" * 78)) -ForegroundColor DarkGray

$validDays = 0
$totalEffective = [decimal]0
foreach ($r in $rows) {
    if (-not $r.HasData) {
        Write-Host ("  {0,-12} {1,13} {2,13} {3,6}  {4,-22}  {5}" -f $r.Date, "(无记录)", "(无记录)", "-", "", "-") -ForegroundColor DarkGray
        continue
    }
    $validDays++
    $totalEffective += $r.Effective
    $smartTxt = if ($r.HasSmart) { Format-ByteSize $r.SmartBytes } else { "N/A" }
    $osTxt    = Format-ByteSize $r.OsBytes
    $barLen   = [math]::Min(20, [math]::Round(($r.Effective / $maxBytes) * 20))
    if ($r.Effective -gt 0 -and $barLen -eq 0) { $barLen = 1 }
    $bar      = ("█" * $barLen).PadRight(20)
    $color    = if ($r.Effective -ge 100GB) { "Red" } elseif ($r.Effective -ge 40GB) { "Yellow" } else { "Green" }

    Write-Host ("  {0,-12} {1,13} {2,13} {3,6}  " -f $r.Date, $smartTxt, $osTxt, $r.Alerts) -NoNewline
    Write-Host $bar -ForegroundColor $color -NoNewline
    Write-Host "  $($r.TopProc)" -ForegroundColor Gray
}

# ---------- 3. 周期汇总与寿命评估 ----------
if ($validDays -gt 0) {
    $avgDayBytes = $totalEffective / $validDays
    $avgDayGB    = [double]($avgDayBytes / 1GB)
    $years600TBW = if ($avgDayGB -gt 0.01) { [math]::Round((600 * 1024) / ($avgDayGB * 365), 1) } else { 999 }

    Write-Host "`n[3] 周期汇总（有效统计 $validDays / $Days 天）" -ForegroundColor Yellow
    Write-Host ("  期间总实际写入 : {0}" -f (Format-ByteSize $totalEffective)) -ForegroundColor White
    Write-Host ("  日均实际写入   : {0}/天" -f (Format-ByteSize $avgDayBytes)) -ForegroundColor White
    Write-Host ("  寿命强度参考   : 按当前日均写入，写满一块 600 TBW 固态约需 {0} 年" -f $years600TBW) -ForegroundColor Cyan
}

# ---------- 4. 期间嫌疑进程累计榜 ----------
Write-Host "`n[4] 最近 $Days 天累计 I/O 写入 Top $Top 应用（注：含部分进程间管道通信，请结合物理盘写入参考）" -ForegroundColor Yellow
if ($periodProcs.Count -eq 0) {
    Write-Host "  暂无进程数据。" -ForegroundColor Gray
} else {
    $rank = 1
    $periodProcs.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First $Top | ForEach-Object {
        Write-Host ("  #{0,-2} {1,-30} {2,12}" -f $rank, $_.Key, (Format-ByteSize $_.Value))
        $rank++
    }
}

Write-Host "`n提示：可用 .\SSD-Report.ps1 -Days 10 -Top 10 自由调节天数与榜单数量。" -ForegroundColor DarkGray
if ($Interactive) { Read-Host "`n按回车键关闭窗口" }