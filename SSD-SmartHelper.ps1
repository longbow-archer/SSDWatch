#Requires -Version 5.1
# SSD-SmartHelper.ps1 - 底层硬件 SMART 读取与公共辅助模块 (Win10 LTSC 2021)

if (-not ([System.Management.Automation.PSTypeName]'SSDWatchNative.NvmeReader').Type) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

namespace SSDWatchNative {
    public class NvmeSmartInfo {
        public bool Success;
        public int DriveIndex;
        public int TemperatureC;
        public int AvailableSpare;
        public int PercentageUsed;
        public decimal DataUnitsWrittenBytes;
        public decimal DataUnitsReadBytes;
        public ulong PowerOnHours;
        public string ErrorMessage;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct NvmeQueryBuffer {
        public uint PropertyId;
        public uint QueryType;
        public uint ProtocolType;
        public uint DataType;
        public uint ProtocolDataRequestValue;
        public uint ProtocolDataRequestSubValue;
        public uint ProtocolDataOffset;
        public uint ProtocolDataLength;
        public uint FixedProtocolReturnData;
        public uint ProtocolDataRequestSubValue2;
        public uint ProtocolDataRequestSubValue3;
        public uint ProtocolDataRequestSubValue4;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 512)]
        public byte[] SmartData;
    }

    public static class NvmeReader {
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            IntPtr hDevice, uint dwIoControlCode,
            IntPtr lpInBuffer, int nInBufferSize,
            IntPtr lpOutBuffer, int nOutBufferSize,
            out int lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static NvmeSmartInfo Read(int driveIndex) {
            var info = new NvmeSmartInfo { DriveIndex = driveIndex, Success = false };
            IntPtr handle = CreateFile(
                @"\\.\PhysicalDrive" + driveIndex,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);

            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) {
                info.ErrorMessage = "无法打开物理磁盘(需管理员权限), Win32Error=" + Marshal.GetLastWin32Error();
                return info;
            }

            try {
                uint[] propIds = new uint[] { 50, 49 }; // Device / Adapter ProtocolSpecificProperty
                foreach (uint propId in propIds) {
                    int bufSize = 8 + 40 + 512; // 560 bytes
                    IntPtr buf = Marshal.AllocHGlobal(bufSize);
                    try {
                        var query = new NvmeQueryBuffer {
                            PropertyId = propId,
                            QueryType = 0,               // PropertyStandardQuery
                            ProtocolType = 3,            // ProtocolTypeNvme
                            DataType = 2,                // NVMeDataTypeLogPage
                            ProtocolDataRequestValue = 2,// NVME_LOG_PAGE_HEALTH_INFO (0x02)
                            ProtocolDataRequestSubValue = 0,
                            ProtocolDataOffset = 40,
                            ProtocolDataLength = 512,
                            FixedProtocolReturnData = 0,
                            ProtocolDataRequestSubValue2 = 0,
                            ProtocolDataRequestSubValue3 = 0,
                            ProtocolDataRequestSubValue4 = 0,
                            SmartData = new byte[512]
                        };
                        Marshal.StructureToPtr(query, buf, false);
                        int bytesRet;
                        if (DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, buf, bufSize, buf, bufSize, out bytesRet, IntPtr.Zero) && bytesRet >= 560) {
                            byte[] raw = new byte[560];
                            Marshal.Copy(buf, raw, 0, 560);
                            int baseOff = 8 + BitConverter.ToInt32(raw, 24);
                            if (baseOff < 48 || baseOff + 512 > bytesRet) { baseOff = 48; }

                            ushort tempK = BitConverter.ToUInt16(raw, baseOff + 1);
                            info.TemperatureC = tempK > 273 ? (int)tempK - 273 : 0;
                            info.AvailableSpare = raw[baseOff + 3];
                            info.PercentageUsed = raw[baseOff + 5];
                            ulong unitsReadLow = BitConverter.ToUInt64(raw, baseOff + 32);
                            ulong unitsWrittenLow = BitConverter.ToUInt64(raw, baseOff + 48);
                            ulong powerOnHoursLow = BitConverter.ToUInt64(raw, baseOff + 128);
                            info.DataUnitsReadBytes = ((decimal)unitsReadLow) * 512000m;
                            info.DataUnitsWrittenBytes = ((decimal)unitsWrittenLow) * 512000m;
                            info.PowerOnHours = powerOnHoursLow;
                            info.Success = true;
                            return info;
                        } else {
                            info.ErrorMessage = "DeviceIoControl 失败, Win32Error=" + Marshal.GetLastWin32Error();
                        }
                    } finally {
                        Marshal.FreeHGlobal(buf);
                    }
                }
            } finally {
                CloseHandle(handle);
            }
            return info;
        }
    }
}
"@
}

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p = New-Object Security.Principal.WindowsPrincipal($id)
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function ConvertTo-DeepHashtable {
    param([Parameter(ValueFromPipeline)]$InputObject)
    if ($null -eq $InputObject) { return $null }
    if ($InputObject -is [System.Collections.IDictionary]) {
        $ht = @{}
        foreach ($k in $InputObject.Keys) { $ht[$k] = ConvertTo-DeepHashtable $InputObject[$k] }
        return $ht
    }
    if ($InputObject -is [System.Collections.IEnumerable] -and -not ($InputObject -is [string])) {
        $arr = @()
        foreach ($item in $InputObject) { $arr += ,(ConvertTo-DeepHashtable $item) }
        return ,$arr
    }
    if ($InputObject -is [PSCustomObject]) {
        $ht = @{}
        foreach ($prop in $InputObject.PSObject.Properties) {
            $ht[$prop.Name] = ConvertTo-DeepHashtable $prop.Value
        }
        return $ht
    }
    return $InputObject
}

function Format-ByteSize {
    param([decimal]$Bytes)
    $abs = [math]::Abs([double]$Bytes)
    if ($abs -ge 1TB) { return "{0:N2} TB" -f ($Bytes / 1TB) }
    if ($abs -ge 1GB) { return "{0:N2} GB" -f ($Bytes / 1GB) }
    if ($abs -ge 1MB) { return "{0:N1} MB" -f ($Bytes / 1MB) }
    if ($abs -ge 1KB) { return "{0:N0} KB" -f ($Bytes / 1KB) }
    return "{0:N0} B" -f $Bytes
}

function Get-DefaultConfig {
    return [ordered]@{
        PollIntervalSec     = 10       # 采样间隔（秒）
        AlertWriteMBPerMin  = 300      # 报警阈值1：每分钟物理写入超过多少 MB 触发报警
        AlertBurstMB        = 150      # 报警阈值2：单次采样周期突发写入超过多少 MB 触发报警
        AlertCooldownSec    = 180      # 两次弹窗报警的冷却间隔（秒），防刷屏
        TopSuspectCount     = 5        # 报警与统计显示的嫌疑进程数量（可随意改）
        SaveIntervalMin     = 15       # 账本存盘间隔（分钟），尽量减少自身写盘
        DefaultReportDays   = 5        # 报表默认展示最近几天（可随意改）
        EnablePopupAlert    = $true    # 是否开启 Win10 右下角气泡弹窗报警
        EnableSoundAlert    = $true    # 报警时是否发出提示音
        IgnoreProcesses     = @("steam", "EpicGamesLauncher", "qbittorrent", "aria2c", "robocopy") # 白名单进程名（不含.exe）
    }
}

function Load-OrCreateConfig {
    param([string]$ConfigPath)
    $defaults = Get-DefaultConfig
    if (-not (Test-Path $ConfigPath)) {
        $defaults | ConvertTo-Json -Depth 4 | Set-Content -Path $ConfigPath -Encoding UTF8
        return $defaults
    }
    try {
        $raw = Get-Content -Path $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json | ConvertTo-DeepHashtable
        foreach ($k in $defaults.Keys) {
            if (-not $raw.ContainsKey($k)) { $raw[$k] = $defaults[$k] }
        }
        return $raw
    } catch {
        Write-Warning "读取配置文件失败，已回退默认配置: $_"
        return $defaults
    }
}

function Get-AllDiskSmartStatus {
    <# 返回所有物理固态/机械硬盘的硬件状态与原生 NVMe SMART 总写入量 #>
    $results = @()
    $disks = Get-PhysicalDisk -ErrorAction SilentlyContinue | Sort-Object { [int]$_.DeviceId }
    foreach ($d in $disks) {
        $idx = [int]$d.DeviceId
        $item = [ordered]@{
            DeviceId          = $idx
            FriendlyName      = $d.FriendlyName
            MediaType         = "$($d.MediaType)"
            BusType           = "$($d.BusType)"
            HealthStatus      = "$($d.HealthStatus)"
            SizeGB            = [math]::Round($d.Size / 1GB, 0)
            SmartAvailable    = $false
            SmartSource       = "None"
            TotalWrittenBytes = [decimal]0
            TemperatureC      = $null
            WearPercent       = $null
            PowerOnHours      = $null
        }

        # 1. 优先用内置 C# 原生直读 NVMe SMART
        if ($d.BusType -eq "NVMe") {
            $nvme = [SSDWatchNative.NvmeReader]::Read($idx)
            if ($nvme.Success) {
                $item.SmartAvailable    = $true
                $item.SmartSource       = "NativeNVMe"
                $item.TotalWrittenBytes = $nvme.DataUnitsWrittenBytes
                $item.TemperatureC      = $nvme.TemperatureC
                $item.WearPercent       = $nvme.PercentageUsed
                $item.PowerOnHours      = $nvme.PowerOnHours
            }
        }

        # 2. 补充读取 Windows 通用可靠性计数器（适用于 SATA SSD 或未拿到温度/磨损时）
        if ($null -eq $item.TemperatureC -or $null -eq $item.WearPercent) {
            try {
                $rel = $d | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue
                if ($rel) {
                    if ($null -eq $item.TemperatureC -and $rel.Temperature -gt 0) { $item.TemperatureC = $rel.Temperature }
                    if ($null -eq $item.WearPercent -and $null -ne $rel.Wear) { $item.WearPercent = $rel.Wear }
                    if ($null -eq $item.PowerOnHours -and $rel.PowerOnHours -gt 0) { $item.PowerOnHours = $rel.PowerOnHours }
                }
            } catch {}
        }

        # 3. 可选兜底：如果用户装了 smartmontools (smartctl)，自动支持 SATA SSD 总写入量
        if (-not $item.SmartAvailable -and (Get-Command "smartctl" -ErrorAction SilentlyContinue)) {
            try {
                $scJson = & smartctl -A -j "/dev/pd$idx" 2>$null | ConvertFrom-Json
                if ($scJson.nvme_smart_health_information_log.data_units_written) {
                    $item.SmartAvailable    = $true
                    $item.SmartSource       = "smartctl"
                    $item.TotalWrittenBytes = ([decimal]$scJson.nvme_smart_health_information_log.data_units_written) * 512000m
                } elseif ($scJson.ata_smart_attributes.table) {
                    # 常见 SATA SSD 属性：241 (Total_LBAs_Written)
                    $attr241 = $scJson.ata_smart_attributes.table | Where-Object { $_.id -eq 241 } | Select-Object -First 1
                    if ($attr241 -and $attr241.raw.value -gt 0) {
                        $item.SmartAvailable    = $true
                        $item.SmartSource       = "smartctl-ATA"
                        $item.TotalWrittenBytes = ([decimal]$attr241.raw.value) * 512m
                    }
                }
            } catch {}
        }

        $results += [PSCustomObject]$item
    }
    return $results
}