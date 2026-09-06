using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace SClient.Utils;

/// <summary>Win32 窗口辅助(隐藏 Alt+Tab 等)</summary>
public static class Win32
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_APPWINDOW = 0x00040000;
    private const long WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    /// <summary>
    /// 从 Alt+Tab 与任务栏切换列表中隐藏窗口:
    /// 置 WS_EX_TOOLWINDOW 并清除 WS_EX_APPWINDOW(磁吸盘/全屏播放器均为工具型浮窗)。
    /// </summary>
    public static void HideFromAltTab(Window window)
    {
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return;
        var style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        style = (style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(style));
    }
}
