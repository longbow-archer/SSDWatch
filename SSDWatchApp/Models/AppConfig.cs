using System.Text.Json;
using System.Text.Json.Serialization;

namespace SSDWatch.Models;

/// <summary>
/// 兼容 PowerShell ConvertTo-Json 单字符串或字符串数组的自定义转换器
/// </summary>
public sealed class FlexibleStringListConverter : JsonConverter<List<string>>
{
    public override List<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var list = new List<string>();
        if (reader.TokenType == JsonTokenType.String)
        {
            var s = reader.GetString();
            if (!string.IsNullOrWhiteSpace(s))
                list.Add(s.Trim());
            return list;
        }

        if (reader.TokenType == JsonTokenType.StartArray)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType == JsonTokenType.String)
                {
                    var s = reader.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                        list.Add(s.Trim());
                }
            }
            return list;
        }

        if (reader.TokenType == JsonTokenType.Null)
            return list;

        reader.Skip();
        return list;
    }

    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        if (value != null)
        {
            foreach (var item in value)
            {
                if (!string.IsNullOrWhiteSpace(item))
                    writer.WriteStringValue(item.Trim());
            }
        }
        writer.WriteEndArray();
    }
}

/// <summary>
/// 应用全局参数配置，字段名完全兼容旧版 config.json
/// </summary>
public sealed class AppConfig
{
    public int PollIntervalSec { get; set; } = 10;
    public double AlertWriteMBPerMin { get; set; } = 300;
    public double AlertBurstMB { get; set; } = 150;
    public int AlertCooldownSec { get; set; } = 180;
    public int TopSuspectCount { get; set; } = 5;
    public int SaveIntervalMin { get; set; } = 15;
    public int DefaultReportDays { get; set; } = 5;
    public bool EnablePopupAlert { get; set; } = true;
    public bool EnableSoundAlert { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;

    [JsonConverter(typeof(FlexibleStringListConverter))]
    public List<string> IgnoreProcesses { get; set; } = CreateDefaultIgnoreList();

    public static List<string> CreateDefaultIgnoreList() => new()
    {
        "steam",
        "EpicGamesLauncher",
        "qbittorrent",
        "aria2c",
        "robocopy"
    };

    public static AppConfig CreateDefault() => new();

    public AppConfig Clone() => new()
    {
        PollIntervalSec = PollIntervalSec,
        AlertWriteMBPerMin = AlertWriteMBPerMin,
        AlertBurstMB = AlertBurstMB,
        AlertCooldownSec = AlertCooldownSec,
        TopSuspectCount = TopSuspectCount,
        SaveIntervalMin = SaveIntervalMin,
        DefaultReportDays = DefaultReportDays,
        EnablePopupAlert = EnablePopupAlert,
        EnableSoundAlert = EnableSoundAlert,
        MinimizeToTrayOnClose = MinimizeToTrayOnClose,
        IgnoreProcesses = new List<string>(IgnoreProcesses ?? CreateDefaultIgnoreList())
    };

    public void Normalize()
    {
        PollIntervalSec = Math.Clamp(PollIntervalSec, 2, 300);
        AlertWriteMBPerMin = Math.Clamp(AlertWriteMBPerMin, 10, 100000);
        AlertBurstMB = Math.Clamp(AlertBurstMB, 10, 100000);
        AlertCooldownSec = Math.Clamp(AlertCooldownSec, 5, 86400);
        TopSuspectCount = Math.Clamp(TopSuspectCount, 1, 30);
        SaveIntervalMin = Math.Clamp(SaveIntervalMin, 1, 180);
        DefaultReportDays = Math.Clamp(DefaultReportDays, 1, 180);

        IgnoreProcesses ??= CreateDefaultIgnoreList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<string>();
        foreach (var raw in IgnoreProcesses)
        {
            var name = NormalizeProcessName(raw);
            if (!string.IsNullOrEmpty(name) && seen.Add(name))
                cleaned.Add(name);
        }
        IgnoreProcesses = cleaned;
    }

    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var s = name.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            s = s[..^4].Trim();
        return s;
    }
}
