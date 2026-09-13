using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using NAudio.Wave;
using SClient.Models;
using SClient.Utils;

namespace SClient.Views;

public partial class FullscreenPlayer : Window
{
    /// <summary>双击判定窗口</summary>
    private static readonly TimeSpan DoubleClickWindow = TimeSpan.FromMilliseconds(500);

    private CancellationTokenSource? _animCts;
    private CancellationTokenSource? _clockCts;
    private CancellationTokenSource? _closeCts;

    /// <summary>当前播报的内容(双击收起后用它弹通知)</summary>
    private CallItem? _currentCall;

    private bool _dismissedByUser;
    private DateTime _lastPressUtc = DateTime.MinValue;
    private double _rippleCenterX;
    private double _rippleCenterY;

    private double _rippleDiameter;
    private IWavePlayer? _waveOut;
    private WaveStream? _waveStream; // 持有 WaveStream 以便释放

    // ---- 语音重复播放(次数 / 间隔见设置) ----
    private CancellationTokenSource? _audioRepeatCts;
    private string? _audioPath;
    private int _audioRemaining; // 本次播报还剩几遍没播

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

    /// <summary>计算涟漪几何：圆心 = 磁吸盘位置（屏幕右缘垂直居中），直径覆盖全屏</summary>
    private void ComputeRippleGeometry()
    {
        var w = Width; // DIP
        var h = Height; // DIP
        if (w <= 0 || h <= 0) return; // 布局未就绪时跳过

        _rippleCenterX = w;
        _rippleCenterY = h / 2;
        // 圆心在右缘中点,半径必须够到最远角(左上角):sqrt(w² + (h/2)²),
        // 再留 5% 余量;否则涟漪扩到最大时左侧会露出一段圆弧(半圆)。
        var radius = Math.Sqrt(w * w + h / 2 * (h / 2)) * 1.05;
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
            var isNotice = req.Call.IsNotice;
            _currentCall = req.Call;
            _dismissedByUser = false;

            // 呼叫模式内容
            StudentText.Text = req.Call.StudentName;
            LocationText.Text = req.Call.Location;
            ReasonText.Text = string.IsNullOrEmpty(req.Call.Reason) ? "" : $"事由:{req.Call.Reason}";
            TeacherText.Text = string.IsNullOrEmpty(req.Call.TeacherName) ? "" : $"{req.Call.TeacherName}呼叫";

            // 通知模式内容
            // 字号固定 64,超长通知由外层 Viewbox 等比缩小(见 axaml),不再按长度分档
            NoticeText.Text = req.Call.Content;
            NoticeFromText.Text = string.IsNullOrEmpty(req.Call.TeacherName) ? "" : $"{req.Call.TeacherName} · 通知";

            // 两种版式互斥
            CallPanel.IsVisible = !isNotice;
            NoticePanel.IsVisible = isNotice;

            StartClock();
            PlayAudio(req.AudioPath);

            // 全屏播报期间隐藏 Windows 任务栏(与 AnimateRippleAsync 收起时的恢复配对)
            Win32.SetTaskbarVisible(false);

            if (!IsVisible) Show();
            Activate();

            // 确保铺满目标屏（若屏幕模式可能变化，重新应用）
            ApplyScreenMode();
            // 重新计算几何（屏幕尺寸可能变化）
            ComputeRippleGeometry();

            // 涟漪入场：从磁吸盘扩散覆盖全屏
            ContentLayer.Opacity = 0;
            var t0 = RippleScaleTransform;
            t0.ScaleX = 0;
            t0.ScaleY = 0;
            _ = AnimateRippleAsync(0.0, 1.0, 450, RippleEase, 0.0, 1.0);

            // 定时自动关闭（画面时长）
            _closeCts?.Cancel();
            _closeCts?.Dispose();
            _closeCts = new CancellationTokenSource();
            _ = AutoCloseAsync(req.DisplaySeconds, _closeCts.Token);
        });
    }

    public void HidePlayer()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _closeCts?.Cancel();
            BeginDismiss();
        });
    }

    private void BeginDismiss()
    {
        // 这里刻意不停止音频:收起动画只有 450ms,而语音往往还在播,
        // 立刻 StopAudio 会把播报截断。音频交由自然播完后的 PlaybackStopped 释放,
        // 或在下一条 Play / 窗口关闭时停止。
        _clockCts?.Cancel();
        // 涟漪收回 + 内容同步淡出,整段动画结束后才隐藏窗口,避免画面"啪"地一下消失
        _ = AnimateRippleAsync(1.0, 0.0, 450, RippleEaseOut, 1.0, 0.0, true);
    }

    /// <summary>播报过程中"点击两次屏幕":双击判定后收起全屏广播</summary>
    private void OnPlayerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsVisible || _dismissedByUser || _currentCall == null) return;

        var now = DateTime.UtcNow;
        if (now - _lastPressUtc <= DoubleClickWindow)
        {
            _lastPressUtc = DateTime.MinValue;
            // 原生通知发不出去时,这次双击完全不生效(保持全屏广播)
            if (DismissToToast()) _dismissedByUser = true;
        }
        else
        {
            _lastPressUtc = now; // 第一次点击只记录时间
        }
    }

    /// <summary>
    ///     双击收起:先淡出全屏广播,等窗口真正隐藏后再发 Windows 原生通知。
    ///
    ///     顺序很关键:S 端播报时是"无边框 + 铺满屏幕 + 隐藏任务栏"的窗口,
    ///     会被 Windows 判定为全屏应用,而专注助手的"全屏时"自动规则会在此刻
    ///     抑制通知 —— 实测表现就是"不播报时通知能弹,一播报怎么都不弹"。
    ///     所以必须先收起画面、退出全屏状态,再发通知。
    ///
    ///     返回是否受理本次双击;通知被系统关闭时不做任何收起动作,保持全屏广播。
    /// </summary>
    private bool DismissToToast()
    {
        var call = _currentCall;
        if (call == null) return false;

        // 只做可用性检查(不真发):不可用就当作没双击,继续全屏广播
        if (!NativeToast.IsAvailable()) return false;

        var title = call.IsNotice ? "教室通知" : "呼叫学生";
        var body = call.IsNotice
            ? call.Content
            : $"{call.StudentName} 请到 {call.Location}"
              + (string.IsNullOrEmpty(call.Reason) ? "" : $" · {call.Reason}");

        Win32.SetTaskbarVisible(true); // 先把任务栏还回去
        BeginDismiss();                // 450ms 淡出 + 动画结束时隐藏窗口

        _ = ShowToastAfterDismissAsync(title, body);
        return true;
    }

    /// <summary>等窗口隐藏(退出全屏应用状态)后再发通知,否则会被系统抑制</summary>
    private static async Task ShowToastAfterDismissAsync(string title, string body)
    {
        // 淡出动画 450ms,再留 350ms 余量确保窗口已隐藏、系统已解除全屏判定
        await Task.Delay(800);
        NativeToast.TryShow(title, body);
    }

    private async Task AutoCloseAsync(double seconds, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), token);
            BeginDismiss();
        }
        catch (OperationCanceledException)
        {
        }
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

    private async Task AnimateRippleAsync(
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
        }
        catch (OperationCanceledException)
        {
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
    private void PlayAudio(string? path)
    {
        StopAudio();
        _audioPath = null;
        _audioRemaining = 0;
        if (string.IsNullOrEmpty(path)) return;

        _audioPath = path;
        _audioRemaining = App.Settings?.RepeatCountSafe ?? 1;
        StartAudioPass();
    }

    /// <summary>播放一遍;播完后若还有剩余次数,按设置的间隔排下一遍</summary>
    private void StartAudioPass()
    {
        var path = _audioPath;
        if (path == null || _audioRemaining <= 0) return;

        _audioRemaining--;
        try
        {
            WaveStream reader = path.EndsWith(".mp3")
                ? new MediaFoundationReader(path)
                : new WaveFileReader(path);

            _waveStream = reader;
            var waveOut = new WaveOutEvent();
            // 播完后在 UI 线程释放资源(PlaybackStopped 由后台线程触发)。
            // 加身份判断:避免旧设备的"停止"回调把刚开始播放的新音频一起停掉。
            waveOut.PlaybackStopped += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_waveOut, waveOut)) return;
                var more = _audioRemaining; // 必须在释放资源之前取出(StopAudio 会清零)
                ReleaseAudioResources();
                if (more > 0) ScheduleNextAudioPass();
            });
            _waveOut = waveOut;
            waveOut.Init(reader);
            waveOut.Play();
        }
        catch
        {
            StopAudio(); // 失败时清理已创建的资源(不重试)
        }
    }

    /// <summary>按设置的间隔排下一遍播放(可被停止 / 新播报取消)</summary>
    private void ScheduleNextAudioPass()
    {
        var interval = App.Settings?.RepeatIntervalSafe ?? 0;
        CancelPendingAudioPass();
        var cts = new CancellationTokenSource();
        _audioRepeatCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                if (interval > 0) await Task.Delay(TimeSpan.FromSeconds(interval), cts.Token);
                if (!cts.Token.IsCancellationRequested) Dispatcher.UIThread.Post(StartAudioPass);
            }
            catch (OperationCanceledException)
            {
                /* 已被停止或新播报取代 */
            }
        }, cts.Token);
    }

    /// <summary>
    ///     停止音频并取消待播的下一遍。
    ///     注意:BeginDismiss 刻意不调用它 —— 收起画面时语音(含重复)要继续播完,不能截断。
    /// </summary>
    private void StopAudio()
    {
        CancelPendingAudioPass();
        ReleaseAudioResources();
        _audioPath = null;
        _audioRemaining = 0;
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

        _closeCts?.Cancel();
        _closeCts?.Dispose();
        _closeCts = null;

        _animCts?.Cancel();
        _animCts?.Dispose();
        _animCts = null;

        base.OnClosed(e);
    }
}