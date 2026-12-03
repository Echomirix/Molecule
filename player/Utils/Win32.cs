using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Molecule.Player.Utils;

/// <summary>Win32 窗口辅助(隐藏 Alt+Tab、光标命中判断等)</summary>
public static class Win32
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_APPWINDOW = 0x00040000;
    private const long WS_EX_TOOLWINDOW = 0x00000080;

    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>
    ///     隐藏 / 恢复 Windows 任务栏(全屏播报时用,避免任务栏压在广播画面上)。
    ///     注意:这里只处理主任务栏与"第一个"副屏任务栏;多屏且多个副屏时需改用 EnumWindows 遍历。
    ///     应用异常退出时任务栏可能保持隐藏,正常退出路径(OnClosed/ExitApp)都会恢复。
    /// </summary>
    public static void SetTaskbarVisible(bool visible)
    {
        var cmd = visible ? SW_SHOW : SW_HIDE;
        var primary = FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero) ShowWindow(primary, cmd);
        var secondary = FindWindow("Shell_SecondaryTrayWnd", null);
        if (secondary != IntPtr.Zero) ShowWindow(secondary, cmd);
    }

    /// <summary>光标屏幕坐标(设备像素);失败返回 null</summary>
    public static Point? GetCursorPosition()
    {
        return GetCursorPos(out var p) ? p : null;
    }

    /// <summary>
    ///     光标是否位于窗口矩形内(均为屏幕设备像素,可直接比较)。
    ///     用于磁吸盘的"指针是否停在展开面板上"判断:比依赖 PointerExited 路由更可靠
    ///     (子控件之间移动同样会冒泡出 Exited)。
    /// </summary>
    public static bool IsCursorOverWindow(Window window)
    {
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return false;
        if (!GetCursorPos(out var cursor)) return false;
        if (!GetWindowRect(handle, out var rect)) return false;
        return cursor.X >= rect.Left && cursor.X < rect.Right
                                     && cursor.Y >= rect.Top && cursor.Y < rect.Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    /// <summary>
    ///     从 Alt+Tab 与任务栏切换列表中隐藏窗口:
    ///     置 WS_EX_TOOLWINDOW 并清除 WS_EX_APPWINDOW(磁吸盘/全屏播放器均为工具型浮窗)。
    /// </summary>
    public static void HideFromAltTab(Window window)
    {
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return;
        var style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        style = (style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(style));
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}