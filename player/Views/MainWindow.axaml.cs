using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Molecule.Player.Models;
using Molecule.Player.Utils;
using Color = Avalonia.Media.Color;

namespace Molecule.Player.Views;

public partial class MainWindow : Window
{
    // 折叠/展开两种尺寸(设备无关像素 DIP)
    private const double CollapsedWidth = 40;
    private const double CollapsedHeight = 240;
    private const double ExpandedWidth = 320;
    private const double ExpandedHeight = 480;

    /// <summary>未满长按前允许的抖动(DIP),超过即取消长按判定</summary>
    private const double DragMoveTolerance = 8;


    /// <summary>指针停在面板上时,8 秒内无点击即收回</summary>
    private static readonly TimeSpan AutoCollapseIdle = TimeSpan.FromSeconds(8);

    // ---- 长按拖动(仅垂直,位置持久化到设置) ----
    /// <summary>按住多久算长按(与"点击"区分开)</summary>
    private static readonly TimeSpan LongPressDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>巡检间隔:200ms 足够跟手,开销可忽略</summary>
    private readonly DispatcherTimer _autoCollapseTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    private readonly DispatcherTimer _longPressTimer = new() { Interval = LongPressDelay };
    private readonly DispatcherTimer _playbackStatusTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _lastStatusAttemptUtc = DateTime.MinValue;
    private string? _lastStatusKey;
    private bool _sendingPlaybackStatus;
    private bool _disposed;
    private int _dragStartCursorY; // 进入拖动时的光标 Y(设备像素)
    private int _dragStartY; // 进入拖动时的窗口 Y(设备像素)
    private bool _dragging; // 已进入拖动
    private bool _expanded;
    private DateTime _lastActivityUtc = DateTime.UtcNow;

    private FullscreenPlayer? _playerWindow;
    private bool _pointerEnteredOnce;

    // 展开状态巡检:指针是否停在面板上 / 展开后是否曾进入过面板(托盘唤起时指针在面板外,需要走 5 秒而非立即收回)
    private bool _pointerInside;
    private bool _positionReady;
    private Point _pressPoint; // 按下时的窗口内坐标(DIP)
    private bool _pressing; // 指针已按下,等待"长按/点击"判定
    private SettingsWindow? _settingsWindow;
    private TrayIcon? _trayIcon;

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
        App.Channel.OnConnectionChanged += OnServerConnectionChanged;

        // 自动收回:巡检光标位置 + 5 秒空闲计时
        //  - 指针从面板上移开 → 立即收回
        //  - 指针停在面板上(或托盘唤起后一直没进面板)→ 5 秒内无点击则收回
        _autoCollapseTimer.Tick += OnInteractionTick;
        // handledEventsToo: true —— 点击即使已被子控件(如 ScrollViewer)处理也要收到,用于续期
        AddHandler(PointerPressedEvent, OnPanelClicked, handledEventsToo: true);

        // 点击 = 展开;长按 = 拖动(见 OnWidgetPressed / OnWidgetMoved / OnWidgetReleased)
        _longPressTimer.Tick += OnLongPressTick;
        AddHandler(PointerPressedEvent, OnWidgetPressed, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnWidgetMoved, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnWidgetReleased, handledEventsToo: true);

        // 尺寸动画过程中逐帧把窗口贴回右缘,避免动画期间位置漂移
        SizeChanged += OnWindowSizeChanged;

        ClassIdText.Text = "编号:" + ShortClassId(App.Settings.Classid);
        UpdatePlaybackControls(App.Player.Phase);
        UpdateIpcConnectionText(App.Ipc.IsConnected);
    }

    private void OnInteractionTick(object? sender, EventArgs e)
    {
        if (!_expanded) return;
        if (_dragging) return; // 拖动中不自动收回

        // 面板展开期间让课时信息跟着走(CI 状态每秒都会刷新)
        UpdateIpcStateText();
        UpdateBreakingText();

        var inside = Win32.IsCursorOverWindow(this);
        if (inside != _pointerInside)
        {
            _pointerInside = inside;
            if (inside)
            {
                // 指针进入面板:开始"停留 5 秒"的计时
                _pointerEnteredOnce = true;
                _lastActivityUtc = DateTime.UtcNow;
            }
            else if (_pointerEnteredOnce)
            {
                // 指针离开面板 → 立即收回(托盘唤起时指针本就在面板外,不触发这条)
                SetExpanded(false);
                return;
            }
        }

        if (DateTime.UtcNow - _lastActivityUtc >= AutoCollapseIdle) SetExpanded(false);
    }

    private void OnPanelClicked(object? sender, RoutedEventArgs e)
    {
        // 面板上发生点击 → 5 秒重新计时
        if (!_expanded) return;
        _lastActivityUtc = DateTime.UtcNow;
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!_positionReady) return;
        UpdatePositionForSize();
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        PositionMagnetPanel();
        _positionReady = true;
        SetupTrayIcon();
        Win32.HideFromAltTab(this); // 从 Alt+Tab 隐藏(工具型浮窗)
        _ = App.Channel.StartAsync();
        _ = App.Ipc.StartAsync();
        _playbackStatusTimer.Tick += OnPlaybackStatusTick;
        _playbackStatusTimer.Start();

        // 首次启动(从未点过"保存")时自动弹出设置引导
        if (App.Settings.NeedsSetup) OpenSettings();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_disposed)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private async void OnPlaybackStatusTick(object? sender, EventArgs e)
    {
        if (_disposed || _sendingPlaybackStatus) return;
        var snapshot = App.Player.StatusSnapshot;
        var key = $"{snapshot.Phase}|{snapshot.Reason}|{snapshot.QueueCount}|{snapshot.ClassIslandConnected}";
        var idlePolling = App.Settings.EdgeMode && App.Settings.PollOnlyWhenBreaking &&
                          App.Ipc.CanJudgeDismiss && App.Player.Phase == PlayerPhase.InClass;
        var intervalSeconds = idlePolling ? App.Settings.IdlePollIntervalSafe
            : App.Settings.EdgeMode ? App.Settings.PollIntervalSafe : 30;
        var changed = key != _lastStatusKey;
        var elapsed = DateTime.UtcNow - _lastStatusAttemptUtc;
        if (elapsed < TimeSpan.FromSeconds(2)) return;
        if (!changed && (intervalSeconds == 0 || elapsed < TimeSpan.FromSeconds(intervalSeconds))) return;

        _lastStatusKey = key;
        _lastStatusAttemptUtc = DateTime.UtcNow;
        _sendingPlaybackStatus = true;
        try
        {
            await App.Channel.ReportStatusAsync(snapshot);
        }
        catch
        {
            // 状态展示失败后等待下轮刷新，播放结果由独立的回执队列处理。
        }
        finally
        {
            _sendingPlaybackStatus = false;
        }
    }

    private string ShortClassId(string classid)
    {
        return classid.Length >= 6 ? classid[^6..] : classid;
    }

    // ---- 磁吸盘定位:屏幕右缘垂直居中 ----
    // 关键:WorkingArea 与 Scaling 均为设备像素,Width 为 DIP,需先换算,
    // 否则在 125%/150% 缩放下会偏到屏幕中间。
    private void PositionMagnetPanel()
    {
        UpdatePositionForSize();
    }

    /// <summary>
    ///     按当前尺寸把窗口贴到主屏右缘(展开/收起动画期间逐帧调用)。
    ///     垂直方向:长按拖动过则用持久化的 PanelY,否则垂直居中。
    /// </summary>
    private void UpdatePositionForSize()
    {
        var screen = Screens.Primary;
        if (screen == null) return;
        var bounds = screen.WorkingArea; // 设备像素
        var scale = screen.Scaling; // 缩放比例
        var wDip = Width;
        var hDip = Height;
        var hDevice = (int)(hDip * scale);

        var xDevice = bounds.X + bounds.Width - (int)(wDip * scale);
        var yDevice = App.Settings.PanelY >= 0
            ? App.Settings.PanelY
            : bounds.Y + (bounds.Height - hDevice) / 2;

        // 钳制:分辨率或缩放变化后,记录的位置可能已落在屏幕外
        var maxY = bounds.Y + Math.Max(0, bounds.Height - hDevice);
        Position = new PixelPoint(xDevice, Math.Clamp(yDevice, bounds.Y, maxY));
    }

    // ---- 折叠/展开(右缘锚定,宽度与高度同时变化) ----
    private async void SetExpanded(bool expanded)
    {
        if (_expanded == expanded) return;
        _expanded = expanded;

        if (expanded)
        {
            CollapsedBar.IsVisible = false;
            ExpandedPanel.IsVisible = true;
            ExpandedPanel.Opacity = 1; // 触发淡入(XAML 里挂有 Opacity 过渡)

            // 立即刷新一次,避免展开后先显示上一次的旧值
            UpdateIpcStateText();
            UpdateBreakingText();

            // 记录初始指针状态:点磁吸条展开时指针已在面板上;托盘唤起时在面板外(不立即收回,走 5 秒)
            _pointerInside = Win32.IsCursorOverWindow(this);
            _pointerEnteredOnce = _pointerInside;
            _lastActivityUtc = DateTime.UtcNow;
            _autoCollapseTimer.Start();
        }
        else
        {
            ExpandedPanel.Opacity = 0; // 触发淡出
            _autoCollapseTimer.Stop();
        }

        // 尺寸变化由 XAML 的 Width/Height 过渡平滑驱动;位置随尺寸在 SizeChanged 里逐帧重算
        Width = expanded ? ExpandedWidth : CollapsedWidth;
        Height = expanded ? ExpandedHeight : CollapsedHeight;
        UpdatePositionForSize();

        if (!expanded)
        {
            // 等淡出结束再隐藏面板,否则它会盖住折叠条的点击
            await Task.Delay(200);
            if (!_expanded)
            {
                ExpandedPanel.IsVisible = false;
                CollapsedBar.IsVisible = true;
            }
        }
    }

    // ---- 点击展开 / 长按拖动 / 收起 ----

    /// <summary>按下:只记录起点并开始长按计时(真正的"点击"在松开时判定)</summary>
    private void OnWidgetPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_dragging) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (!CanStartDrag(e.Source as Visual)) return; // 按钮 / 滚动区域不作为拖动把手

        _pressing = true;
        _pressPoint = e.GetPosition(this);
        _longPressTimer.Stop();
        _longPressTimer.Start();
        // 捕获指针:窗口移动/指针移出窗口后仍能收到 Moved 与 Released
        e.Pointer.Capture(this);
    }

    private void OnLongPressTick(object? sender, EventArgs e)
    {
        _longPressTimer.Stop();
        if (!_pressing) return;

        _dragging = true;
        _lastActivityUtc = DateTime.UtcNow;
        Cursor = new Cursor(StandardCursorType.SizeNorthSouth);

        _dragStartY = Position.Y;
        _dragStartCursorY = Win32.GetCursorPosition()?.Y ?? 0;
    }

    private void OnWidgetMoved(object? sender, PointerEventArgs e)
    {
        if (!_pressing) return;

        if (!_dragging)
        {
            // 长按判定期间抖动过大 → 视为误触,取消本次判定
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _pressPoint.X) > DragMoveTolerance ||
                Math.Abs(p.Y - _pressPoint.Y) > DragMoveTolerance)
            {
                _longPressTimer.Stop();
                _pressing = false;
                e.Pointer.Capture(null);
            }

            return;
        }

        // 拖动中:按光标位移垂直移动窗口
        var cursor = Win32.GetCursorPosition();
        if (cursor == null) return;
        MoveVertically(_dragStartY + (cursor.Value.Y - _dragStartCursorY));
        _lastActivityUtc = DateTime.UtcNow;
    }

    private void OnWidgetReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_pressing) return;

        _longPressTimer.Stop();
        _pressing = false;
        e.Pointer.Capture(null);

        if (_dragging)
        {
            _dragging = false;
            Cursor = Cursor.Default;
            // 持久化拖动后的位置
            App.Settings.PanelY = Position.Y;
            App.Settings.Save();
            _lastActivityUtc = DateTime.UtcNow;
            _pointerInside = true; // 刚交互过,别立刻因"指针离开"收回
            return;
        }

        // 未达长按时长 → 普通点击:展开
        if (!_expanded) SetExpanded(true);
    }

    /// <summary>按钮与滚动区域(及其子元素)不作为拖动把手,避免和点击/滚动冲突</summary>
    private static bool CanStartDrag(Visual? source)
    {
        for (var v = source; v != null; v = v.GetVisualParent())
        {
            if (v is Button or ScrollViewer) return false;
            if (v is Window) break;
        }

        return true;
    }

    /// <summary>垂直移动窗口到指定设备像素 Y,并钳制在屏幕工作区内</summary>
    private void MoveVertically(int yDevice)
    {
        var screen = Screens.Primary;
        if (screen == null) return;
        var area = screen.WorkingArea;
        var hDevice = (int)(Height * screen.Scaling);
        var minY = area.Y;
        var maxY = area.Y + Math.Max(0, area.Height - hDevice);
        Position = new PixelPoint(Position.X, Math.Clamp(yDevice, minY, maxY));
    }

    private void OnCollapseClicked(object? sender, RoutedEventArgs e)
    {
        SetExpanded(false);
    }

    private void OnSettingsClicked(object? sender, RoutedEventArgs e)
    {
        OpenSettings();
    }

    private void OpenSettings()
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow();
            // 窗口关闭后置空引用,避免再次 Show 已关闭窗口导致崩溃
            _settingsWindow.SettingsSaved += () =>
            {
                UpdatePlaybackControls(App.Player.Phase);
                UpdateIpcConnectionText(App.Ipc.IsConnected);
                UpdateIpcStateText();
                UpdateBreakingText();
            };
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
            ToolTipText = "Molecule",
            Icon = this.Icon, // 复用窗口图标(来自 Assets/app.png)
            Menu = menu,
            IsVisible = true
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
        _autoCollapseTimer.Stop();
        _playbackStatusTimer.Stop();
        Win32.SetTaskbarVisible(true); // 兜底恢复任务栏(全屏播报中退出时)
        App.Player?.Dispose();
        App.Ipc?.Dispose();
        App.Channel?.Stop();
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
        Dispatcher.UIThread.Post(() => UpdatePlaybackControls(phase));
    }

    private void UpdatePlaybackControls(PlayerPhase phase)
    {
        DismissButton.IsVisible = App.Settings.RequireDismissConfirmation;
        DismissButton.IsEnabled = phase == PlayerPhase.InClass;
        DismissButton.Background = new SolidColorBrush(Color.Parse(DismissButton.IsEnabled ? "#34C759" : "#8E8E93"));
        (PhaseText.Text, PhaseDetailText.Text) = phase switch
        {
            PlayerPhase.Buffering => ("下课缓冲", "缓冲计时中"),
            PlayerPhase.Breaking => ("课间", "按队列顺序播报"),
            PlayerPhase.AfterSchool => ("放学", "自动播完剩余队列"),
            _ => ("等待下课", "呼叫静默排队")
        };
    }

    private void OnNowPlaying(PlaybackRequest? req)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            if (req == null)
            {
                _playerWindow?.HidePlayer();
            }
            else
            {
                if (_playerWindow == null) _playerWindow = new FullscreenPlayer();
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
                ? $"缓冲 {Math.Ceiling(remaining.TotalSeconds)} 秒后开始播报"
                : "即将开始播报";
        });
    }

    private void OnIpcConnectionChanged(bool connected)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateIpcConnectionText(connected);
            IpcText.Foreground = connected
                ? new SolidColorBrush(Color.Parse("#34C759"))
                : new SolidColorBrush(Color.Parse("#8E8E93"));
            UpdateIpcStateText();
            UpdateBreakingText();
        });
    }

    private void UpdateIpcConnectionText(bool connected)
    {
        IpcText.Text = connected ? "已连接"
            : App.Settings.RequireDismissConfirmation ? "未连接（手动模式）" : "未连接（等待课表）";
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

    /// <summary>刷新"上下课"一栏:展示 ClassIsland 当前的上课/课间/放学状态</summary>
    private void UpdateIpcStateText()
    {
        IpcText.Text = App.Ipc.StateText;

        var color = !App.Ipc.IsConnected ? "#8E8E93"
            : App.Ipc.IsAfterSchool ? "#FF9500"
            : App.Ipc.IsBreaking ? "#34C759"
            : App.Ipc.IsOnClass ? "#0A84FF"
            : "#8E8E93";
        IpcText.Foreground = new SolidColorBrush(Color.Parse(color));
    }

    private void UpdateBreakingText()
    {
        if (!App.Ipc.IsConnected)
        {
            BreakingText.Text = App.Settings.RequireDismissConfirmation ? "手动" : "—";
            return;
        }

        // 只有课间状态才有"剩余课间"可算;无法判断时显示 --:--
        var left = App.Ipc.BreakingTimeLeft;
        BreakingText.Text = left is { } remain && remain > TimeSpan.Zero
            ? $"{(int)remain.TotalMinutes:00}:{remain.Seconds:00}"
            : "--:--";
    }

    // ---- 按钮 ----

    private void OnDismissClicked(object? sender, RoutedEventArgs e)
    {
        App.Player.ConfirmDismiss();
    }

    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard != null) await clipboard.SetTextAsync(App.Settings.Classid);
        StatusText.Text = "已复制完整编号";
    }
}
