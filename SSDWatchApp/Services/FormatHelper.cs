namespace SSDWatch.Services;

public static class FormatHelper
{
    public const decimal KB = 1024m;
    public const decimal MB = 1024m * 1024m;
    public const decimal GB = 1024m * 1024m * 1024m;
    public const decimal TB = 1024m * 1024m * 1024m * 1024m;

    public static string FormatBytes(decimal bytes)
    {
        var abs = Math.Abs(bytes);
        if (abs >= TB) return $"{bytes / TB:N2} TB";
        if (abs >= GB) return $"{bytes / GB:N2} GB";
        if (abs >= MB) return $"{bytes / MB:N1} MB";
        if (abs >= KB) return $"{bytes / KB:N0} KB";
        return $"{bytes:N0} B";
    }

    public static string FormatBytesCompact(decimal bytes)
    {
        var abs = Math.Abs(bytes);
        if (abs >= TB) return $"{bytes / TB:0.##}T";
        if (abs >= GB) return $"{bytes / GB:0.#}G";
        if (abs >= MB) return $"{bytes / MB:0}M";
        if (abs >= KB) return $"{bytes / KB:0}K";
        return $"{bytes:0}B";
    }

    public static string FormatCapacity(ulong bytes)
    {
        if (bytes == 0) return "未知容量";
        double gb = bytes / 1073741824.0;
        if (gb >= 1000)
            return $"{gb / 1024.0:0.##} TB";
        return $"{Math.Round(gb, 0):0} GB";
    }

    public static string FormatHours(ulong? hours)
    {
        if (!hours.HasValue) return "-";
        var h = hours.Value;
        if (h >= 24)
        {
            var days = h / 24;
            return $"{h:N0} 小时 ({days:N0} 天)";
        }
        return $"{h:N0} 小时";
    }

    /// <summary>
    /// WinForms NotifyIcon.Text 限制最大 63 字符，安全截断避免异常
    /// </summary>
    public static string SafeTrayText(string text)
    {
        if (string.IsNullOrEmpty(text)) return "SSD 写入卫士";
        return text.Length <= 63 ? text : text[..62] + "…";
    }
}
