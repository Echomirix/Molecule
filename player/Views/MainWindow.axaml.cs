using System.Diagnostics;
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
    private const double CollapsedHeight = 60;
    private const double ExpandedWidth = 320;
    private static readonly TimeSpan PanelAnimationDuration = TimeSpan.FromMilliseconds(220);
    private CancellationTokenSource? _panelAnimationCts;

    /// <summary>超过此距离即开始拖动，轻微手抖仍视为点击。</summary>
    private const double DragMoveTolerance = 6;


    /// <summary>指针停在面板上时,8 秒内无点击即收回</summary>
    private static readonly TimeSpan AutoCollapseIdle = TimeSpan.FromSeconds(8);

    // ---- 按住移动或长按拖动(仅垂直,位置持久化到设置) ----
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
    private double? _anchorYDevice; // 折叠挂件中心的屏幕坐标，不随面板高度变化
    private PixelPoint _pressCursor;
    private int _pressWindowY;
    private IPointer? _capturedPointer;
    private bool _dragMoved;
    private bool _dragging; // 已进入拖动
    private bool _expanded;
    private DateTime _lastActivityUtc = DateTime.UtcNow;

    private FullscreenPlayer? _playerWindow;
    private bool _pointerEnteredOnce;

    // 托盘唤起后指针还在面板外时，走空闲倒计时，不立即收回。
    private bool _pointerInside;
    private bool _positionReady;
    private bool _pressing; // 指针已按下,等待"长按/点击"判定
    private SettingsWindow? _settingsWindow;
    private WindowsTrayMenu? _trayMenu;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += (_, _) => _trayMenu?.Dispose();

        // 订阅播放器事件
        App.Player.OnPhaseChanged += OnPhaseChanged;
        App.Player.OnNowPlayingChanged += OnNowPlaying;
        App.Player.OnQueueCountChanged += OnQueueCountChanged;
        App.Player.OnStatusText += OnStatusText;
        App.Player.OnBufferCountdown += OnBufferCountdown;
        App.Ipc.OnConnectionChanged += OnIpcConnectionChanged;
        App.Channel.OnConnectionChanged += OnServerConnectionChanged;

        // 自动收回:巡检光标位置 + 8 秒空闲计时
        //  - 指针从面板上移开 → 立即收回
        //  - 指针停在面板上(或托盘唤起后一直没进面板)→ 8 秒内无点击则收回
        _autoCollapseTimer.Tick += OnInteractionTick;
        // handledEventsToo: true —— 点击即使已被子控件(如 ScrollViewer)处理也要收到,用于续期
        AddHandler(PointerPressedEvent, OnPanelClicked, handledEventsToo: true);

        // 点击展开；按住移动或长按拖动。
        _longPressTimer.Tick += OnLongPressTick;
        AddHandler(PointerPressedEvent, OnWidgetPressed, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnWidgetMoved, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnWidgetReleased, handledEventsToo: true);
        PointerCaptureLost += OnWidgetCaptureLost;

        // 尺寸动画过程中逐帧把窗口贴回右缘,避免动画期间位置漂移
        SizeChanged += OnWindowSizeChanged;

        ClassIdText.Text = "编号:" + ShortClassId(App.Settings.Classid);
        UpdatePlaybackControls(App.Player.Phase);
        UpdateIpcConnectionText(App.Ipc.IsConnected);
    }

    private void OnInteractionTick(object? sender, EventArgs e)
    {
        if (!_expanded) return;
        if (_pressing || _dragging) return; // 按住及拖动期间不自动收回
        if (_panelAnimationCts != null) return;

        // 面板展开期间让课时信息跟着走(CI 状态每秒都会刷新)
        UpdateIpcStateText();
        UpdateBreakingText();

        var inside = Win32.IsCursorOverWindow(this);
        if (inside != _pointerInside)
        {
            _pointerInside = inside;
            if (inside)
            {
                // 指针进入面板:重新开始空闲计时。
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
        // 面板上发生点击 → 重新开始空闲计时。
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
        UpdateExpandedPanelHeight();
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
        FinishPointerGesture(savePosition: true);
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
    ///     PanelY 始终是折叠挂件顶部；展开时围绕其中心扩展，贴边时只钳制大面板。
    /// </summary>
    private void UpdatePositionForSize()
    {
        var screen = Screens.Primary;
        if (screen == null) return;
        var bounds = screen.WorkingArea; // 设备像素
        var scale = screen.Scaling; // 缩放比例
        var wDip = Width;
        var hDip = Height;
        var hDevice = (int)Math.Round(hDip * scale);
        var halfCollapsed = CollapsedHeight * scale / 2;
        _anchorYDevice ??= App.Settings.PanelY >= 0
            ? App.Settings.PanelY + halfCollapsed
            : bounds.Y + bounds.Height / 2d;
        _anchorYDevice = Math.Clamp(_anchorYDevice.Value, bounds.Y + halfCollapsed,
            bounds.Y + Math.Max(halfCollapsed, bounds.Height - halfCollapsed));
        var xDevice = bounds.X + bounds.Width - (int)Math.Round(wDip * scale);
        var yDevice = (int)Math.Round(_anchorYDevice.Value - hDevice / 2d);

        // 钳制:分辨率或缩放变化后,记录的位置可能已落在屏幕外
        var maxY = bounds.Y + Math.Max(0, bounds.Height - hDevice);
        Position = new PixelPoint(xDevice, Math.Clamp(yDevice, bounds.Y, maxY));
        // 小挂件在动画中仍留在原屏幕位置，避免随大面板的居中或边界钳制滑动。
        var barTop = (_anchorYDevice.Value - Position.Y) / scale - CollapsedHeight / 2;
        CollapsedBar.Margin = new Thickness(0, Math.Clamp(barTop, 0, Math.Max(0, Height - CollapsedHeight)), 0, 0);
    }

    // ---- 折叠/展开(右缘锚定,宽度与高度同时变化) ----
    private void SetExpanded(bool expanded)
    {
        if (_expanded == expanded) return;
        _expanded = expanded;

        if (expanded)
        {
            // 立即刷新一次,避免展开后先显示上一次的旧值
            UpdateIpcStateText();
            UpdateBreakingText();
            UpdateExpandedPanelHeight(animate: false);

            // 托盘唤起时指针在面板外，不立即收回。
            _pointerInside = Win32.IsCursorOverWindow(this);
            _pointerEnteredOnce = _pointerInside;
            _lastActivityUtc = DateTime.UtcNow;
            _autoCollapseTimer.Start();
        }
        else
        {
            _autoCollapseTimer.Stop();
        }

        _ = AnimatePanelAsync();
    }

    /// <summary>按内容测量高度；隐藏下课按钮后不保留空位，小屏幕仍可滚动。</summary>
    private void UpdateExpandedPanelHeight(bool animate = true)
    {
        var width = ExpandedWidth - ExpandedPanel.Padding.Left - ExpandedPanel.Padding.Right;
        ExpandedHeader.Measure(new Size(width, double.PositiveInfinity));
        ExpandedContent.Measure(new Size(width, double.PositiveInfinity));
        var desired = ExpandedHeader.DesiredSize.Height + ExpandedContent.DesiredSize.Height
                      + ExpandedPanel.Padding.Top + ExpandedPanel.Padding.Bottom;
        var screen = Screens.Primary;
        var available = screen == null ? 600 : screen.WorkingArea.Height / screen.Scaling - 16;
        var height = Math.Clamp(Math.Ceiling(desired), CollapsedHeight, Math.Max(CollapsedHeight, available));
        if (Math.Abs(ExpandedPanel.Height - height) < 1) return;
        ExpandedPanel.Height = height;
        if (_expanded && animate) _ = AnimatePanelAsync();
    }

    /// <summary>直接驱动原生窗口尺寸和淡入淡出；快速反向操作从当前帧继续。</summary>
    private async Task AnimatePanelAsync()
    {
        _panelAnimationCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _panelAnimationCts = cts;
        var token = cts.Token;
        var fromWidth = Width;
        var fromHeight = Height;
        var fromOpacity = ExpandedPanel.Opacity;
        var targetWidth = _expanded ? ExpandedWidth : CollapsedWidth;
        var targetHeight = _expanded ? ExpandedPanel.Height : CollapsedHeight;
        var targetOpacity = _expanded ? 1d : 0d;
        CollapsedBar.IsVisible = true;
        ExpandedPanel.IsVisible = true;
        CollapsedBar.IsHitTestVisible = !_expanded;
        ExpandedPanel.IsHitTestVisible = _expanded;
        var started = Stopwatch.GetTimestamp();
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var progress = Math.Clamp(Stopwatch.GetElapsedTime(started).TotalMilliseconds
                                          / PanelAnimationDuration.TotalMilliseconds, 0, 1);
                var eased = 1 - Math.Pow(1 - progress, 3);
                Width = fromWidth + (targetWidth - fromWidth) * eased;
                Height = fromHeight + (targetHeight - fromHeight) * eased;
                ExpandedPanel.Opacity = fromOpacity + (targetOpacity - fromOpacity) * eased;
                CollapsedBar.Opacity = 1 - ExpandedPanel.Opacity;
                UpdatePositionForSize();
                if (progress >= 1) break;
                await Task.Delay(16, token);
            }

            ExpandedPanel.IsVisible = _expanded;
            CollapsedBar.IsVisible = !_expanded;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_panelAnimationCts, cts)) _panelAnimationCts = null;
        }
    }

    // ---- 点击展开 / 按住拖动 / 收起 ----

    /// <summary>按下:只记录起点并开始长按计时(真正的"点击"在松开时判定)</summary>
    private void OnWidgetPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_pressing || _panelAnimationCts != null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (!CanStartDrag(e.Source as Visual)) return; // 按钮 / 滚动区域不作为拖动把手

        _pressing = true;
        _pressCursor = this.PointToScreen(e.GetPosition(this));
        _pressWindowY = Position.Y;
        _dragMoved = false;
        _capturedPointer = e.Pointer;
        _longPressTimer.Stop();
        _longPressTimer.Start();
        // 捕获指针:窗口移动/指针移出窗口后仍能收到 Moved 与 Released
        e.Pointer.Capture(this);
    }

    private void OnLongPressTick(object? sender, EventArgs e)
    {
        _longPressTimer.Stop();
        if (!_pressing) return;

        StartDragging();
    }

    private void StartDragging()
    {
        _longPressTimer.Stop();
        _dragging = true;
        _lastActivityUtc = DateTime.UtcNow;
        Cursor = new Cursor(StandardCursorType.SizeNorthSouth);

        _dragStartY = _pressWindowY;
        _dragStartCursorY = _pressCursor.Y;
    }

    private void OnWidgetMoved(object? sender, PointerEventArgs e)
    {
        if (!_pressing) return;

        var cursor = this.PointToScreen(e.GetPosition(this));
        if (!_dragging)
        {
            var threshold = DragMoveTolerance * RenderScaling;
            if (Math.Abs(cursor.X - _pressCursor.X) < threshold &&
                Math.Abs(cursor.Y - _pressCursor.Y) < threshold) return;
            StartDragging();
        }

        // 拖动中:按光标位移垂直移动窗口
        var previous = Position;
        MoveVertically(_dragStartY + (cursor.Y - _dragStartCursorY));
        _dragMoved |= previous != Position;
        _lastActivityUtc = DateTime.UtcNow;
    }

    private void OnWidgetReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_pressing) return;

        if (FinishPointerGesture(savePosition: true)) return;

        // 未达长按时长 → 普通点击:展开
        if (!_expanded) SetExpanded(true);
    }

    private void OnWidgetCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_pressing) FinishPointerGesture(savePosition: true);
    }

    private bool FinishPointerGesture(bool savePosition)
    {
        var wasDragging = _dragging;
        var moved = _dragMoved;
        var pointer = _capturedPointer;
        _capturedPointer = null;
        _pressing = false;
        _dragging = false;
        _dragMoved = false;
        _longPressTimer.Stop();
        Cursor = Cursor.Default;
        pointer?.Capture(null);
        if (savePosition && moved && _anchorYDevice is { } anchor)
        {
            App.Settings.PanelY = (int)Math.Round(anchor - CollapsedHeight * RenderScaling / 2);
            App.Settings.Save();
        }
        _lastActivityUtc = DateTime.UtcNow;
        _pointerInside = Win32.IsCursorOverWindow(this);
        _pointerEnteredOnce |= _pointerInside;
        return wasDragging;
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
        var hDevice = (int)Math.Round(Height * screen.Scaling);
        var minY = area.Y;
        var maxY = area.Y + Math.Max(0, area.Height - hDevice);
        var top = Math.Clamp(yDevice, minY, maxY);
        _anchorYDevice = top + hDevice / 2d;
        UpdatePositionForSize();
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

    // ---- Windows 原生托盘图标：菜单直接使用屏幕设备像素定位 ----
    private void SetupTrayIcon()
    {
        _trayMenu ??= new WindowsTrayMenu(this, ShowMagnet, OpenSettings, ExitApp);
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
        FinishPointerGesture(savePosition: true);
        _disposed = true;
        _panelAnimationCts?.Cancel();
        _autoCollapseTimer.Stop();
        _playbackStatusTimer.Stop();
        Win32.SetTaskbarVisible(true); // 兜底恢复任务栏(全屏播报中退出时)
        App.Player?.Dispose();
        App.Ipc?.Dispose();
        App.Channel?.Stop();
        _trayMenu?.Dispose();
        _trayMenu = null;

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
        UpdateExpandedPanelHeight();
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
                if (_playerWindow == null)
                {
                    var player = new FullscreenPlayer();
                    player.Closed += (_, _) =>
                    {
                        if (ReferenceEquals(_playerWindow, player)) _playerWindow = null;
                    };
                    _playerWindow = player;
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
        Dispatcher.UIThread.Post(() =>
        {
            StatusText.Text = text;
            StatusText.IsVisible = !string.IsNullOrWhiteSpace(text);
            UpdateExpandedPanelHeight();
        });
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
