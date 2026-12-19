using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace SSDWatch.Services;

/// <summary>
/// 管理开机后台静默自启计划任务（任务名 SSDWriteWatchdogApp，登录触发、HIGHEST 最高权限、免黑框、不限电池/执行时间）
/// </summary>
public static class StartupTaskService
{
    public const string TaskName = "SSDWriteWatchdogApp";

    public static bool IsEnabled()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.WaitForExit(4000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool Enable(out string message)
    {
        var xmlPath = Path.Combine(Path.GetTempPath(), $"SSDWatch_Task_{Guid.NewGuid():N}.xml");
        try
        {
            var currentUser = WindowsIdentity.GetCurrent().Name;
            var xml = BuildTaskXml(currentUser, AppPaths.ExecutablePath, AppPaths.BaseDir);
            // Windows Task Scheduler 偏好 UTF-16 LE XML
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);

            var args = $"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F";
            bool ok = RunSchtasks(args, out string err);
            if (ok && IsEnabled())
            {
                message = "已成功开启开机后台静默自启（最高权限、免黑框、自动驻留托盘）。";
                return true;
            }

            message = string.IsNullOrWhiteSpace(err)
                ? "注册计划任务失败，请以管理员身份运行软件后重试。"
                : $"注册计划任务失败：{err}";
            return false;
        }
        catch (Exception ex)
        {
            message = $"注册计划任务异常：{ex.Message}";
            return false;
        }
        finally
        {
            try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
        }
    }

    public static bool Disable(out string message)
    {
        try
        {
            if (!IsEnabled())
            {
                message = "开机静默自启已处于关闭状态。";
                return true;
            }

            var args = $"/Delete /TN \"{TaskName}\" /F";
            bool ok = RunSchtasks(args, out string err);
            if (ok && !IsEnabled())
            {
                message = "已成功关闭并清理开机自启计划任务。";
                return true;
            }

            message = string.IsNullOrWhiteSpace(err)
                ? "删除计划任务失败，请以管理员身份运行软件后重试。"
                : $"删除计划任务失败：{err}";
            return false;
        }
        catch (Exception ex)
        {
            message = $"删除计划任务异常：{ex.Message}";
            return false;
        }
    }

    private static bool RunSchtasks(string arguments, out string error)
    {
        error = string.Empty;
        bool isAdmin = PrivilegeHelper.IsAdministrator();

        try
        {
            if (isAdmin)
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                if (proc == null) return false;
                var stderr = proc.StandardError.ReadToEnd();
                var stdout = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(8000);
                error = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
                return proc.ExitCode == 0;
            }
            else
            {
                // 当前为普通权限时，拉起 UAC 授权执行一次 schtasks
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var proc = Process.Start(psi);
                if (proc == null) return false;
                proc.WaitForExit(15000);
                return proc.ExitCode == 0;
            }
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "已取消 UAC 管理员授权。";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string BuildTaskXml(string userId, string exePath, string workDir)
    {
        var escUser = SecurityElement.Escape(userId) ?? string.Empty;
        var escExe = SecurityElement.Escape(exePath) ?? string.Empty;
        var escDir = SecurityElement.Escape(workDir) ?? string.Empty;

        return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>SSD 写入卫士后台静默监控（最高权限、免黑框、开机自动驻留托盘）</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{escUser}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{escUser}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{escExe}</Command>
      <Arguments>--silent</Arguments>
      <WorkingDirectory>{escDir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
    }
}
