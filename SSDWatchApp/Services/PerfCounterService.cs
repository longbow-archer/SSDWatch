using System.Management;
using System.Text.RegularExpressions;

namespace SSDWatch.Services;

public readonly record struct ProcessRawSample(string BaseName, decimal WriteBytes);

/// <summary>
/// 底层物理磁盘与进程 I/O 原始计数器采集（使用非本地化 WMI 类，不受系统语言影响）
/// </summary>
public sealed class PerfCounterService
{
    private static readonly Regex InstanceSuffixRegex = new(@"#\d+$", RegexOptions.Compiled);

    /// <summary>
    /// 采集 Win32_PerfRawData_PerfDisk_PhysicalDisk 的累计写入字节数（过滤 _Total）
    /// </summary>
    public Dictionary<string, decimal> GetPhysicalDiskRawSnapshot()
    {
        var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"\\.\root\cimv2",
                "SELECT Name, DiskWriteBytesPersec FROM Win32_PerfRawData_PerfDisk_PhysicalDisk");
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                using (obj)
                {
                    var name = obj["Name"]?.ToString();
                    if (string.IsNullOrEmpty(name) || name.Equals("_Total", StringComparison.OrdinalIgnoreCase))
                        continue;

                    decimal bytes = ToDecimal(obj["DiskWriteBytesPersec"]);
                    map[name] = bytes;
                }
            }
        }
        catch
        {
            // 防止 WMI 瞬时异常中断监控
        }
        return map;
    }

    /// <summary>
    /// 采集 Win32_PerfRawData_PerfProc_Process 的累计 I/O 写入字节数：
    /// 过滤 _Total 与 Idle，去除 #数字 后缀，使用 "PID|进程名" 作为快照键防止 PID 复用误算
    /// </summary>
    public Dictionary<string, ProcessRawSample> GetProcessRawSnapshot()
    {
        var map = new Dictionary<string, ProcessRawSample>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"\\.\root\cimv2",
                "SELECT Name, IDProcess, IOWriteBytesPersec FROM Win32_PerfRawData_PerfProc_Process");
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                using (obj)
                {
                    var rawName = obj["Name"]?.ToString();
                    if (string.IsNullOrEmpty(rawName) ||
                        rawName.Equals("_Total", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Equals("Idle", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var baseName = InstanceSuffixRegex.Replace(rawName, string.Empty);
                    var pid = obj["IDProcess"]?.ToString() ?? "0";
                    var pidKey = $"{pid}|{baseName}";
                    decimal bytes = ToDecimal(obj["IOWriteBytesPersec"]);

                    map[pidKey] = new ProcessRawSample(baseName, bytes);
                }
            }
        }
        catch
        {
            // 防止 WMI 瞬时异常中断监控
        }
        return map;
    }

    private static decimal ToDecimal(object? value)
    {
        if (value == null) return 0m;
        try
        {
            return Convert.ToDecimal(value);
        }
        catch
        {
            return 0m;
        }
    }
}
