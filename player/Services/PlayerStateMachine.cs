using ClassIsland.Shared.Enums;
using NAudio.Wave;
using Molecule.Player.Models;

namespace Molecule.Player.Services;

/// <summary>在课表允许时释放队列，统一管理缓冲、播报和取消。</summary>
public class PlayerStateMachine : IDisposable
{
    private readonly IPlayerChannel _server;
    private readonly ClassIslandIpc _ipc;
    private readonly TtsService _tts;
    private readonly AppSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly Queue<CallItem> _queue = new();

    private CancellationTokenSource? _bufferCts;
    private CancellationTokenSource? _playLoopCts;
    private CallItem? _playing;
    private bool _teacherConfirmed;
    private bool _wasOnClass;
    private bool _released;
    private bool _remoteClass;
    private string? _status;

    public PlayerStateMachine(IPlayerChannel server, ClassIslandIpc ipc, TtsService tts, AppSettings settings,
        TimeProvider? timeProvider = null)
    {
        _server = server;
        _ipc = ipc;
        _tts = tts;
        _settings = settings;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _server.OnCallCreated += OnCallCreated;
        _server.OnCallCancel += OnCallCancel;
        _server.OnQueueSync += OnQueueSync;
        _server.OnPlayerCommand += OnPlayerCommand;
        _ipc.OnStateChanged += OnScheduleChanged;
        _ipc.OnConnectionChanged += OnScheduleConnectionChanged;
    }

    public PlayerPhase Phase { get; private set; } = PlayerPhase.InClass;

    public event Action<PlayerPhase>? OnPhaseChanged;
    public event Action<PlaybackRequest?>? OnNowPlayingChanged;
    public event Action<int>? OnQueueCountChanged;
    public event Action<TimeSpan>? OnBufferCountdown;
    public event Action<string>? OnStatusText;

    private void OnCallCreated(CallItem call)
    {
        if (_playing?.Id == call.Id || _queue.Any(c => c.Id == call.Id)) return;

        _queue.Enqueue(call);
        OnQueueCountChanged?.Invoke(_queue.Count);
        SetStatus("新呼叫已入队");
        TryStartPlayLoop();
    }

    private void OnCallCancel(CallItem call)
    {
        var count = _queue.Count;
        for (var i = 0; i < count; i++)
        {
            var queued = _queue.Dequeue();
            if (queued.Id != call.Id) _queue.Enqueue(queued);
        }

        if (_playing?.Id == call.Id)
        {
            StopPlaying();
            SetStatus("呼叫已撤销");
            TryStartPlayLoop();
        }

        if (count != _queue.Count) OnQueueCountChanged?.Invoke(_queue.Count);
    }

    private void OnQueueSync(List<CallItem> calls)
    {
        _queue.Clear();
        var ids = new HashSet<string>();
        foreach (var call in calls)
        {
            if (_playing?.Id != call.Id && ids.Add(call.Id)) _queue.Enqueue(call);
        }

        OnQueueCountChanged?.Invoke(_queue.Count);
        TryStartPlayLoop();
    }

    private void OnPlayerCommand(string action)
    {
        switch (action)
        {
            case "dismiss":
                ConfirmDismiss();
                break;
            case "on_class":
                _remoteClass = true;
                ResetRelease("上课中");
                break;
        }
    }

    public void ConfirmDismiss()
    {
        if (!_settings.RequireDismissConfirmation) return;

        _remoteClass = false;
        _teacherConfirmed = true;
        if (!_ipc.CanJudgeDismiss)
            ReleasePlayback("手动确认下课");
        else if (_ipc.IsDismissed)
            ReleasePlayback(_ipc.IsAfterSchool ? "放学" : "课表已下课");
        else
            SetStatus("已确认，等待下课…");
    }

    public void ApplySettings(bool confirmationChanged)
    {
        if (confirmationChanged)
        {
            _remoteClass = false;
            ResetRelease("等待下课");
        }

        SyncWithSchedule();
    }

    private void OnScheduleChanged(TimeState _) => SyncWithSchedule();
    private void OnScheduleConnectionChanged(bool _) => SyncWithSchedule();

    private void SyncWithSchedule()
    {
        UpdateChannelIdle();
        if (!_ipc.CanJudgeDismiss)
        {
            _wasOnClass = false;
            if (!_settings.RequireDismissConfirmation)
                ResetRelease("等待 ClassIsland 课表");
            return;
        }

        if (_ipc.IsOnClass)
        {
            // 每秒同步同一节课时，保留老师刚刚提交的下课确认。
            if (!_wasOnClass || _released)
            {
                _remoteClass = false;
                ResetRelease(_ipc.CurrentState == TimeState.PrepareOnClass ? "准备上课" : "上课中");
            }

            _wasOnClass = true;
            return;
        }

        _wasOnClass = false;
        if (!_ipc.IsDismissed)
        {
            if (!_settings.RequireDismissConfirmation && _released) ResetRelease("等待下课");
            return;
        }

        if (_remoteClass) return;
        if (_settings.RequireDismissConfirmation && !_teacherConfirmed)
        {
            SetStatus(_ipc.IsAfterSchool ? "放学（待确认下课）" : "课间（待确认下课）");
            return;
        }

        if (_released)
        {
            if (Phase == PlayerPhase.Breaking && _ipc.IsAfterSchool) SetPhase(PlayerPhase.AfterSchool);
            TryStartPlayLoop();
        }
        else
        {
            ReleasePlayback(_ipc.IsAfterSchool ? "放学" : "课表已下课");
        }
    }

    private void ReleasePlayback(string reason)
    {
        if (_released) return;
        _released = true;

        var seconds = _settings.BufferEnabled && _ipc.CanJudgeDismiss ? _settings.BufferSecondsSafe : 0;
        if (seconds == 0)
        {
            StartPlayback(reason);
            return;
        }

        _bufferCts = new CancellationTokenSource();
        SetPhase(PlayerPhase.Buffering);
        SetStatus($"{reason}，缓冲 {seconds} 秒");
        _ = BufferAndReleaseAsync(TimeSpan.FromSeconds(seconds), _bufferCts);
    }

    private async Task BufferAndReleaseAsync(TimeSpan duration, CancellationTokenSource cts)
    {
        var token = cts.Token;
        var started = _timeProvider.GetTimestamp();
        try
        {
            var remaining = duration;
            while (remaining > TimeSpan.Zero)
            {
                OnBufferCountdown?.Invoke(remaining);
                var delay = remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1);
                await Task.Delay(delay, _timeProvider, token);
                remaining = duration - _timeProvider.GetElapsedTime(started);
            }

            token.ThrowIfCancellationRequested();
            OnBufferCountdown?.Invoke(TimeSpan.Zero);
            StartPlayback("缓冲结束");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_bufferCts, cts)) _bufferCts = null;
            cts.Dispose();
        }
    }

    private void StartPlayback(string reason)
    {
        SetPhase(_ipc.IsAfterSchool ? PlayerPhase.AfterSchool : PlayerPhase.Breaking);
        SetStatus(reason);
        TryStartPlayLoop();
    }

    private bool IsTooCloseToClass()
    {
        var minutes = _settings.StopBeforeClassMinutesSafe;
        return Phase == PlayerPhase.Breaking && _ipc.BreakingTimeLeft is { } left &&
               left <= TimeSpan.FromMinutes(minutes);
    }

    private void TryStartPlayLoop()
    {
        if (_playLoopCts != null || _queue.Count == 0 ||
            Phase is not (PlayerPhase.Breaking or PlayerPhase.AfterSchool)) return;

        if (IsTooCloseToClass())
        {
            SetStatus($"距上课不足或等于 {_settings.StopBeforeClassMinutesSafe} 分钟，暂停播报");
            return;
        }

        _playLoopCts = new CancellationTokenSource();
        _ = PlayLoopAsync(_playLoopCts);
    }

    private async Task PlayLoopAsync(CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            while (_queue.Count > 0 && !IsTooCloseToClass())
            {
                token.ThrowIfCancellationRequested();
                var call = _queue.Dequeue();
                _playing = call;
                OnQueueCountChanged?.Invoke(_queue.Count);
                SetStatus($"播报：{call.StudentName}");

                await _server.ReportPlaying(call.Id);
                token.ThrowIfCancellationRequested();
                var audioPath = await _tts.SynthesizeAsync(call.SpeechText, token);
                token.ThrowIfCancellationRequested();
                var displaySeconds = EstimateDisplaySeconds(audioPath);

                OnNowPlayingChanged?.Invoke(new PlaybackRequest
                {
                    Call = call,
                    AudioPath = audioPath,
                    DisplaySeconds = displaySeconds
                });

                await Task.Delay(TimeSpan.FromSeconds(displaySeconds), _timeProvider, token);
                await _server.ReportPlayed(call.Id);
                token.ThrowIfCancellationRequested();
                _playing = null;
                OnNowPlayingChanged?.Invoke(null);
                await Task.Delay(TimeSpan.FromSeconds(4), _timeProvider, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("播报异常：{0}", ex.Message);
            if (!token.IsCancellationRequested) SetStatus("本次播报失败，等待队列同步");
        }
        finally
        {
            if (ReferenceEquals(_playLoopCts, cts))
            {
                _playLoopCts = null;
                ClearCurrentCall();
            }
            cts.Dispose();
        }
    }

    private double EstimateDisplaySeconds(string? path)
    {
        if (path == null) return 8.0;

        var repeat = _settings.RepeatCountSafe;
        var total = EstimateAudioSeconds(path) * repeat + _settings.RepeatIntervalSafe * (repeat - 1);
        return Math.Max(8.0, total + 1.0);
    }

    private static double EstimateAudioSeconds(string path)
    {
        try
        {
            using WaveStream reader = path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
                ? new MediaFoundationReader(path)
                : new WaveFileReader(path);
            return reader.TotalTime.TotalSeconds;
        }
        catch
        {
            return 8.0;
        }
    }

    private void ResetRelease(string status)
    {
        _released = false;
        _teacherConfirmed = false;
        var buffer = _bufferCts;
        _bufferCts = null;
        buffer?.Cancel();
        StopPlaying();
        SetPhase(PlayerPhase.InClass);
        SetStatus(status);
    }

    private void StopPlaying()
    {
        var loop = _playLoopCts;
        _playLoopCts = null;
        loop?.Cancel();
        ClearCurrentCall();
    }

    private void ClearCurrentCall()
    {
        if (_playing == null) return;
        _playing = null;
        OnNowPlayingChanged?.Invoke(null);
    }

    private void UpdateChannelIdle()
    {
        _server.SetIdle(_settings.PollOnlyWhenBreaking && _ipc.CanJudgeDismiss && Phase == PlayerPhase.InClass);
    }

    private void SetPhase(PlayerPhase phase)
    {
        if (Phase == phase) return;
        Phase = phase;
        UpdateChannelIdle();
        OnPhaseChanged?.Invoke(phase);
    }

    private void SetStatus(string text)
    {
        if (_status == text) return;
        _status = text;
        OnStatusText?.Invoke(text);
    }

    public void Dispose()
    {
        _server.OnCallCreated -= OnCallCreated;
        _server.OnCallCancel -= OnCallCancel;
        _server.OnQueueSync -= OnQueueSync;
        _server.OnPlayerCommand -= OnPlayerCommand;
        _ipc.OnStateChanged -= OnScheduleChanged;
        _ipc.OnConnectionChanged -= OnScheduleConnectionChanged;
        ResetRelease("已退出");
    }
}
