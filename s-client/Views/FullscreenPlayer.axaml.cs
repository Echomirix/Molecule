using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using NAudio.Wave;
using SClient.Models;
using SClient.Utils;

namespace SClient.Views;

public partial class FullscreenPlayer : Window
{
    private IWavePlayer? _waveOut;
    private CancellationTokenSource? _clockCts;
    private CancellationTokenSource? _closeCts;
    private CancellationTokenSource? _animCts;

    private double _rippleDiameter;
    private double _rippleCenterX;
    private double _rippleCenterY;

    private ScaleTransform RippleScaleTransform => (ScaleTransform)Ripple.RenderTransform!;

    public FullscreenPlayer()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        // 定位到目标屏幕(设置里的 ScreenMode)
        ApplyScreenMode();
        Win32.HideFromAltTab(this); // 全屏播放窗口也不出现在 Alt+Tab
        ComputeRippleGeometry();
    }

    private void ApplyScreenMode()
    {
        var screens = Screens.All;
        if (screens.Count == 0) return;
        var mode = App.Settings.ScreenMode;
        var screen = mode switch
        {
            1 => screens.Count > 1 ? screens[1] : screens[0],
            _ => screens[0],
        };
        // 手动铺满目标屏:透明窗口不能使用 Maximized(Windows 最大化会忽略透明),用 Normal + 显式尺寸
        var bounds = screen.Bounds;         // 设备像素
        var scale = screen.Scaling;
        WindowState = WindowState.Normal;
        Width = bounds.Width / scale;
        Height = bounds.Height / scale;
        Position = new Avalonia.PixelPoint(bounds.X, bounds.Y);
    }

    /// <summary>计算涟漪几何:圆心 = 磁吸盘位置(屏幕右缘垂直居中),直径覆盖全屏</summary>
    private void ComputeRippleGeometry()
    {
        var w = Width;   // DIP
        var h = Height;  // DIP
        // 磁吸盘在屏幕右缘垂直居中
        _rippleCenterX = w;
        _rippleCenterY = h / 2;
        // 直径 = 对角线 × 1.6,保证任意屏幕比例下覆盖全屏
        var diag = Math.Sqrt(w * w + h * h);
        _rippleDiameter = diag * 1.6;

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
            StudentText.Text = req.Call.StudentName;
            LocationText.Text = req.Call.Location;
            ReasonText.Text = string.IsNullOrEmpty(req.Call.Reason) ? "" : $"事由:{req.Call.Reason}";
            TeacherText.Text = string.IsNullOrEmpty(req.Call.TeacherName) ? "" : $"{req.Call.TeacherName}呼叫";
            StartClock();
            PlayAudio(req.AudioPath);
            Show();
            Activate();
            ApplyScreenMode(); // 确保铺满目标屏(Normal + 显式尺寸,透明生效)

            // 涟漪入场:从磁吸盘扩散覆盖全屏
            ContentLayer.Opacity = 0;
            var t0 = RippleScaleTransform;
            t0.ScaleX = 0;
            t0.ScaleY = 0;
            _ = AnimateRippleAsync(0.0, 1.0, 450, RippleEase, fadeContent: true);

            // 定时自动关闭(画面时长)
            _closeCts?.Cancel();
            _closeCts = new CancellationTokenSource();
            _ = AutoCloseAsync(req.DisplaySeconds, _closeCts.Token);
        });
    }

    public void HidePlayer()
    {
        Dispatcher.UIThread.Post(() =>
        {
            StopAudio();
            _closeCts?.Cancel();
            _clockCts?.Cancel();
            _ = AnimateRippleAsync(1.0, 0.0, 400, RippleEaseOut, fadeContent: false, hideAtEnd: true);
        });
    }

    private async System.Threading.Tasks.Task AutoCloseAsync(double seconds, CancellationToken token)
    {
        try
        {
            await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(seconds), token);
            StopAudio();
            _clockCts?.Cancel();
            _ = AnimateRippleAsync(1.0, 0.0, 400, RippleEaseOut, fadeContent: false, hideAtEnd: true);
        }
        catch (OperationCanceledException) { }
    }

    // ---- 涟漪动画(手动 lerp,16ms 步进) ----

    private double RippleEase(double t) => 1 - Math.Pow(1 - t, 3);       // easeOutCubic(入场)
    private double RippleEaseOut(double t) => t * t * t;                 // easeInCubic(退场)

    private async System.Threading.Tasks.Task AnimateRippleAsync(
        double from, double to, int durationMs,
        Func<double, double> easing,
        bool fadeContent, bool hideAtEnd = false)
    {
        _animCts?.Cancel();
        _animCts = new CancellationTokenSource();
        var token = _animCts.Token;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (true)
            {
                var t = Math.Clamp(sw.ElapsedMilliseconds / (double)durationMs, 0, 1);
                var e = easing(t);
                var scale = from + (to - from) * e;
                var tScale = RippleScaleTransform;
                tScale.ScaleX = scale;
                tScale.ScaleY = scale;
                if (fadeContent)
                {
                    ContentLayer.Opacity = t; // 内容随涟漪淡入
                }
                if (t >= 1) break;
                await Task.Delay(16, token);
            }
            if (hideAtEnd)
            {
                Hide();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            sw.Stop();
        }
    }

    private void PlayAudio(string? path)
    {
        StopAudio();
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            WaveStream reader;
            if (path.EndsWith(".mp3"))
            {
                reader = new MediaFoundationReader(path);
            }
            else
            {
                reader = new WaveFileReader(path);
            }
            _waveOut = new WaveOutEvent();
            _waveOut.Init(reader);
            _waveOut.Play();
        }
        catch
        {
            // 播放失败忽略(画面仍显示)
        }
    }

    private void StopAudio()
    {
        try
        {
            _waveOut?.Stop();
            _waveOut?.Dispose();
            _waveOut = null;
        }
        catch { }
    }

    private void StartClock()
    {
        _clockCts?.Cancel();
        _clockCts = new CancellationTokenSource();
        var token = _clockCts.Token;
        _ = UpdateClockLoopAsync(token);
    }

    private async System.Threading.Tasks.Task UpdateClockLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            ClockText.Text = DateTime.Now.ToString("HH:mm");
            await System.Threading.Tasks.Task.Delay(1000, token);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        StopAudio();
        _clockCts?.Cancel();
        _closeCts?.Cancel();
        _animCts?.Cancel();
        base.OnClosed(e);
    }
}
