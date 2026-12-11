using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using NAudio.Wave;
using Molecule.Player.Models;
using Molecule.Player.Services;
using Molecule.Player.Utils;

namespace Molecule.Player.Views;

public partial class FullscreenPlayer : Window
{
    /// <summary>双击判定窗口</summary>
    private static readonly TimeSpan DoubleClickWindow = TimeSpan.FromMilliseconds(500);

    private CancellationTokenSource? _animCts;
    private CancellationTokenSource? _clockCts;
    private CancellationTokenSource? _requestCts;
    private PlaybackRequest? _activeRequest;

    /// <summary>当前播报的内容(双击收起后用它弹通知)</summary>
    private CallItem? _currentCall;

    private long? _lastPress;
    private double _rippleCenterX;
    private double _rippleCenterY;

    private double _rippleDiameter;
    private IWavePlayer? _waveOut;
    private WaveStream? _waveStream; // 持有 WaveStream 以便释放

    // ---- 语音重复播放(次数 / 间隔见设置) ----
    private CancellationTokenSource? _audioRepeatCts;
    private TaskCompletionSource<bool>? _audioCompletion;
    private string? _audioPath;
    private int _audioRemaining; // 本次播报还剩几遍没播
    private PlaybackVolumeBoost? _volumeBoost;
    private DispatcherTimer? _volumeBoostTimer;
    private int _playbackVolume;

    public FullscreenPlayer()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
        PointerPressed += OnPlayerPressed; // 播报中双击屏幕 → 收起并弹通知
    }

    private ScaleTransform RippleScaleTransform => (ScaleTransform)Ripple.RenderTransform!;

    private void OnLoaded(object? sender, EventArgs e)
    {
        ApplyScreenMode();
        Win32.HideFromAltTab(this);
        // 确保布局完成后再计算涟漪几何
        Dispatcher.UIThread.Post(ComputeRippleGeometry, DispatcherPriority.Loaded);
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ComputeRippleGeometry();
    }

    private void ApplyScreenMode()
    {
        var screens = Screens.All;
        if (screens.Count == 0) return;
        var mode = App.Settings?.ScreenMode ?? 0;
        var screen = mode switch
        {
            1 => screens.Count > 1 ? screens[1] : screens[0],
            _ => screens[0]
        };
        // 手动铺满目标屏：透明窗口不能使用 Maximized（Windows 最大化会忽略透明），用 Normal + 显式尺寸
        var bounds = screen.Bounds; // 设备像素
        var scale = screen.Scaling;
        WindowState = WindowState.Normal;
        Width = bounds.Width / scale;
        Height = bounds.Height / scale;
        Position = new PixelPoint(bounds.X, bounds.Y);
    }

    /// <summary>计算涟漪几何：圆心位于屏幕上边缘中点，直径覆盖全屏。</summary>
    private void ComputeRippleGeometry()
    {
        var w = Width; // DIP
        var h = Height; // DIP
        if (w <= 0 || h <= 0) return; // 布局未就绪时跳过

        _rippleCenterX = w / 2;
        _rippleCenterY = 0;
        // 最远点在屏幕底角，留出 5% 余量覆盖整屏。
        var radius = Math.Sqrt(w / 2 * (w / 2) + h * h) * 1.05;
        _rippleDiameter = radius * 2;

        Ripple.Width = _rippleDiameter;
        Ripple.Height = _rippleDiameter;
        Canvas.SetLeft(Ripple, _rippleCenterX - _rippleDiameter / 2);
        Canvas.SetTop(Ripple, _rippleCenterY - _rippleDiameter / 2);

        var t = RippleScaleTransform;
        t.ScaleX = 0;
        t.ScaleY = 0;
    }

    public void Play(PlaybackRequest req)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                CancelActivePlayback();
                var requestCts = new CancellationTokenSource();
                _requestCts = requestCts;
                _activeRequest = req;
                var isNotice = req.Call.IsNotice;
                _currentCall = req.Call;
                _lastPress = null;

                // 呼叫模式内容
                StudentText.Text = req.Call.StudentName;
                LocationText.Text = req.Call.Location;
                ReasonText.Text = string.IsNullOrEmpty(req.Call.Reason) ? "" : $"事由:{req.Call.Reason}";
                TeacherText.Text = string.IsNullOrEmpty(req.Call.TeacherName) ? "" : $"{req.Call.TeacherName}呼叫";

                // 通知模式内容
                // 与学生姓名共用基础字号和缩放画布；超长通知由 Viewbox 等比缩小。
                NoticeText.Text = req.Call.Content;
                NoticeFromText.Text = string.IsNullOrEmpty(req.Call.TeacherName) ? "" : $"{req.Call.TeacherName} · 通知";

                // 两种版式互斥
                CallPanel.IsVisible = !isNotice;
                NoticePanel.IsVisible = isNotice;

                StartClock();

                // 全屏播报期间隐藏 Windows 任务栏(与 AnimateRippleAsync 收起时的恢复配对)
                Win32.SetTaskbarVisible(false);

                if (!IsVisible) Show();
                Activate();

                // 确保铺满目标屏（若屏幕模式可能变化，重新应用）
                ApplyScreenMode();
                // 重新计算几何（屏幕尺寸可能变化）
                ComputeRippleGeometry();

                // 涟漪入场：从屏幕上边缘中点扩散覆盖全屏
                ContentLayer.Opacity = 0;
                var t0 = RippleScaleTransform;
                t0.ScaleX = 0;
                t0.ScaleY = 0;
                _ = AnimateRippleAsync(0.0, 1.0, 450, RippleEase, 0.0, 1.0);

                _ = CompletePlaybackAsync(req, requestCts.Token);
            }
            catch
            {
                if (ReferenceEquals(_activeRequest, req))
                {
                    CancelActivePlayback();
                    _currentCall = null;
                    _clockCts?.Cancel();
                    if (IsVisible) Hide();
                    Win32.SetTaskbarVisible(true);
                }
                req.Cancel();
            }
        });
    }

    private async Task CompletePlaybackAsync(PlaybackRequest request, CancellationToken token)
    {
        try
        {
            // PlayAudio 仅在所有重复播放和间隔结束后完成；无音频或失败时由请求保留阅读时间兜底。
            await request.WaitUntilCanDismissAsync(PlayAudio(request.AudioPath), token);

            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(_activeRequest, request) && IsVisible)
                await DismissAsync();

            if (ReferenceEquals(_activeRequest, request)) request.Complete();
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            request.Cancel();
        }
        finally
        {
            request.Cancel();
            if (ReferenceEquals(_activeRequest, request))
            {
                _activeRequest = null;
                var cts = _requestCts;
                _requestCts = null;
                cts?.Dispose();
            }
        }
    }

    private void CancelActivePlayback()
    {
        var cts = _requestCts;
        _requestCts = null;
        cts?.Cancel();
        cts?.Dispose();
        _activeRequest?.Cancel();
        _activeRequest = null;
        StopAudio();
    }

    public void HidePlayer()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_currentCall == null && _activeRequest == null) return;
            var hasVisibleCall = _currentCall != null;
            CancelActivePlayback();
            if (hasVisibleCall) _ = DismissAsync();
        });
    }

    private Task<bool> DismissAsync()
    {
        if (!IsVisible || _currentCall == null) return Task.FromResult(false);
        _currentCall = null;
        _clockCts?.Cancel();
        return AnimateRippleAsync(RippleScaleTransform.ScaleX, 0.0, 450, RippleEaseOut,
            ContentLayer.Opacity, 0.0, hideAtEnd: true);
    }

    /// <summary>播报过程中"点击两次屏幕":双击判定后收起全屏广播</summary>
    private void OnPlayerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsVisible || _currentCall is not { } call) return;
        if (e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        var now = Stopwatch.GetTimestamp();
        if (_lastPress is { } previous && Stopwatch.GetElapsedTime(previous, now) <= DoubleClickWindow)
        {
            _lastPress = null;
            _ = DismissToToastAsync(call);
        }
        else
        {
            _lastPress = now;
        }
    }

    /// <summary>
    ///     双击收起:先淡出全屏广播,等窗口真正隐藏后再发 Windows 原生通知。
    ///
    ///     顺序很关键:教室播报端播报时是"无边框 + 铺满屏幕 + 隐藏任务栏"的窗口,
    ///     会被 Windows 判定为全屏应用,而专注助手的"全屏时"自动规则会在此刻
    ///     抑制通知 —— 实测表现就是"不播报时通知能弹,一播报怎么都不弹"。
    ///     所以必须先收起画面、退出全屏状态,再发通知。
    ///
    ///     双击始终收起全屏。通知发送失败时静默忽略,避免用户被全屏画面困住。
    /// </summary>
    private async Task DismissToToastAsync(CallItem call)
    {
        var title = call.IsNotice ? "教室通知" : "呼叫学生";
        var body = call.IsNotice
            ? call.Content
            : $"{call.StudentName} 请到 {call.Location}"
              + (string.IsNullOrEmpty(call.Reason) ? "" : $" · {call.Reason}");

        if (!await DismissAsync()) return;
        // 留出时间让系统识别窗口已退出全屏。
        await Task.Delay(350);
        if (!IsVisible) NativeToast.TryShow(title, body);
    }

    // ---- 涟漪动画（手动 lerp，16ms 步进） ----

    private double RippleEase(double t)
    {
        return 1 - Math.Pow(1 - t, 3);
        // easeOutCubic（入场）
    }

    private double RippleEaseOut(double t)
    {
        return t * t * t;
        // easeInCubic（退场）
    }

    private async Task<bool> AnimateRippleAsync(
        double from, double to, int durationMs,
        Func<double, double> easing,
        double contentFrom, double contentTo, bool hideAtEnd = false)
    {
        // 取消并释放上一次动画的 CTS
        _animCts?.Cancel();
        _animCts?.Dispose();
        var cts = new CancellationTokenSource();
        _animCts = cts;
        var token = cts.Token;

        var sw = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var t = Math.Clamp(sw.ElapsedMilliseconds / (double)durationMs, 0, 1);
                var e = easing(t);
                var scale = from + (to - from) * e;
                var tScale = RippleScaleTransform;
                tScale.ScaleX = scale;
                tScale.ScaleY = scale;
                // 内容透明度与涟漪共用同一条缓动曲线,进出场都保持同步
                ContentLayer.Opacity = contentFrom + (contentTo - contentFrom) * e;
                if (t >= 1) break;
                await Task.Delay(16, token);
            }

            if (hideAtEnd)
            {
                Hide();
                Win32.SetTaskbarVisible(true); // 恢复任务栏
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            sw.Stop();
            if (_animCts == cts) _animCts = null;
            cts.Dispose();
        }
    }

    /// <summary>
    ///     播放语音:按设置的重复次数与间隔播放多遍。
    ///     画面保持不变(不重播入场动画),重复由这里调度;每一遍都新建 reader / WaveOut ——
    ///     语音只有几秒、播报又是低频事件,比复用设备重播更可靠。
    /// </summary>
    private Task<bool> PlayAudio(string? path)
    {
        StopAudio();
        _audioPath = null;
        _audioRemaining = 0;
        if (string.IsNullOrEmpty(path)) return Task.FromResult(false);

        _audioCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _audioPath = path;
            _audioRemaining = App.Settings.RepeatCountSafe;
            _playbackVolume = App.Settings.PlaybackVolume;
            if (App.Settings.MaximizeVolumeDuringPlayback)
            {
                _volumeBoost = PlaybackVolumeBoost.TryCreate();
                if (_volumeBoost != null)
                {
                    // Windows 可能在开始输出后才创建会话，后续轮询补上应用音量。
                    _volumeBoostTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                    _volumeBoostTimer.Tick += (_, _) => _volumeBoost?.BoostCurrentSessions();
                    _volumeBoostTimer.Start();
                }
            }
            StartAudioPass();
        }
        catch
        {
            StopAudio(completed: false);
        }
        return _audioCompletion?.Task ?? Task.FromResult(false);
    }

    /// <summary>播放一遍;播完后若还有剩余次数,按设置的间隔排下一遍</summary>
    private void StartAudioPass()
    {
        var path = _audioPath;
        if (path == null || _audioRemaining <= 0) return;

        _audioRemaining--;
        try
        {
            var reader = SpeechOutput.OpenFile(path);
            _waveStream = reader;
            var waveOut = new WaveOutEvent();
            // 播完后在 UI 线程释放资源(PlaybackStopped 由后台线程触发)。
            // 加身份判断:避免旧设备的"停止"回调把刚开始播放的新音频一起停掉。
            waveOut.PlaybackStopped += (_, stopped) => Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_waveOut, waveOut)) return;
                var more = _audioRemaining; // 必须在释放资源之前取出(StopAudio 会清零)
                ReleaseAudioResources();
                if (stopped.Exception != null) StopAudio(completed: false);
                else if (more > 0) _ = ScheduleNextAudioPassAsync();
                else StopAudio(completed: true);
            });
            _waveOut = waveOut;

            waveOut.Init(SpeechOutput.WithVolume(reader, _playbackVolume));
            _volumeBoost?.BoostCurrentSessions();
            waveOut.Play();
            _volumeBoost?.BoostCurrentSessions();
        }
        catch
        {
            StopAudio(completed: false); // 失败时清理已创建的资源并使用最低阅读时长兜底
        }
    }

    /// <summary>按设置的间隔排下一遍播放(可被停止 / 新播报取消)</summary>
    private async Task ScheduleNextAudioPassAsync()
    {
        var interval = App.Settings?.RepeatIntervalSafe ?? 0;
        CancelPendingAudioPass();
        var cts = new CancellationTokenSource();
        _audioRepeatCts = cts;
        var token = cts.Token;

        try
        {
            if (interval > 0) await Task.Delay(TimeSpan.FromSeconds(interval), token);
            if (!token.IsCancellationRequested) StartAudioPass();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_audioRepeatCts, cts))
            {
                _audioRepeatCts = null;
                cts.Dispose();
            }
        }
    }

    /// <summary>
    ///     停止音频并取消待播的下一遍。
    ///     双击收起画面后继续播完语音，状态机停止播报时取消音频。
    /// </summary>
    private void StopAudio(bool? completed = null)
    {
        var completion = _audioCompletion;
        _audioCompletion = null;
        CancelPendingAudioPass();
        ReleaseAudioResources();
        _volumeBoostTimer?.Stop();
        _volumeBoostTimer = null;
        _volumeBoost?.Dispose();
        _volumeBoost = null;
        _audioPath = null;
        _audioRemaining = 0;
        if (completed.HasValue) completion?.TrySetResult(completed.Value);
        else completion?.TrySetCanceled();
    }

    private void CancelPendingAudioPass()
    {
        _audioRepeatCts?.Cancel();
        _audioRepeatCts?.Dispose();
        _audioRepeatCts = null;
    }

    /// <summary>只释放当前这一遍的播放设备与流(不影响重复调度状态)</summary>
    private void ReleaseAudioResources()
    {
        // 先摘引用再释放,重复调用/回调重入都是安全的
        var waveOut = _waveOut;
        var stream = _waveStream;
        _waveOut = null;
        _waveStream = null;

        try
        {
            waveOut?.Stop();
        }
        catch
        {
        }

        try
        {
            waveOut?.Dispose();
        }
        catch
        {
        }

        try
        {
            stream?.Dispose();
        }
        catch
        {
        }
    }

    private void StartClock()
    {
        _clockCts?.Cancel();
        _clockCts?.Dispose();
        _clockCts = new CancellationTokenSource();
        _ = UpdateClockLoopAsync(_clockCts.Token);
    }

    private async Task UpdateClockLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                ClockText.Text = DateTime.Now.ToString("HH:mm");
                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        // 兜底:窗口关闭时务必恢复任务栏,避免异常路径把它留在隐藏状态
        Win32.SetTaskbarVisible(true);

        StopAudio();

        _clockCts?.Cancel();
        _clockCts?.Dispose();
        _clockCts = null;

        CancelActivePlayback();

        _animCts?.Cancel();
        _animCts?.Dispose();
        _animCts = null;

        base.OnClosed(e);
    }
}
