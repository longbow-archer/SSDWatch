using System.Runtime.InteropServices;

namespace SSDWatch.Native;

/// <summary>
/// 跨权限单实例唤醒辅助（支持普通权限双击唤醒已运行的管理员权限主窗口，彻底杜绝托盘多图标）
/// </summary>
public static class SingleInstanceNative
{
    public const uint MSGFLT_ALLOW = 1;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    public static readonly uint WM_SSDWATCH_WAKE = RegisterWindowMessage("SSDWatch_WakeMainWindow_Message_v1");

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr changeInfo);

    public static void AllowWakeMessageFromLowerIntegrity(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || WM_SSDWATCH_WAKE == 0) return;
        try
        {
            ChangeWindowMessageFilterEx(hwnd, WM_SSDWATCH_WAKE, MSGFLT_ALLOW, IntPtr.Zero);
        }
        catch
        {
            // 安全忽略
        }
    }

    public static void BroadcastWakeExistingInstance()
    {
        if (WM_SSDWATCH_WAKE == 0) return;
        try
        {
            PostMessage(HWND_BROADCAST, WM_SSDWATCH_WAKE, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // 安全忽略
        }
    }
}
