using ClassIsland.Shared.Enums;
using SClient.Models;

namespace SClient.Services;

/// <summary>
/// 播放器状态机(方案 §8.2,核心):
///  - 上课中(或课间未确认):静默收队
///  - 确认下课 → 缓冲(距时间表下课点 <30s→缓冲到"下课点+30s",超30s→10s)
///  - 缓冲结束且剩余课间 >3min → 逐条播放(画面 ≥8s + 间隔 4s,每条播放前检查剩余)
///  - 放学:确认下课 + 缓冲后自动播完,无 3min 限制
///  - 播放中撤销 → 立即停止
/// </summary>
public class PlayerStateMachine
{
    /// <summary>确认下课缓冲基准时长(课间短,缓冲不宜过长以免剩余不足 3min)</summary>
    private static readonly TimeSpan BufferBase = TimeSpan.FromSeconds(30);

    private readonly ServerClient _server;
    private readonly ClassIslandIpc _ipc;
    private readonly TtsService _tts;

    private readonly Queue<CallItem> _queue = new();
    private CallItem? _playing;
    private CancellationTokenSource? _playLoopCts;

    public event Action<PlayerPhase>? OnPhaseChanged;
    public event Action<PlaybackRequest?>? OnNowPlayingChanged;  // 参数 null 表示停止播放
    public event Action<CallItem>? OnCallQueued;
    public event Action<int>? OnQueueCountChanged;
    public event Action<TimeSpan>? OnBufferCountdown;
    public event Action<string>? OnStatusText;

    private PlayerPhase _phase = PlayerPhase.InClass;
    public PlayerPhase Phase => _phase;

    private TimeState _ipcState = TimeState.None;
    private bool _dismissConfirmed = false;

    public int QueueCount => _queue.Count;
    public bool IsClassIslandConnected => _ipc.IsConnected;
    public TimeSpan BreakingTimeLeft => _ipc.BreakingTimeLeft;

    public PlayerStateMachine(ServerClient server, ClassIslandIpc ipc, TtsService tts)
    {
        _server = server;
        _ipc = ipc;
        _tts = tts;

        _server.OnCallCreated += OnCallCreated;
        _server.OnCallCancel += OnCallCancel;
        _server.OnQueueSync += OnQueueSync;
        _ipc.OnStateChanged += OnIpcStateChanged;
        _ipc.OnAfterSchool += OnAfterSchool;
    }

    // ---- 服务器事件 ----

    private void OnCallCreated(CallItem call)
    {
        _queue.Enqueue(call);
        OnCallQueued?.Invoke(call);
        OnQueueCountChanged?.Invoke(_queue.Count);
        SetStatus("新呼叫已入队");
    }

    private void OnCallCancel(CallItem call)
    {
        // 从队列移除(如果还在排队)
        var removed = RemoveFromQueue(call.Id);
        // 如果正在播放该条,立即停止
        if (_playing?.Id == call.Id)
        {
            StopPlaying();
            SetStatus("呼叫已撤销");
        }
        if (removed || _playing?.Id == call.Id)
        {
            OnQueueCountChanged?.Invoke(_queue.Count);
        }
    }

    private void OnQueueSync(List<CallItem> calls)
    {
        _queue.Clear();
        foreach (var c in calls) _queue.Enqueue(c);
        OnQueueCountChanged?.Invoke(_queue.Count);
        // 若当前在课间释放/放学阶段且未在播放,立即触发播放
        if (_phase is PlayerPhase.Breaking or PlayerPhase.AfterSchool && _playing == null)
        {
            _ = PlayLoopAsync();
        }
    }

    // ---- IPC 事件 ----

    private void OnIpcStateChanged(TimeState state)
    {
        _ipcState = state;
        if (state == TimeState.OnClass)
        {
            // 上课铃响:停止播放,回到上课态
            StopPlaying();
            SetPhase(PlayerPhase.InClass);
            _dismissConfirmed = false;
            SetStatus("上课中");
        }
        else if (state == TimeState.Breaking)
        {
            // ClassIsland 报课间,但需老师确认下课才进入缓冲
            if (!_dismissConfirmed)
            {
                SetStatus("课间(待确认下课)");
            }
        }
    }

    private void OnAfterSchool()
    {
        // 放学事件:仍需确认下课(缓冲防拖堂),确认后自动播完
        if (!_dismissConfirmed)
        {
            SetStatus("放学(待确认下课)");
        }
    }

    // ---- 确认下课(磁吸盘按钮触发) ----

    /// <summary>老师点击"确认下课"</summary>
    public void ConfirmDismiss()
    {
        _dismissConfirmed = true;
        var bufferSeconds = ComputeBufferSeconds();
        SetPhase(PlayerPhase.Buffering);
        _ = BufferAndReleaseAsync(bufferSeconds);
    }

    /// <summary>
    /// 计算缓冲时长:
    ///  - 无 ClassIsland(纯手动模式):返回 0,点"确认下课"即直接播放(老师手动确认本身就是下课信号,无需缓冲);
    ///  - 有 CI:确认下课距时间表下课点 &lt; 30s → 缓冲到"下课点+30s";已超 30s(拖堂)→ 缓冲 10s。
    /// 下课点 = CurrentTimeLayoutItem.StartSecond(当前课间/放学时间项的开始时刻)。
    /// </summary>
    private double ComputeBufferSeconds()
    {
        var item = _ipc.CurrentTimeLayoutItem;
        if (item == null)
        {
            // 无 ClassIsland:纯手动,直接播放
            return 0;
        }
        var dismissPoint = item.StartSecond;
        var now = DateTime.Now;
        var elapsedSinceDismiss = now - dismissPoint;
        // 距下课点已过 >= 30s(拖堂):缓冲 10s
        if (elapsedSinceDismiss >= BufferBase)
        {
            return 10.0;
        }
        // 否则缓冲到下课点后 30s(剩余缓冲 = 30s - 已过时间)
        var remaining = BufferBase - elapsedSinceDismiss;
        return Math.Max(0, remaining.TotalSeconds);
    }

    private async Task BufferAndReleaseAsync(double seconds)
    {
        var remaining = seconds;
        while (remaining > 0)
        {
            OnBufferCountdown?.Invoke(TimeSpan.FromSeconds(remaining));
            await Task.Delay(1000);
            remaining -= 1;
            // 若缓冲期间上课铃响,中止
            if (_ipcState == TimeState.OnClass) return;
        }
        OnBufferCountdown?.Invoke(TimeSpan.Zero);
        SetStatus("缓冲结束");

        // 放学后自动播完(无 3min 限制);课间需检查剩余 >3min
        if (_ipc.IsAfterSchool)
        {
            SetPhase(PlayerPhase.AfterSchool);
            await PlayLoopAsync();
        }
        else
        {
            SetPhase(PlayerPhase.Breaking);
            await PlayLoopAsync();
        }
    }

    private async Task PlayLoopAsync()
    {
        _playLoopCts?.Cancel();
        _playLoopCts = new CancellationTokenSource();
        var token = _playLoopCts.Token;

        try
        {
            while (!token.IsCancellationRequested)
            {
                // 上课铃响则停止
                if (_ipcState == TimeState.OnClass) break;

                // 课间(非放学)播放前检查剩余时间 ≤3min 则停止回队
                // 仅在有 ClassIsland 连接时才做此检查;无 CI(纯手动模式)时剩余时间不可知,视为课间足够
                if (_ipc.IsConnected &&
                    _phase == PlayerPhase.Breaking &&
                    BreakingTimeLeft <= TimeSpan.FromMinutes(3))
                {
                    SetStatus("课间剩余不足 3 分钟,停止播报");
                    break;
                }

                if (_queue.Count == 0) break;

                var call = _queue.Dequeue();
                _playing = call;
                OnQueueCountChanged?.Invoke(_queue.Count);
                SetStatus($"播报:{call.StudentName}");

                await _server.ReportPlaying(call.Id);

                // 合成语音(降级链)
                var audioPath = await _tts.SynthesizeAsync(call.SpeechText);
                // 画面持续时间 = max(8s, 语音时长+1s)
                var displaySeconds = 8.0;
                if (audioPath != null)
                {
                    displaySeconds = Math.Max(8.0, EstimateAudioSeconds(audioPath) + 1.0);
                }

                // 通知 UI 播放(画面 + 声音)
                OnNowPlayingChanged?.Invoke(new PlaybackRequest
                {
                    Call = call,
                    AudioPath = audioPath,
                    DisplaySeconds = displaySeconds,
                });

                // 等待画面结束
                await Task.Delay(TimeSpan.FromSeconds(displaySeconds), token);

                // 上报播完
                await _server.ReportPlayed(call.Id);
                _playing = null;
                OnNowPlayingChanged?.Invoke(null);

                // 间隔 4 秒
                await Task.Delay(TimeSpan.FromSeconds(4), token);
            }
        }
        catch (OperationCanceledException)
        {
            // 被取消(撤销/上课)
        }

        if (_playing != null)
        {
            _playing = null;
            OnNowPlayingChanged?.Invoke(null);
        }
        // 若因剩余时间不足停止,回队逻辑:队列本身未动,只是 break;上课时也保留队列
    }

    private static double EstimateAudioSeconds(string path)
    {
        try
        {
            using var reader = new NAudio.Wave.MediaFoundationReader(path);
            return reader.TotalTime.TotalSeconds;
        }
        catch
        {
            try
            {
                using var reader = new NAudio.Wave.WaveFileReader(path);
                return reader.TotalTime.TotalSeconds;
            }
            catch { return 8.0; }
        }
    }

    private void StopPlaying()
    {
        _playLoopCts?.Cancel();
        if (_playing != null)
        {
            _playing = null;
            OnNowPlayingChanged?.Invoke(null);
        }
    }

    private bool RemoveFromQueue(string callId)
    {
        var before = _queue.Count;
        var items = _queue.ToList();
        _queue.Clear();
        var removed = false;
        foreach (var c in items)
        {
            if (!removed && c.Id == callId) { removed = true; continue; }
            _queue.Enqueue(c);
        }
        return removed;
    }

    private void SetPhase(PlayerPhase phase)
    {
        if (_phase == phase) return;
        _phase = phase;
        OnPhaseChanged?.Invoke(phase);
    }

    private void SetStatus(string text)
    {
        OnStatusText?.Invoke(text);
    }

    public void Dispose()
    {
        _playLoopCts?.Cancel();
    }
}
