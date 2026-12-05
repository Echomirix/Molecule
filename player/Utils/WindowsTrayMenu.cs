using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Molecule.Player.Utils;

/// <summary>Windows 托盘图标与右键菜单。菜单使用屏幕设备像素定位，避免 Avalonia 弹窗在混合 DPI 屏幕上偏移。</summary>
public sealed class WindowsTrayMenu : IDisposable
{
    private const uint NIM_ADD = 0;
    private const uint NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1;
    private const uint NIF_ICON = 2;
    private const uint NIF_TIP = 4;
    private static readonly uint WM_TRAY = RegisterWindowMessage("Molecule.Player.TrayIcon.Callback");
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_NULL = 0;
    private const uint MF_STRING = 0;
    private const uint MF_SEPARATOR = 0x0800;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint SHOW = 1;
    private const uint SETTINGS = 2;
    private const uint EXIT = 3;
    private static readonly UIntPtr SubclassId = new(1);

    private readonly IntPtr _window;
    private readonly IntPtr _icon;
    private readonly IntPtr _menu;
    private readonly SubclassProc _subclassProc;
    private readonly Action _show;
    private readonly Action _settings;
    private readonly Action _exit;
    private readonly uint _taskbarCreated;
    private bool _added;
    private bool _disposed;

    public WindowsTrayMenu(Window owner, Action show, Action settings, Action exit)
    {
        _window = owner.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (_window == IntPtr.Zero)
            throw new InvalidOperationException("托盘图标需要已经创建的窗口句柄。");

        _show = show;
        _settings = settings;
        _exit = exit;
        _subclassProc = OnWindowMessage;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

        _icon = LoadIcon();

        _menu = CreatePopupMenu();
        if (_menu == IntPtr.Zero)
        {
            DestroyIcon(_icon);
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        var subclassInstalled = false;
        try
        {
            if (!AppendMenu(_menu, MF_STRING, SHOW, "显示磁吸盘") ||
                !AppendMenu(_menu, MF_STRING, SETTINGS, "设置") ||
                !AppendMenu(_menu, MF_SEPARATOR, 0, null) ||
                !AppendMenu(_menu, MF_STRING, EXIT, "退出"))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!SetWindowSubclass(_window, _subclassProc, SubclassId, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            subclassInstalled = true;
            // Explorer 尚未就绪时保留回调，TaskbarCreated 后会重新添加图标。
            AddIcon();
        }
        catch
        {
            if (subclassInstalled) RemoveWindowSubclass(_window, _subclassProc, SubclassId);
            DestroyMenu(_menu);
            DestroyIcon(_icon);
            throw;
        }
    }

    private static IntPtr LoadIcon()
    {
        // ICO 的目录项只有偏移和大小；CreateIconFromResourceEx 需要单张图像的数据。
        using var asset = AssetLoader.Open(new Uri("avares://ClassCallDisplay/Assets/app.ico"));
        using var buffer = new MemoryStream();
        asset.CopyTo(buffer);
        var ico = buffer.ToArray();
        var bytes = ico.AsSpan();
        if (bytes.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(bytes) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]) != 1)
            throw new InvalidDataException("打包的应用程序图标不是有效的 ICO 文件。");

        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]);
        if (count == 0 || count > (bytes.Length - 6) / 16)
            throw new InvalidDataException("打包的应用程序图标目录无效。");

        var bestOffset = 0;
        var bestSize = 0;
        var bestScore = int.MaxValue;
        for (var i = 0; i < count; i++)
        {
            var entry = bytes.Slice(6 + i * 16, 16);
            var width = entry[0] == 0 ? 256 : entry[0];
            var height = entry[1] == 0 ? 256 : entry[1];
            var size = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            if (size == 0 || offset > (uint)bytes.Length || size > (uint)bytes.Length - offset)
                continue;

            var depth = BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]);
            var score = (Math.Abs(width - 32) + Math.Abs(height - 32)) * 100 - Math.Min(depth, (ushort)32);
            if (score >= bestScore) continue;
            bestScore = score;
            bestOffset = (int)offset;
            bestSize = (int)size;
        }
        if (bestSize == 0)
            throw new InvalidDataException("打包的应用程序图标没有有效图像。");

        var image = Marshal.AllocHGlobal(bestSize);
        try
        {
            Marshal.Copy(ico, bestOffset, image, bestSize);
            var icon = CreateIconFromResourceEx(image, (uint)bestSize, true, 0x00030000, 32, 32, 0);
            if (icon == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建托盘图标。");
            return icon;
        }
        finally
        {
            Marshal.FreeHGlobal(image);
        }
    }

    private bool AddIcon()
    {
        var data = IconData();
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        return _added;
    }

    private NotifyIconData IconData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _window,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = WM_TRAY,
        hIcon = _icon,
        szTip = "Molecule",
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private IntPtr OnWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam,
        UIntPtr subclassId, IntPtr refData)
    {
        if (_disposed) return DefSubclassProc(hwnd, message, wParam, lParam);

        if (message == _taskbarCreated)
        {
            _added = false;
            AddIcon();
            return IntPtr.Zero;
        }
        if (message == WM_TRAY)
        {
            switch ((uint)lParam.ToInt64())
            {
                case WM_LBUTTONUP:
                    Dispatcher.UIThread.Post(_show);
                    break;
                case WM_RBUTTONUP:
                    ShowMenu();
                    break;
            }
            return IntPtr.Zero;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        // GetCursorPos 与 TrackPopupMenuEx 都使用虚拟桌面的屏幕设备像素。
        var cursor = Win32.GetCursorPosition();
        if (cursor == null) return;
        ShowContextMenu(cursor.Value.X, cursor.Value.Y);
    }

    // 接受显式屏幕设备像素坐标，便于在不同 DPI/副屏位置验证菜单。
    internal void ShowContextMenu(int x, int y)
    {
        if (_disposed) return;
        SetForegroundWindow(_window);
        var choice = TrackPopupMenuEx(_menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY,
            x, y, _window, IntPtr.Zero);
        PostMessage(_window, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        switch (choice)
        {
            case SHOW: Dispatcher.UIThread.Post(_show); break;
            case SETTINGS: Dispatcher.UIThread.Post(_settings); break;
            case EXIT: Dispatcher.UIThread.Post(_exit); break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added)
        {
            var data = IconData();
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
        RemoveWindowSubclass(_window, _subclassProc, SubclassId);
        DestroyMenu(_menu);
        DestroyIcon(_icon);
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam,
        UIntPtr subclassId, IntPtr refData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(IntPtr image, uint size,
        [MarshalAs(UnmanagedType.Bool)] bool icon, uint version, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, uint id, string? text);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
