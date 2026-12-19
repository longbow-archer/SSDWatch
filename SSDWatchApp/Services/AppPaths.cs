using System.IO;

namespace SSDWatch.Services;

/// <summary>
/// 统一管理程序便携数据目录（同级 data 文件夹）及旧版脚本文件兼容迁移
/// </summary>
public static class AppPaths
{
    public static string ExecutablePath { get; }
    public static string BaseDir { get; }
    public static string DataDir { get; }
    public static string ConfigPath { get; }
    public static string StatsPath { get; }
    public static string AlertLogPath { get; }

    static AppPaths()
    {
        var procPath = Environment.ProcessPath;
        ExecutablePath = !string.IsNullOrWhiteSpace(procPath)
            ? Path.GetFullPath(procPath)
            : Path.Combine(AppContext.BaseDirectory, "SSDWatch.exe");

        BaseDir = Path.GetDirectoryName(ExecutablePath) ?? AppContext.BaseDirectory;
        DataDir = Path.Combine(BaseDir, "data");
        ConfigPath = Path.Combine(DataDir, "config.json");
        StatsPath = Path.Combine(DataDir, "daily_ssd_stats.json");
        AlertLogPath = Path.Combine(DataDir, "alerts.log");
    }

    public static void EnsureDataDirectoryAndMigrateLegacy()
    {
        Directory.CreateDirectory(DataDir);

        // 若 data 目录中尚未有对应文件，但程序同级目录存在旧版 .ps1 脚本生成的账本/配置/日志，则自动复制导入以无缝延续数据
        TryImportLegacyFile("daily_ssd_stats.json", StatsPath);
        TryImportLegacyFile("config.json", ConfigPath);
        TryImportLegacyFile("alerts.log", AlertLogPath);
    }

    private static void TryImportLegacyFile(string fileName, string targetPath)
    {
        try
        {
            if (File.Exists(targetPath))
                return;

            var legacyPath = Path.Combine(BaseDir, fileName);
            if (File.Exists(legacyPath))
            {
                File.Copy(legacyPath, targetPath, overwrite: false);
            }
        }
        catch
        {
            // 忽略迁移异常，确保不影响正常启动
        }
    }
}
