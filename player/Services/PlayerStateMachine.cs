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
    private readonly SynchronizationContext? _expiryContext;
    private readonly ITimer _expiryTimer;
    private readonly Queue<CallItem> _queue = new();

    private CancellationTokenSource? _bufferCts;
    private CancellationTokenSource? _playLoopCts;
    private CallItem? _playing;
    private string? _playbackId;
    private readonly HashSet<string> _completed = [];
    private readonly Queue<string> _completedOrder = new();
    private TimeSpan _bufferRemaining;
    private bool _disposed;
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
        _expiryContext = SynchronizationContext.Current;
        _expiryTimer = _timeProvider.CreateTimer(_ => QueueDayBoundary(), null,
            TimeUntilNextShanghaiDay(), Timeout.InfiniteTimeSpan);

        _server.OnCallCreated += OnCallCreated;
        _server.OnCallCancel += OnCallCancel;
        _server.OnQueueSync += OnQueueSync;
        _server.OnPlayerCommand += OnPlayerCommand;
        if (_server is PlayerChannel channel) channel.OnConnectionRebuilding += OnConnectionRebuilding;
        _ipc.OnStateChanged += OnScheduleChanged;
        _ipc.OnConnectionChanged += OnScheduleConnectionChanged;
    }

    public PlayerPhase Phase { get; private set; } = PlayerPhase.InClass;

    public PlayerStatusSnapshot StatusSnapshot => new(
        Phase switch { PlayerPhase.InClass => "in_class", PlayerPhase.Buffering => "buffering", PlayerPhase.Breaking => "breaking", _ => "after_school" },
        GetPlaybackReason(),
        _queue.Count, (int)Math.Ceiling(_bufferRemaining.TotalSeconds), _ipc.IsConnected);

    private string GetPlaybackReason()
    {
        if (!_server.IsConnected) return "offline";
        if (Phase == PlayerPhase.Buffering) return "buffering";
        if (Phase == PlayerPhase.InClass)
        {
            if (_remoteClass || _ipc.IsOnClass) return "on_class";
            return _settings.RequireDismissConfirmation ? "waiting_confirmation" : "waiting_schedule";
        }
        if (_playing != null) return "playing";
        return IsTooCloseToClass() ? "near_class" : "idle";
    }

    public event Action<PlayerPhase>? OnPhaseChanged;
    public event Action<PlaybackRequest?>? OnNowPlayingChanged;
    public event Action<int>? OnQueueCountChanged;
    public event Action<TimeSpan>? OnBufferCountdown;
    public event Action<string>? OnStatusText;

    private void OnCallCreated(CallItem call)
    {
        RemoveExpiredCalls();
        if (call.IsExpired(_timeProvider.GetUtcNow())) return;
        if (_playing?.Id == call.Id || _queue.Any(c => c.Id == call.Id) || _completed.Contains(Key(call))) return;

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
            StopPlaying(false);
            SetStatus(call.Status == "expired" ? "呼叫已过期" : "呼叫已撤销");
            TryStartPlayLoop();
        }

        if (count != _queue.Count) OnQueueCountChanged?.Invoke(_queue.Count);
    }

    private void OnQueueSync(List<CallItem> calls)
    {
        if (_disposed) return;
        RemoveExpiredCalls();
        _queue.Clear();
        var ids = new HashSet<string>();
        foreach (var call in calls)
        {
            if (!call.IsExpired(_timeProvider.GetUtcNow()) && _playing?.Id != call.Id && !_completed.Contains(Key(call)) &&
                !(_server is PlayerChannel pending && pending.IsCompletionPending(call.Id, call.PlaybackRevision)) &&
                ids.Add(call.Id)) _queue.Enqueue(call);
        }

        OnQueueCountChanged?.Invoke(_queue.Count);
        if (_server is PlayerChannel channel) _ = FlushReportsAsync(channel);
        TryStartPlayLoop();
    }

    private static async Task FlushReportsAsync(PlayerChannel channel)
    {
        try { await channel.FlushReportsAsync(); }
        catch { /* 已完成和待确认的条目已在同步时过滤，失败保留落盘回执。 */ }
    }

    private TimeSpan TimeUntilNextShanghaiDay()
    {
        var now = _timeProvider.GetUtcNow().ToOffset(TimeSpan.FromHours(8));
        var next = new DateTimeOffset(now.Date.AddDays(1), TimeSpan.FromHours(8));
        return next - now;
    }

    private void QueueDayBoundary()
    {
        if (Volatile.Read(ref _disposed)) return;
        try
        {
            if (_expiryContext == null) RunDayBoundary();
            else _expiryContext.Post(static state => ((PlayerStateMachine)state!).RunDayBoundary(), this);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("过期计时器投递失败：{0}", ex.Message);
        }
    }

    private void RunDayBoundary()
    {
        if (Volatile.Read(ref _disposed)) return;
        try { OnDayBoundary(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("过期检查失败：{0}", ex.Message); }
    }

    private void OnDayBoundary()
    {
        RemoveExpiredCalls();
        if (Volatile.Read(ref _disposed)) return;
        try { _expiryTimer.Change(TimeUntilNextShanghaiDay(), Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed)) { return; }
        TryStartPlayLoop();
    }

    private void RemoveExpiredCalls()
    {
        if (_disposed) return;
        var now = _timeProvider.GetUtcNow();
        if (_playing?.IsExpired(now) == true)
        {
            StopPlaying(false);
            SetStatus("昨日呼叫已过期，停止播报");
        }

        var count = _queue.Count;
        for (var i = 0; i < count; i++)
        {
            var call = _queue.Dequeue();
            if (!call.IsExpired(now)) _queue.Enqueue(call);
        }
        if (count != _queue.Count) OnQueueCountChanged?.Invoke(_queue.Count);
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

    private void OnConnectionRebuilding()
    {
        StopPlaying(false);
        _queue.Clear();
        _completed.Clear();
        _completedOrder.Clear();
        OnQueueCountChanged?.Invoke(0);
        SetStatus("连接已切换，等待队列同步");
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
        RemoveExpiredCalls();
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
                _bufferRemaining = remaining;
                var delay = remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1);
                await Task.Delay(delay, _timeProvider, token);
                remaining = duration - _timeProvider.GetElapsedTime(started);
            }

            token.ThrowIfCancellationRequested();
            OnBufferCountdown?.Invoke(TimeSpan.Zero);
            _bufferRemaining = TimeSpan.Zero;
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
        if (Volatile.Read(ref _disposed)) return;
        RemoveExpiredCalls();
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
                if (call.IsExpired(_timeProvider.GetUtcNow()))
                {
                    OnQueueCountChanged?.Invoke(_queue.Count);
                    continue;
                }
                _playing = call;
                _playbackId = Guid.NewGuid().ToString("N");
                OnQueueCountChanged?.Invoke(_queue.Count);
                SetStatus($"播报：{call.StudentName}");

                PlaybackReportResult acknowledged;
                while (true)
                {
                    if (call.IsExpired(_timeProvider.GetUtcNow()))
                    {
                        StopPlaying(false);
                        token.ThrowIfCancellationRequested();
                    }
                    try
                    {
                        // 响应丢失时沿用同一次尝试，服务端可幂等确认已接受的 playing。
                        acknowledged = await _server.ReportPlaybackAsync(Report(call, "playing"), token);
                        break;
                    }
                    catch (Exception) when (!token.IsCancellationRequested)
                    {
                        SetStatus("播报确认失败，稍后重试");
                        await Task.Delay(TimeSpan.FromSeconds(5), _timeProvider, token);
                    }
                }
                if (!acknowledged.Accepted)
                {
                    _playing = null;
                    _playbackId = null;
                    SetStatus("呼叫已失效，跳过播报");
                    continue;
                }
                token.ThrowIfCancellationRequested();
                if (call.IsExpired(_timeProvider.GetUtcNow()))
                {
                    StopPlaying(false);
                    token.ThrowIfCancellationRequested();
                }
                using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                var heartbeat = HeartbeatAsync(call, _playbackId!, heartbeatCts.Token);
                try
                {
                var audioPath = await _tts.SynthesizeAsync(call.SpeechText, token);
                token.ThrowIfCancellationRequested();
                if (call.IsExpired(_timeProvider.GetUtcNow()))
                {
                    StopPlaying(false);
                    token.ThrowIfCancellationRequested();
                }
                var displaySeconds = EstimateDisplaySeconds(audioPath);

                OnNowPlayingChanged?.Invoke(new PlaybackRequest
                {
                    Call = call,
                    AudioPath = audioPath,
                    DisplaySeconds = displaySeconds
                });

                await Task.Delay(TimeSpan.FromSeconds(displaySeconds), _timeProvider, token);
                if (call.IsExpired(_timeProvider.GetUtcNow()))
                {
                    StopPlaying(false);
                    token.ThrowIfCancellationRequested();
                }
                MarkCompleted(call);
                try { await _server.ReportPlaybackAsync(Report(call, "played"), token); }
                catch (Exception) when (!token.IsCancellationRequested) { SetStatus("播报完成，等待回执重试"); }
                token.ThrowIfCancellationRequested();
                _playing = null;
                _playbackId = null;
                OnNowPlayingChanged?.Invoke(null);
                await Task.Delay(TimeSpan.FromSeconds(4), _timeProvider, token);
                }
                finally { heartbeatCts.Cancel(); try { await heartbeat; } catch (OperationCanceledException) { } }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("播报异常：{0}", ex.Message);
            if (!token.IsCancellationRequested)
            {
                if (_playing != null && !_completed.Contains(Key(_playing)))
                {
                    var call = _playing;
                    var report = Report(call, "interrupted");
                    if (!call.IsExpired(_timeProvider.GetUtcNow()))
                    {
                        _queue.Enqueue(call);
                        OnQueueCountChanged?.Invoke(_queue.Count);
                    }
                    _ = ReportInterruptionAsync(report);
                }
                SetStatus("本次播报失败，稍后重试");
            }
        }
        finally
        {
            if (ReferenceEquals(_playLoopCts, cts))
            {
                _playLoopCts = null;
                ClearCurrentCall();
                if (!token.IsCancellationRequested && _queue.Count > 0)
                    _ = RetryPlaybackAsync();
            }
            cts.Dispose();
        }
    }

    private async Task RetryPlaybackAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(5), _timeProvider);
        TryStartPlayLoop();
    }

    private static string Key(CallItem call) => $"{call.Id}:{call.PlaybackRevision}";
    private void MarkCompleted(CallItem call)
    {
        var key = Key(call);
        if (!_completed.Add(key)) return;
        _completedOrder.Enqueue(key);
        if (_completedOrder.Count > 2048) _completed.Remove(_completedOrder.Dequeue());
    }
    private PlaybackReport Report(CallItem call, string evt) =>
        new(call.Classid, call.Id, evt, _playbackId ?? "", call.PlaybackRevision);

    private async Task HeartbeatAsync(CallItem call, string playbackId, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), _timeProvider, token);
            if (call.IsExpired(_timeProvider.GetUtcNow()))
            {
                if (_playbackId == playbackId) StopPlaying(false);
                return;
            }
            try
            {
                var result = await _server.ReportPlaybackAsync(
                    new PlaybackReport(call.Classid, call.Id, "heartbeat", playbackId, call.PlaybackRevision), token);
                if (!result.Accepted && _playbackId == playbackId && !_completed.Contains(Key(call))) { StopPlaying(true); return; }
            }
            catch (Exception) when (!token.IsCancellationRequested) { /* 下个周期重试 */ }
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
        _bufferRemaining = TimeSpan.Zero;
        _teacherConfirmed = false;
        var buffer = _bufferCts;
        _bufferCts = null;
        buffer?.Cancel();
        StopPlaying(true);
        SetPhase(PlayerPhase.InClass);
        SetStatus(status);
    }

    private void StopPlaying(bool requeue)
    {
        var loop = _playLoopCts;
        _playLoopCts = null;
        loop?.Cancel();
        if (_playing != null && !_completed.Contains(Key(_playing)))
        {
            var call = _playing;
            var report = Report(call, "interrupted");
            if (requeue && !call.IsExpired(_timeProvider.GetUtcNow())) { _queue.Enqueue(call); OnQueueCountChanged?.Invoke(_queue.Count); }
            _ = ReportInterruptionAsync(report);
        }
        ClearCurrentCall();
    }

    private async Task ReportInterruptionAsync(PlaybackReport report)
    {
        try { await _server.ReportPlaybackAsync(report); }
        catch { /* 已在本地回执文件中等待重试 */ }
    }

    private void ClearCurrentCall()
    {
        if (_playing == null) return;
        _playing = null;
        _playbackId = null;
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
        Volatile.Write(ref _disposed, true);
        _expiryTimer.Dispose();
        _server.OnCallCreated -= OnCallCreated;
        _server.OnCallCancel -= OnCallCancel;
        _server.OnQueueSync -= OnQueueSync;
        _server.OnPlayerCommand -= OnPlayerCommand;
        if (_server is PlayerChannel channel) channel.OnConnectionRebuilding -= OnConnectionRebuilding;
        _ipc.OnStateChanged -= OnScheduleChanged;
        _ipc.OnConnectionChanged -= OnScheduleConnectionChanged;
        ResetRelease("已退出");
    }
}
