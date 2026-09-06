using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using SClient.Models;
using SClient.Services;
using SClient.Utils;
using Color = Avalonia.Media.Color;

namespace SClient.Views;

public partial class MainWindow : Window
{
    // 折叠/展开两种尺寸(设备无关像素 DIP)
    private const double CollapsedWidth = 40;
    private const double CollapsedHeight = 240;
    private const double ExpandedWidth = 320;
    private const double ExpandedHeight = 480;

    private FullscreenPlayer? _playerWindow;
    private TrayIcon? _trayIcon;
    private SettingsWindow? _settingsWindow;
    private bool _disposed;
    private bool _expanded;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += OnClosing;

        // 订阅播放器事件
        App.Player.OnPhaseChanged += OnPhaseChanged;
        App.Player.OnNowPlayingChanged += OnNowPlaying;
        App.Player.OnQueueCountChanged += OnQueueCountChanged;
        App.Player.OnStatusText += OnStatusText;
        App.Player.OnBufferCountdown += OnBufferCountdown;
        App.Ipc.OnConnectionChanged += OnIpcConnectionChanged;
        App.Server.OnConnectionChanged += OnServerConnectionChanged;

        ClassIdText.Text = "编号:" + ShortClassId(App.Settings.Classid);
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        PositionMagnetPanel();
        SetupTrayIcon();
        Win32.HideFromAltTab(this); // 从 Alt+Tab 隐藏(工具型浮窗)
        _ = App.Server.StartAsync();
        _ = App.Ipc.StartAsync();

        // 首次启动(服务器地址仍是默认值)时自动弹出设置引导
        if (App.Settings.NeedsSetup)
        {
            OpenSettings();
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_disposed)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private string ShortClassId(string classid)
        => classid.Length >= 6 ? classid[^6..] : classid;

    // ---- 磁吸盘定位:屏幕右缘垂直居中 ----
    // 关键:WorkingArea 与 Scaling 均为设备像素,Width 为 DIP,需先换算,
    // 否则在 125%/150% 缩放下会偏到屏幕中间。
    private void PositionMagnetPanel()
    {
        var screen = Screens.Primary;
        if (screen == null) return;
        var bounds = screen.WorkingArea;          // 设备像素
        var scale = screen.Scaling;               // 缩放比例
        var wDip = Width;
        var hDip = Height;
        var xDevice = bounds.X + bounds.Width - (int)(wDip * scale);
        var yDevice = bounds.Y + (bounds.Height - (int)(hDip * scale)) / 2;
        Position = new PixelPoint(xDevice, yDevice);
    }

    // ---- 折叠/展开(右缘锚定,宽度与高度同时变化) ----
    private void SetExpanded(bool expanded)
    {
        if (_expanded == expanded) return;
        _expanded = expanded;

        var screen = Screens.Primary;
        var newWidth = expanded ? ExpandedWidth : CollapsedWidth;
        var newHeight = expanded ? ExpandedHeight : CollapsedHeight;

        if (screen != null)
        {
            var scale = screen.Scaling;
            var bounds = screen.WorkingArea; // PixelRect,设备像素
            var wDevice = (int)(newWidth * scale);
            var hDevice = (int)(newHeight * scale);
            var xDevice = bounds.X + bounds.Width - wDevice;
            var yDevice = bounds.Y + (bounds.Height - hDevice) / 2;
            Width = newWidth;
            Height = newHeight;
            Position = new PixelPoint(xDevice, yDevice);
        }
        else
        {
            Width = newWidth;
            Height = newHeight;
        }

        ExpandedPanel.IsVisible = expanded;
        CollapsedBar.IsVisible = !expanded;
    }

    // ---- 点击展开 / 收起 ----
    private void OnCollapsedBarPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
        => SetExpanded(true);

    private void OnCollapseClicked(object? sender, RoutedEventArgs e)
        => SetExpanded(false);

    private void OnSettingsClicked(object? sender, RoutedEventArgs e)
        => OpenSettings();

    private void OpenSettings()
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow();
            // 窗口关闭后置空引用,避免再次 Show 已关闭窗口导致崩溃
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    // ---- 托盘图标(Avalonia 原生 TrayIcon) ----
    private void SetupTrayIcon()
    {
        var menu = new NativeMenu();
        var showItem = new NativeMenuItem("显示磁吸盘");
        showItem.Click += (_, _) => Dispatcher.UIThread.Post(ShowMagnet);
        var settingsItem = new NativeMenuItem("设置");
        settingsItem.Click += (_, _) => Dispatcher.UIThread.Post(OpenSettings);
        var exitItem = new NativeMenuItem("退出");
        exitItem.Click += (_, _) => Dispatcher.UIThread.Post(ExitApp);
        menu.Items.Add(showItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            ToolTipText = "教室呼叫显示端",
            Menu = menu,
            IsVisible = true,
        };
        _trayIcon.Clicked += (_, _) => Dispatcher.UIThread.Post(ShowMagnet);
    }

    private void ShowMagnet()
    {
        Show();
        Activate();
        SetExpanded(true); // 托盘点击/双击:直接展开
        PositionMagnetPanel();
    }

    private void ExitApp()
    {
        _disposed = true;
        App.Player?.Dispose();
        App.Ipc?.Dispose();
        App.Server?.Stop();
        if (_trayIcon != null)
        {
            _trayIcon.IsVisible = false;
            _trayIcon = null;
        }
        _playerWindow?.Close();
        _settingsWindow?.Close();
        Close();
    }

    // ---- 事件处理 ----

    private void OnPhaseChanged(PlayerPhase phase)
    {
        Dispatcher.UIThread.Post(() =>
        {
            switch (phase)
            {
                case PlayerPhase.InClass:
                    PhaseText.Text = "上课中";
                    PhaseDetailText.Text = "呼叫将静默排队";
                    DismissButton.Background = new SolidColorBrush(Color.Parse("#34C759"));
                    DismissButton.IsEnabled = true;
                    break;
                case PlayerPhase.Buffering:
                    PhaseText.Text = "待缓冲";
                    PhaseDetailText.Text = "确认下课,缓冲计时中";
                    DismissButton.IsEnabled = false;
                    break;
                case PlayerPhase.Breaking:
                    PhaseText.Text = "课间播报中";
                    PhaseDetailText.Text = "正在逐条播报";
                    DismissButton.Background = new SolidColorBrush(Color.Parse("#8E8E93"));
                    DismissButton.IsEnabled = false;
                    break;
                case PlayerPhase.AfterSchool:
                    PhaseText.Text = "放学播报中";
                    PhaseDetailText.Text = "自动播完所有剩余";
                    DismissButton.Background = new SolidColorBrush(Color.Parse("#8E8E93"));
                    DismissButton.IsEnabled = false;
                    break;
            }
        });
    }

    private void OnNowPlaying(PlaybackRequest? req)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (req == null)
            {
                _playerWindow?.HidePlayer();
            }
            else
            {
                if (_playerWindow == null)
                {
                    _playerWindow = new FullscreenPlayer();
                }
                _playerWindow.Play(req);
            }
        });
    }

    private void OnQueueCountChanged(int count)
    {
        Dispatcher.UIThread.Post(() =>
        {
            QueueCountText.Text = count.ToString();
            BadgeText.Text = count > 99 ? "99+" : count.ToString();
            Badge.IsVisible = count > 0;
        });
    }

    private void OnStatusText(string text)
    {
        Dispatcher.UIThread.Post(() => StatusText.Text = text);
    }

    private void OnBufferCountdown(TimeSpan remaining)
    {
        Dispatcher.UIThread.Post(() =>
        {
            PhaseDetailText.Text = remaining.TotalSeconds > 0
                ? $"缓冲 {(int)remaining.TotalSeconds} 秒后开始播报"
                : "即将开始播报";
        });
    }

    private void OnIpcConnectionChanged(bool connected)
    {
        Dispatcher.UIThread.Post(() =>
        {
            IpcText.Text = connected ? "已连接" : "未连接(手动模式)";
            IpcText.Foreground = connected
                ? new SolidColorBrush(Color.Parse("#34C759"))
                : new SolidColorBrush(Color.Parse("#8E8E93"));
            UpdateBreakingText();
        });
    }

    private void OnServerConnectionChanged(bool connected)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ServerText.Text = connected ? "已连接" : "未连接";
            ServerText.Foreground = connected
                ? new SolidColorBrush(Color.Parse("#34C759"))
                : new SolidColorBrush(Color.Parse("#FF3B30"));
        });
    }

    private void UpdateBreakingText()
    {
        if (!App.Ipc.IsConnected)
        {
            // 无 ClassIsland:纯手动模式,无课间倒计时
            BreakingText.Text = "手动";
            return;
        }
        var left = App.Ipc.BreakingTimeLeft;
        BreakingText.Text = left > TimeSpan.Zero ? $"{left.Minutes:00}:{left.Seconds:00}" : "--:--";
    }

    // ---- 按钮 ----

    private void OnDismissClicked(object? sender, RoutedEventArgs e)
    {
        App.Player.ConfirmDismiss();
    }

    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null)
        {
            await clipboard.SetTextAsync(App.Settings.Classid);
        }
        StatusText.Text = "已复制完整编号";
    }
}
