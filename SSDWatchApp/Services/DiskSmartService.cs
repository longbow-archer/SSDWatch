using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text.Json;
using SSDWatch.Models;
using SSDWatch.Native;

namespace SSDWatch.Services;

/// <summary>
/// 物理硬盘硬件体检与 SMART 读取服务：
/// 1. 优先通过 Win32 DeviceIoControl 直读 NVMe 原生 SMART
/// 2. 补充通过 WMI MSFT_StorageReliabilityCounter 获取温度/磨损/通电小时
/// 3. 若本机装有 smartmontools (smartctl)，自动兜底读取 SATA SSD 总写入量
/// </summary>
public sealed class DiskSmartService
{
    private readonly Lazy<string?> _smartCtlPath = new(FindSmartCtlPath);

    public List<DiskSmartInfo> GetAllDiskSmartStatus()
    {
        var results = new List<DiskSmartInfo>();

        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            scope.Connect();

            // 预加载 MSFT_StorageReliabilityCounter 按 DeviceId 索引（一次查询，避免每盘多次关联开销）
            var relMap = QueryReliabilityCounters(scope);

            using var searcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery("SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk"));

            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                using (obj)
                {
                    if (!int.TryParse(obj["DeviceId"]?.ToString(), out int idx))
                        continue;

                    var disk = new DiskSmartInfo
                    {
                        DeviceId = idx,
                        FriendlyName = (obj["FriendlyName"]?.ToString() ?? $"PhysicalDrive{idx}").Trim(),
                        MediaType = MapMediaType(ToInt(obj["MediaType"])),
                        BusType = MapBusType(ToInt(obj["BusType"])),
                        HealthStatus = MapHealthStatus(ToInt(obj["HealthStatus"])),
                        SizeBytes = ToUInt64(obj["Size"])
                    };

                    EnrichSmartInfo(disk, relMap);
                    results.Add(disk);
                }
            }
        }
        catch
        {
            // 若 Storage WMI 命名空间不可用，回退到 Win32_DiskDrive
            FallbackQueryWin32DiskDrive(results);
        }

        results.Sort((a, b) => a.DeviceId.CompareTo(b.DeviceId));
        return results;
    }

    private void EnrichSmartInfo(DiskSmartInfo disk, Dictionary<int, ReliabilitySnapshot> relMap)
    {
        // 1. 优先用内置 C# 原生直读 NVMe SMART
        if (disk.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase))
        {
            var nvme = NvmeReader.Read(disk.DeviceId);
            if (nvme.Success)
            {
                disk.SmartAvailable = true;
                disk.SmartSource = "NativeNVMe";
                disk.TotalWrittenBytes = nvme.DataUnitsWrittenBytes;
                disk.TotalReadBytes = nvme.DataUnitsReadBytes;
                if (nvme.TemperatureC > 0 && nvme.TemperatureC < 130)
                    disk.TemperatureC = nvme.TemperatureC;
                disk.AvailableSpare = nvme.AvailableSpare;
                disk.WearPercent = nvme.PercentageUsed;
                disk.PowerOnHours = nvme.PowerOnHours;
            }
            else
            {
                disk.ErrorHint = nvme.ErrorMessage;
            }
        }

        // 2. 补充读取 Windows 通用可靠性计数器（适用于 SATA SSD 或非管理员下获取温度/磨损）
        if (relMap.TryGetValue(disk.DeviceId, out var rel))
        {
            if (!disk.TemperatureC.HasValue && rel.Temperature.HasValue && rel.Temperature.Value > 0)
                disk.TemperatureC = rel.Temperature.Value;
            if (!disk.WearPercent.HasValue && rel.Wear.HasValue)
                disk.WearPercent = rel.Wear.Value;
            if (!disk.PowerOnHours.HasValue && rel.PowerOnHours.HasValue && rel.PowerOnHours.Value > 0)
                disk.PowerOnHours = rel.PowerOnHours.Value;
        }

        // 3. 可选兜底：如果用户装了 smartmontools (smartctl)，自动支持 SATA SSD 总写入量
        if (!disk.SmartAvailable && !string.IsNullOrEmpty(_smartCtlPath.Value))
        {
            TryReadWithSmartCtl(_smartCtlPath.Value!, disk);
        }
    }

    private static Dictionary<int, ReliabilitySnapshot> QueryReliabilityCounters(ManagementScope scope)
    {
        var map = new Dictionary<int, ReliabilitySnapshot>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery("SELECT DeviceId, Temperature, Wear, PowerOnHours FROM MSFT_StorageReliabilityCounter"));
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                using (obj)
                {
                    if (!int.TryParse(obj["DeviceId"]?.ToString(), out int idx))
                        continue;

                    map[idx] = new ReliabilitySnapshot
                    {
                        Temperature = ToNullableInt(obj["Temperature"]),
                        Wear = ToNullableInt(obj["Wear"]),
                        PowerOnHours = ToNullableUInt64(obj["PowerOnHours"])
                    };
                }
            }
        }
        catch
        {
            // 非管理员权限或部分老驱动可能拒绝访问可靠性计数器，安全忽略
        }
        return map;
    }

    private void FallbackQueryWin32DiskDrive(List<DiskSmartInfo> results)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Index, Model, InterfaceType, Status, Size FROM Win32_DiskDrive");
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                using (obj)
                {
                    int idx = ToInt(obj["Index"]);
                    var model = (obj["Model"]?.ToString() ?? $"PhysicalDrive{idx}").Trim();
                    var iface = (obj["InterfaceType"]?.ToString() ?? "未知").Trim();
                    var isNvme = model.Contains("NVMe", StringComparison.OrdinalIgnoreCase) || iface.Equals("SCSI", StringComparison.OrdinalIgnoreCase);

                    var disk = new DiskSmartInfo
                    {
                        DeviceId = idx,
                        FriendlyName = model,
                        MediaType = "磁盘",
                        BusType = isNvme ? "NVMe" : iface,
                        HealthStatus = (obj["Status"]?.ToString() ?? "OK").Equals("OK", StringComparison.OrdinalIgnoreCase) ? "健康" : "注意",
                        SizeBytes = ToUInt64(obj["Size"])
                    };

                    // 尝试直读 NVMe
                    var nvme = NvmeReader.Read(idx);
                    if (nvme.Success)
                    {
                        disk.BusType = "NVMe";
                        disk.MediaType = "SSD";
                        disk.SmartAvailable = true;
                        disk.SmartSource = "NativeNVMe";
                        disk.TotalWrittenBytes = nvme.DataUnitsWrittenBytes;
                        disk.TotalReadBytes = nvme.DataUnitsReadBytes;
                        disk.TemperatureC = nvme.TemperatureC;
                        disk.AvailableSpare = nvme.AvailableSpare;
                        disk.WearPercent = nvme.PercentageUsed;
                        disk.PowerOnHours = nvme.PowerOnHours;
                    }
                    else if (!string.IsNullOrEmpty(_smartCtlPath.Value))
                    {
                        TryReadWithSmartCtl(_smartCtlPath.Value!, disk);
                    }

                    results.Add(disk);
                }
            }
        }
        catch
        {
            // 兜底不抛出异常
        }
    }

    private static void TryReadWithSmartCtl(string smartCtlExe, DiskSmartInfo disk)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = smartCtlExe,
                Arguments = $"-A -j /dev/pd{disk.DeviceId}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return;

            string output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(3000))
            {
                try { proc.Kill(); } catch { }
                return;
            }

            if (string.IsNullOrWhiteSpace(output)) return;

            using var doc = JsonDocument.Parse(output);
            var root = doc.RootElement;

            if (root.TryGetProperty("nvme_smart_health_information_log", out var nvmeLog))
            {
                if (nvmeLog.TryGetProperty("data_units_written", out var duw) && duw.TryGetDecimal(out var units) && units > 0)
                {
                    disk.SmartAvailable = true;
                    disk.SmartSource = "smartctl";
                    disk.TotalWrittenBytes = units * 512000m;
                }
                if (!disk.TemperatureC.HasValue && nvmeLog.TryGetProperty("temperature", out var t) && t.TryGetInt32(out var tc))
                    disk.TemperatureC = tc;
                if (!disk.WearPercent.HasValue && nvmeLog.TryGetProperty("percentage_used", out var pu) && pu.TryGetInt32(out var wear))
                    disk.WearPercent = wear;
                if (!disk.PowerOnHours.HasValue && nvmeLog.TryGetProperty("power_on_hours", out var poh) && poh.TryGetUInt64(out var hrs))
                    disk.PowerOnHours = hrs;
                return;
            }

            if (root.TryGetProperty("ata_smart_attributes", out var ata) &&
                ata.TryGetProperty("table", out var table) &&
                table.ValueKind == JsonValueKind.Array)
            {
                foreach (var attr in table.EnumerateArray())
                {
                    if (!attr.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out int id))
                        continue;

                    if (!attr.TryGetProperty("raw", out var rawProp) || !rawProp.TryGetProperty("value", out var valProp))
                        continue;

                    if (id == 241 && valProp.TryGetDecimal(out var lbas) && lbas > 0)
                    {
                        disk.SmartAvailable = true;
                        disk.SmartSource = "smartctl-ATA";
                        disk.TotalWrittenBytes = lbas * 512m;
                    }
                    else if (id == 9 && !disk.PowerOnHours.HasValue && valProp.TryGetUInt64(out var hrs))
                    {
                        disk.PowerOnHours = hrs;
                    }
                    else if ((id == 194 || id == 190) && !disk.TemperatureC.HasValue && valProp.TryGetInt64(out var rawTemp))
                    {
                        int tc = (int)(rawTemp & 0xFF);
                        if (tc > 0 && tc < 120) disk.TemperatureC = tc;
                    }
                }
            }
        }
        catch
        {
            // smartctl 可选兜底，出错安全忽略
        }
    }

    private static string? FindSmartCtlPath()
    {
        try
        {
            var envPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in envPath.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(dir.Trim(), "smartctl.exe");
                if (File.Exists(candidate))
                    return candidate;
            }

            var defaultInstall = @"C:\Program Files\smartmontools\bin\smartctl.exe";
            if (File.Exists(defaultInstall))
                return defaultInstall;
        }
        catch
        {
            // 忽略
        }
        return null;
    }

    private static string MapMediaType(int code) => code switch
    {
        3 => "HDD",
        4 => "SSD",
        5 => "SCM",
        _ => "未知"
    };

    private static string MapBusType(int code) => code switch
    {
        1 => "SCSI",
        2 => "ATAPI",
        3 => "ATA",
        7 => "USB",
        8 => "RAID",
        10 => "SAS",
        11 => "SATA",
        14 => "虚拟盘",
        16 => "存储池",
        17 => "NVMe",
        18 => "SCM",
        _ => "其他"
    };

    private static string MapHealthStatus(int code) => code switch
    {
        0 => "健康",
        1 => "警告",
        2 => "异常",
        _ => "未知"
    };

    private static int ToInt(object? val) => val == null ? -1 : Convert.ToInt32(val);
    private static int? ToNullableInt(object? val) => val == null ? null : Convert.ToInt32(val);
    private static ulong ToUInt64(object? val) => val == null ? 0UL : Convert.ToUInt64(val);
    private static ulong? ToNullableUInt64(object? val) => val == null ? null : Convert.ToUInt64(val);

    private sealed class ReliabilitySnapshot
    {
        public int? Temperature { get; set; }
        public int? Wear { get; set; }
        public ulong? PowerOnHours { get; set; }
    }
}
