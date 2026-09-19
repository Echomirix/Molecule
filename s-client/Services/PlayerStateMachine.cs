using ClassIsland.Shared.Enums;
using NAudio.Wave;
using SClient.Models;

namespace SClient.Services;

/// <summary>
///     播放器状态机(方案 §8.2,核心):
///     - 上课中(或课间未确认):静默收队
///     - 确认下课 → 缓冲(距时间表下课点
///     <30s→ 缓冲到"下课点+30s", 超30s→10 s)
///         - 缓冲结束且剩余课间>
///         3min → 逐条播放(画面 ≥8s + 间隔 4s,每条播放前检查剩余)
///         - 放学:确认下课 + 缓冲后自动播完,无 3min 限制
///         - 播放中撤销 → 立即停止
/// </summary>
public class PlayerStateMachine
{
    /// <summary>确认下课缓冲基准时长(课间短,缓冲不宜过长以免剩余不足 3min)</summary>
    private static readonly TimeSpan BufferBase = TimeSpan.FromSeconds(30);

    private readonly ClassIslandIpc _ipc;

    private readonly Queue<CallItem> _queue = new();

    private readonly IPlayerChannel _server;
    private readonly TtsService _tts;

    private TimeState _ipcState = TimeState.None;

    private CancellationTokenSource? _playLoopCts;

    /// <summary>播放循环是否在运行(判断"新入队是否需要立刻拉起循环"用)</summary>
    private bool _playLoopRunning;

    private CallItem? _playing;

    /// <summary>本轮课间/放学是否已释放过播放(ClassIslandIpc 每秒回报一次,避免重复拉起)</summary>
    private bool _released;

    /// <summary>老师是否已点击"确认下课"</summary>
    private bool _teacherConfirmed;

    public PlayerStateMachine(IPlayerChannel server, ClassIslandIpc ipc, TtsService tts)
    {
        _server = server;
        _ipc = ipc;
        _tts = tts;

        _server.OnCallCreated += OnCallCreated;
        _server.OnCallCancel += OnCallCancel;
        _server.OnQueueSync += OnQueueSync;
        _server.OnPlayerCommand += OnPlayerCommand; // 服务端 RestAPI 下发的远程确认
        // 上下课状态:IPC 通知(上课/课间休息/放学/状态变化)与每秒轮询都走同一个幂等入口
        _ipc.OnStateChanged += OnIpcStateChanged;
        _ipc.OnClass += SyncWithIpc;
        _ipc.OnBreaking += SyncWithIpc;
        _ipc.OnAfterSchool += SyncWithIpc;
    }

    public PlayerPhase Phase { get; private set; } = PlayerPhase.InClass;

    public int QueueCount => _queue.Count;
    public bool IsClassIslandConnected => _ipc.IsConnected;

    /// <summary>剩余课间时长(无法判断时为 null)</summary>
    public TimeSpan? BreakingTimeLeft => _ipc.BreakingTimeLeft;

    public event Action<PlayerPhase>? OnPhaseChanged;
    public event Action<PlaybackRequest?>? OnNowPlayingChanged; // 参数 null 表示停止播放
    public event Action<CallItem>? OnCallQueued;
    public event Action<int>? OnQueueCountChanged;
    public event Action<TimeSpan>? OnBufferCountdown;
    public event Action<string>? OnStatusText;

    // ---- 服务器事件 ----

    private void OnCallCreated(CallItem call)
    {
        // 轮询模式下队列走全量对账,同一条可能被重复送来;
        // 正在播报或已在队列里的直接忽略,否则会重复播报。
        if (_playing?.Id == call.Id || _queue.Any((c) => c.Id == call.Id)) return;

        _queue.Enqueue(call);
        OnCallQueued?.Invoke(call);
        OnQueueCountChanged?.Invoke(_queue.Count);
        SetStatus("新呼叫已入队");
        // 课间/放学阶段:队列此前可能已播空、循环已退出,新呼叫必须重新拉起循环才会自动播报
        TryStartPlayLoop();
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

        if (removed || _playing?.Id == call.Id) OnQueueCountChanged?.Invoke(_queue.Count);
    }

    private void OnQueueSync(List<CallItem> calls)
    {
        // 全量对账,两个过滤条件缺一不可:
        //  - 正在播报的那条不能回到队列:服务端可能尚未收到 playing 上报,仍把它按 queued 返回,
        //    重新入队会让同一条播两遍(轮询模式下每轮都会对账,这个竞态必然出现);
        //  - 同一批里重复的 id 只保留一条。
        _queue.Clear();
        foreach (var c in calls)
        {
            if (_playing?.Id == c.Id) continue;
            if (_queue.Any((q) => q.Id == c.Id)) continue;
            _queue.Enqueue(c);
        }

        OnQueueCountChanged?.Invoke(_queue.Count);
        // 补播:课间/放学阶段若循环未在跑,立即拉起
        TryStartPlayLoop();
    }

    /// <summary>
    ///     课间释放/放学阶段且播放循环未运行时,拉起播放循环。
    ///     用 _playLoopRunning(而非 _playing)判断:每条之间的 4 秒间隔内 _playing 为 null
    ///     但循环仍在运行,此时重复拉起会取消并重启循环、把间隔吃掉。
    /// </summary>
    private void TryStartPlayLoop()
    {
        if (_playLoopRunning) return;
        if (Phase is PlayerPhase.Breaking or PlayerPhase.AfterSchool) _ = PlayLoopAsync();
    }

    /// <summary>
    ///     服务端下发的播放器指令(见 POST /api/classrooms/:classid/confirm):
    ///     dismiss=远程确认下课;on_class=远程确认上课。
    /// </summary>
    private void OnPlayerCommand(string action)
    {
        switch (action)
        {
            case "dismiss":
                SetStatus("远程确认下课");
                ConfirmDismiss();
                break;
            case "on_class":
                ConfirmOnClass();
                break;
        }
    }

    /// <summary>确认上课:立即停止播放并回到上课静默态(与收到 IPC 上课状态一致)</summary>
    public void ConfirmOnClass()
    {
        StopPlaying();
        SetPhase(PlayerPhase.InClass);
        _teacherConfirmed = false;
        _released = false;
        SetStatus("上课中");
    }

    // ---- IPC 事件 ----

    private void OnIpcStateChanged(TimeState state)
    {
        _ipcState = state;
        SyncWithIpc();
    }

    /// <summary>
    ///     依据 ClassIsland 的上下课状态 + 老师是否已确认下课,推进播放状态。
    ///     幂等:上课 / 课间休息 / 放学通知与每秒轮询都调用它,重复调用不会重复触发播放。
    ///     - 上课(含准备上课):停止播放、回到静默、清除"已确认";
    ///     - 课间/放学:老师已确认 → 释放播放;未确认 → 保持静默收队。
    /// </summary>
    private void SyncWithIpc()
    {
        UpdateChannelIdle();

        if (!_ipc.IsConnected) return;

        if (_ipc.IsOnClass)
        {
            // 上课:立即停止播放,本轮"已确认"作废
            StopPlaying();
            SetPhase(PlayerPhase.InClass);
            _teacherConfirmed = false;
            _released = false;
            SetStatus(_ipc.CurrentState == TimeState.PrepareOnClass ? "准备上课" : "上课中");
            return;
        }

        if (!_ipc.IsDismissed) return; // 状态未知(如 None),不处理

        if (_teacherConfirmed)
            ReleasePlayback(_ipc.IsAfterSchool ? "放学" : "课表已下课");
        else
            // 收到 IPC 下课/放学,但老师没点"确认下课" → 不播放
            SetStatus(_ipc.IsAfterSchool ? "放学(待确认下课)" : "课间(待确认下课)");
    }

    // ---- 确认下课(磁吸盘按钮触发) ----

    /// <summary>
    ///     老师点击"确认下课":
    ///     - 未连接 ClassIsland / 课表不可用 → 纯手动模式,点击即播放;
    ///     - 课表显示已下课(课间/放学)→ 直接播放;
    ///     - 课表尚未下课 → 只记录"已确认",等 IPC 下课事件再播(此时不播放)。
    /// </summary>
    public void ConfirmDismiss()
    {
        _teacherConfirmed = true;

        if (!_ipc.CanJudgeDismiss)
        {
            ReleasePlayback("手动确认下课");
            return;
        }

        if (_ipc.IsDismissed)
            ReleasePlayback(_ipc.IsAfterSchool ? "放学" : "课表已下课");
        else
            SetStatus("已确认,等待下课…");
    }

    /// <summary>释放播放。是否先走缓冲期由设置"启用下课缓冲期"决定(默认关闭 → 直接播放)。</summary>
    private void ReleasePlayback(string reason)
    {
        if (_released) return; // 本轮已释放过
        _released = true;

        var bufferSeconds = App.Settings?.BufferEnabled == true ? ComputeBufferSeconds() : 0;
        if (bufferSeconds > 0)
        {
            SetPhase(PlayerPhase.Buffering);
            SetStatus($"{reason},缓冲 {(int)bufferSeconds} 秒");
            _ = BufferAndReleaseAsync(bufferSeconds);
            return;
        }

        SetStatus(reason);
        SetPhase(_ipc.IsAfterSchool ? PlayerPhase.AfterSchool : PlayerPhase.Breaking);
        _ = PlayLoopAsync();
    }

    /// <summary>
    ///     计算缓冲时长:
    ///     - 无 ClassIsland(纯手动模式):返回 0,点"确认下课"即直接播放(老师手动确认本身就是下课信号,无需缓冲);
    ///     - 有 CI:确认下课距时间表下课点 &lt; 30s → 缓冲到"下课点+30s";已超 30s(拖堂)→ 缓冲 10s。
    ///     下课点 = CurrentTimeLayoutItem.StartSecond(当前课间/放学时间项的开始时刻)。
    /// </summary>
    private double ComputeBufferSeconds()
    {
        var item = _ipc.CurrentTimeLayoutItem;
        if (item == null)
            // 无 ClassIsland:纯手动,直接播放
            return 0;
        var dismissPoint = item.StartSecond;
        var now = DateTime.Now;
        var elapsedSinceDismiss = now - dismissPoint;
        // 距下课点已过 >= 30s(拖堂):缓冲 10s
        if (elapsedSinceDismiss >= BufferBase) return 10.0;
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
        var cts = new CancellationTokenSource();
        _playLoopCts = cts;
        _playLoopRunning = true;
        var token = cts.Token;

        try
        {
            while (!token.IsCancellationRequested)
            {
                // 上课铃响则停止
                if (_ipcState == TimeState.OnClass) break;

                // 课间(非放学)播放前检查剩余时间:只有确实能判断出剩余课间、且 ≤3min 时才停止回队。
                // 无 CI / 课表不可用时剩余未知(null),视为课间足够,不做限制。
                if (Phase == PlayerPhase.Breaking &&
                    BreakingTimeLeft is { } breakingLeft &&
                    breakingLeft <= TimeSpan.FromMinutes(3))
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
                // 画面持续时间 = max(8s, 语音按设置重复播放的总时长 + 1s)。
                // 必须把重复次数与间隔算进去,否则第二遍播到一半画面就关了
                // (音频本身会继续放完,但画面提前消失)。
                var displaySeconds = 8.0;
                if (audioPath != null)
                {
                    var repeat = App.Settings?.RepeatCountSafe ?? 1;
                    var interval = App.Settings?.RepeatIntervalSafe ?? 0;
                    var total = EstimateAudioSeconds(audioPath) * repeat
                                + interval * Math.Max(0, repeat - 1);
                    displaySeconds = Math.Max(8.0, total + 1.0);
                }

                // 通知 UI 播放(画面 + 声音)
                OnNowPlayingChanged?.Invoke(new PlaybackRequest
                {
                    Call = call,
                    AudioPath = audioPath,
                    DisplaySeconds = displaySeconds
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
        finally
        {
            // 仅当自己仍是当前循环时才清理状态:若已被新一轮循环取代,不能误清新循环的标记与画面
            if (ReferenceEquals(_playLoopCts, cts))
            {
                _playLoopRunning = false;
                if (_playing != null)
                {
                    _playing = null;
                    OnNowPlayingChanged?.Invoke(null);
                }
            }
        }
        // 若因剩余时间不足停止,回队逻辑:队列本身未动,只是 break;上课时也保留队列
    }

    private static double EstimateAudioSeconds(string path)
    {
        try
        {
            using var reader = new MediaFoundationReader(path);
            return reader.TotalTime.TotalSeconds;
        }
        catch
        {
            try
            {
                using var reader = new WaveFileReader(path);
                return reader.TotalTime.TotalSeconds;
            }
            catch
            {
                return 8.0;
            }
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
            if (!removed && c.Id == callId)
            {
                removed = true;
                continue;
            }

            _queue.Enqueue(c);
        }

        return removed;
    }

    /// <summary>
    ///     把"是否待机"告知通道(只有轮询实现关心)。
    ///     判据是**播放阶段**而不是课表状态:阶段直接反映"此刻会不会播报",
    ///     也自动覆盖了手动确认、远程确认等绕过课表的路径。
    ///     无 ClassIsland(手动模式)时阶段不会进入课间,必须保持正常轮询,否则收不到呼叫。
    ///     本方法幂等,IPC 每秒轮询会反复调用。
    /// </summary>
    private void UpdateChannelIdle()
    {
        var idle = (App.Settings?.PollOnlyWhenBreaking ?? false)
                   && _ipc.IsConnected
                   && Phase == PlayerPhase.InClass;
        _server.SetIdle(idle);
    }

    private void SetPhase(PlayerPhase phase)
    {
        if (Phase == phase) return;
        Phase = phase;
        OnPhaseChanged?.Invoke(phase);
        UpdateChannelIdle(); // 阶段变化即刷新待机状态(下课立刻恢复拉取)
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