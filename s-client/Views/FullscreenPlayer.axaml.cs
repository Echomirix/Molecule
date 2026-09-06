using System;
using System.Threading;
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
        var bounds = screen.Bounds;
        Position = new Avalonia.PixelPoint(bounds.X, bounds.Y);
        WindowState = WindowState.Maximized;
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
            WindowState = WindowState.Maximized;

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
            Hide();
        });
    }

    private async System.Threading.Tasks.Task AutoCloseAsync(double seconds, CancellationToken token)
    {
        try
        {
            await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(seconds), token);
            StopAudio();
            _clockCts?.Cancel();
            Hide();
        }
        catch (OperationCanceledException) { }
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
        base.OnClosed(e);
    }
}
