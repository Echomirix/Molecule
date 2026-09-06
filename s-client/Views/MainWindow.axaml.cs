using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using SClient.Models;
using SClient.Services;
using Color = Avalonia.Media.Color;

namespace SClient.Views;

public partial class MainWindow : Window
{
    private FullscreenPlayer? _playerWindow;
    private TrayIcon? _trayIcon;
    private bool _disposed;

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

        ClassIdText.Text = "编号:" + ShortClassId(App.Settings.Classid);
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        PositionMagnetPanel();
        SetupTrayIcon();
        // 启动服务
        _ = App.Server.StartAsync();
        _ = App.Ipc.StartAsync();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // 关闭时最小化到托盘(不退出)
        if (!_disposed)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private string ShortClassId(string classid)
        => classid.Length >= 6 ? classid[^6..] : classid;

    // ---- 磁吸盘位置:屏幕右侧垂直居中 ----
    private void PositionMagnetPanel()
    {
        var screen = Screens.Primary;
        if (screen == null) return;
        var bounds = screen.WorkingArea;
        var scale = screen.Scaling;
        var w = Width * scale;
        var h = Height * scale;
        Position = new PixelPoint(
            (int)(bounds.X + bounds.Width / scale - Width),
            (int)(bounds.Y + bounds.Height / scale / 2 - Height / 2)
        );
    }

    // ---- 托盘图标(Avalonia 原生 TrayIcon) ----
    private void SetupTrayIcon()
    {
        var menu = new NativeMenu();
        var showItem = new NativeMenuItem("显示磁吸盘");
        showItem.Click += (_, _) => Dispatcher.UIThread.Post(ShowMagnet);
        var exitItem = new NativeMenuItem("退出");
        exitItem.Click += (_, _) => Dispatcher.UIThread.Post(ExitApp);
        menu.Items.Add(showItem);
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
        Dispatcher.UIThread.Post(() => QueueCountText.Text = count.ToString());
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
            IpcText.Text = connected ? "已连接" : "等待 ClassIsland 启动…";
            IpcText.Foreground = connected
                ? new SolidColorBrush(Color.Parse("#34C759"))
                : new SolidColorBrush(Color.Parse("#FF9500"));
            if (connected)
            {
                UpdateBreakingText();
            }
            else
            {
                BreakingText.Text = "--:--";
            }
        });
    }

    private void UpdateBreakingText()
    {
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
