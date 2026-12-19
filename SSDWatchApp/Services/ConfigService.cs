using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SSDWatch.Models;

namespace SSDWatch.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _sync = new();

    public AppConfig LoadOrCreate()
    {
        lock (_sync)
        {
            if (!File.Exists(AppPaths.ConfigPath))
            {
                var def = AppConfig.CreateDefault();
                SaveInternal(def);
                return def;
            }

            try
            {
                var raw = File.ReadAllText(AppPaths.ConfigPath, Encoding.UTF8);
                var cfg = JsonSerializer.Deserialize<AppConfig>(raw, JsonOptions) ?? AppConfig.CreateDefault();
                cfg.Normalize();
                return cfg;
            }
            catch
            {
                var def = AppConfig.CreateDefault();
                return def;
            }
        }
    }

    public void Save(AppConfig config)
    {
        lock (_sync)
        {
            config.Normalize();
            SaveInternal(config);
        }
    }

    private static void SaveInternal(AppConfig config)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        var json = JsonSerializer.Serialize(config, JsonOptions);
        var tmpPath = AppPaths.ConfigPath + ".tmp";
        File.WriteAllText(tmpPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmpPath, AppPaths.ConfigPath, overwrite: true);
    }
}
