using System.Runtime.InteropServices;

namespace SSDWatch.Native;

public sealed class NvmeSmartResult
{
    public bool Success { get; set; }
    public int DriveIndex { get; set; }
    public int TemperatureC { get; set; }
    public int AvailableSpare { get; set; }
    public int PercentageUsed { get; set; }
    public decimal DataUnitsWrittenBytes { get; set; }
    public decimal DataUnitsReadBytes { get; set; }
    public ulong PowerOnHours { get; set; }
    public string? ErrorMessage { get; set; }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct NvmeQueryBuffer
{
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

/// <summary>
/// 复用已验证的 Win32 DeviceIoControl (IOCTL_STORAGE_QUERY_PROPERTY, 0x002D1400) 原生直读 NVMe SMART 健康日志
/// </summary>
public static class NvmeReader
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        int nInBufferSize,
        IntPtr lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static NvmeSmartResult Read(int driveIndex)
    {
        var info = new NvmeSmartResult { DriveIndex = driveIndex, Success = false };
        IntPtr handle = CreateFile(
            @"\\.\PhysicalDrive" + driveIndex,
            GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_ATTRIBUTE_NORMAL,
            IntPtr.Zero);

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            info.ErrorMessage = $"无法打开物理磁盘(需管理员权限), Win32Error={Marshal.GetLastWin32Error()}";
            return info;
        }

        try
        {
            uint[] propIds = [50, 49]; // StorageDeviceProtocolSpecificProperty / StorageAdapterProtocolSpecificProperty
            foreach (uint propId in propIds)
            {
                const int bufSize = 8 + 40 + 512; // 560 bytes
                IntPtr buf = Marshal.AllocHGlobal(bufSize);
                try
                {
                    var query = new NvmeQueryBuffer
                    {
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
                    if (DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, buf, bufSize, buf, bufSize, out int bytesRet, IntPtr.Zero) && bytesRet >= 560)
                    {
                        byte[] raw = new byte[560];
                        Marshal.Copy(buf, raw, 0, 560);
                        int baseOff = 8 + BitConverter.ToInt32(raw, 24);
                        if (baseOff < 48 || baseOff + 512 > bytesRet)
                            baseOff = 48;

                        ushort tempK = BitConverter.ToUInt16(raw, baseOff + 1);
                        info.TemperatureC = tempK > 273 ? tempK - 273 : 0;
                        info.AvailableSpare = raw[baseOff + 3];
                        info.PercentageUsed = raw[baseOff + 5];

                        ulong unitsReadLow = BitConverter.ToUInt64(raw, baseOff + 32);
                        ulong unitsWrittenLow = BitConverter.ToUInt64(raw, baseOff + 48);
                        ulong powerOnHoursLow = BitConverter.ToUInt64(raw, baseOff + 128);

                        info.DataUnitsReadBytes = unitsReadLow * 512000m;
                        info.DataUnitsWrittenBytes = unitsWrittenLow * 512000m;
                        info.PowerOnHours = powerOnHoursLow;
                        info.Success = true;
                        return info;
                    }

                    info.ErrorMessage = $"DeviceIoControl 失败, Win32Error={Marshal.GetLastWin32Error()}";
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }
        finally
        {
            CloseHandle(handle);
        }

        return info;
    }
}
