using System.Diagnostics;
using System.Security.Principal;

namespace SSDWatch.Services;

public static class PrivilegeHelper
{
    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 以管理员身份拉起自身新进程（触发 UAC），成功后调用方应优雅保存并退出当前实例
    /// </summary>
    public static bool TryRestartElevated(out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = AppPaths.ExecutablePath,
                Arguments = "--elevated-restart",
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppPaths.BaseDir
            };
            Process.Start(psi);
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // 用户取消了 UAC 提权弹窗
            errorMessage = "已取消管理员提权操作。";
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = $"以管理员身份重启失败：{ex.Message}";
            return false;
        }
    }
}
