using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SSDWatch.Models;

namespace SSDWatch.Services;

/// <summary>
/// 异常写入报警日志管理（兼容旧版 alerts.log 文本行格式）
/// </summary>
public sealed class AlertLogService
{
    private static readonly Regex LineRegex = new(
        @"^\[(?<ts>[^\]]+)\]\s*.*?物理盘=(?<rate>[0-9.,]+)\s*MB/分\s*\(本周期\+(?<burst>[0-9.,]+)\s*MB\)\s*\|\s*Top\d+\s*嫌疑:\s*(?<suspects>.+)$",
        RegexOptions.Compiled);

    private readonly object _sync = new();

    public AlertRecord AppendAlert(DateTime now, double rateMBPerMin, double burstMB, int topN, string suspectsSummary)
    {
        var ts = now.ToString("yyyy-MM-dd HH:mm:ss");
        var summary = string.IsNullOrWhiteSpace(suspectsSummary) ? "系统内核/休眠/更新写入" : suspectsSummary;
        var line = $"[{ts}] 异常写入! 物理盘={Math.Round(rateMBPerMin, 1):0.#} MB/分 (本周期+{Math.Round(burstMB, 1):0.#} MB) | Top{topN} 嫌疑: {summary}";

        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                File.AppendAllText(AppPaths.AlertLogPath, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
                // 忽略磁盘写入异常
            }
        }

        return new AlertRecord
        {
            Timestamp = ts,
            RateMBPerMin = Math.Round(rateMBPerMin, 1),
            BurstMB = Math.Round(burstMB, 1),
            SuspectsSummary = summary,
            RawLine = line
        };
    }

    public List<AlertRecord> LoadAllDescending()
    {
        var result = new List<AlertRecord>();
        lock (_sync)
        {
            if (!File.Exists(AppPaths.AlertLogPath))
                return result;

            try
            {
                var lines = File.ReadAllLines(AppPaths.AlertLogPath, Encoding.UTF8);
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    var line = lines[i].Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    result.Add(ParseLine(line));
                }
            }
            catch
            {
                // 忽略读取异常
            }
        }
        return result;
    }

    public void ClearAll()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(AppPaths.AlertLogPath))
                    File.WriteAllText(AppPaths.AlertLogPath, string.Empty, new UTF8Encoding(false));
            }
            catch
            {
                // 忽略
            }
        }
    }

    private static AlertRecord ParseLine(string line)
    {
        var m = LineRegex.Match(line);
        if (m.Success)
        {
            double.TryParse(m.Groups["rate"].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var rate);
            double.TryParse(m.Groups["burst"].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var burst);
            return new AlertRecord
            {
                Timestamp = m.Groups["ts"].Value,
                RateMBPerMin = rate,
                BurstMB = burst,
                SuspectsSummary = m.Groups["suspects"].Value.Trim(),
                RawLine = line
            };
        }

        // 非标准行兜底解析
        string ts = "-";
        string body = line;
        if (line.StartsWith('[') && line.IndexOf(']') is int endIdx && endIdx > 1)
        {
            ts = line[1..endIdx];
            body = line[(endIdx + 1)..].Trim();
        }

        return new AlertRecord
        {
            Timestamp = ts,
            RateMBPerMin = 0,
            BurstMB = 0,
            SuspectsSummary = body,
            RawLine = line
        };
    }
}
