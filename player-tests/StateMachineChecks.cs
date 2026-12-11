using System.Net.Http;
using ClassIsland.Shared.Enums;
using Molecule.Player.Models;
using Molecule.Player.Services;

/// <summary>直接链接生产状态机，使用无设备依赖的替身进行回归检查。</summary>
internal static class StateMachineChecks
{
    public static async Task RunAsync()
    {
        await RejectedAcknowledgementDoesNotPlay();
        await FailedAcknowledgementRetries();
        await ClassChangeDuringAcknowledgementInterrupts();
        await ClassChangeDuringSynthesisInterrupts();
        await QueueSyncFlushKeepsRevisionSemantics();
        await IncomingCallSurvivesReceiptFlush();
        await WaitStatusReasonsAreStable();
        await PreviousDayCallIsDropped();
        await MidnightClearsIdleQueue();
        await MidnightInterruptsPlayback();
        await MidnightDuringSynthesisPreventsPlayback();
        await PlaybackCompletionWaitsForUiAndDismissDelay();
        await UiCancellationRetriesWithoutExternalEvents();
        await PlaybackRequestWaitsForAudioAndDismissDelay();
        await MidnightStopsPlayingAcknowledgementRetry();
        await MidnightTimerUsesCapturedContext();
        await PostedMidnightCallbackDoesNothingAfterDispose();
        Console.WriteLine("PlayerStateMachine regression checks passed (17 cases)");
    }

    private static async Task RejectedAcknowledgementDoesNotPlay()
    {
        var channel = new PlayerChannel { Report = (_, _) => Task.FromResult(new PlaybackReportResult(false, "stale")) };
        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc);
        var playbackCount = 0;
        machine.OnNowPlayingChanged += request => { if (request != null) playbackCount++; };
        channel.PublishCall(NewCall());
        ipc.SetState(TimeState.Breaking);
        await Eventually(() => channel.Reports.Any(report => report.Event == "playing"));
        await Task.Delay(80);
        Check(playbackCount == 0, "rejected playing acknowledgement must never reach UI playback");
        Check(!channel.Reports.Any(report => report.Event == "played"), "rejected call must not emit played");
    }

    private static async Task FailedAcknowledgementRetries()
    {
        var playbackIds = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var attempts = 0;
        var channel = new PlayerChannel
        {
            Report = (report, _) =>
            {
                if (report.Event == "playing") playbackIds.Enqueue(report.PlaybackId);
                return Interlocked.Increment(ref attempts) == 1
                    ? Task.FromException<PlaybackReportResult>(new HttpRequestException("offline"))
                    : Task.FromResult(new PlaybackReportResult(true, "playing"));
            }
        };
        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc);
        channel.PublishCall(NewCall("retry"));
        ipc.SetState(TimeState.Breaking);
        await Eventually(() => Volatile.Read(ref attempts) >= 2, TimeSpan.FromSeconds(3));
        Check(channel.Reports.Any(report => report.Event == "playing"), "accepted retry must be observed");
        var sentIds = playbackIds.ToArray();
        Check(sentIds.Length >= 2 && sentIds[0] == sentIds[1], "retry after a lost playing acknowledgement must reuse the same playback id");
    }

    private static async Task ClassChangeDuringAcknowledgementInterrupts()
    {
        var entered = Signal();
        var channel = new PlayerChannel
        {
            Report = async (report, token) =>
            {
                if (report.Event == "playing")
                {
                    entered.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                return new PlaybackReportResult(true, report.Event);
            }
        };
        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc);
        var playbackCount = 0;
        machine.OnNowPlayingChanged += request => { if (request != null) playbackCount++; };
        channel.PublishCall(NewCall("class-during-ack"));
        ipc.SetState(TimeState.Breaking);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        ipc.SetState(TimeState.OnClass);
        await Eventually(() => channel.Reports.Any(report => report.Event == "interrupted"));
        await Task.Delay(80);
        Check(playbackCount == 0, "class transition during playing acknowledgement must not emit late playback");
    }

    private static async Task ClassChangeDuringSynthesisInterrupts()
    {
        var entered = Signal();
        var channel = new PlayerChannel();
        var ipc = ReadyForBreak();
        var tts = new TtsService
        {
            Synthesize = async (_, token) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return null;
            }
        };
        using var machine = Create(channel, ipc, tts);
        var playbackCount = 0;
        machine.OnNowPlayingChanged += request => { if (request != null) playbackCount++; };
        channel.PublishCall(NewCall("class-during-tts"));
        ipc.SetState(TimeState.Breaking);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        ipc.SetState(TimeState.OnClass);
        await Eventually(() => channel.Reports.Any(report => report.Event == "interrupted"));
        await Task.Delay(80);
        Check(playbackCount == 0, "class transition during synthesis must not emit late playback");
    }

    private static async Task QueueSyncFlushKeepsRevisionSemantics()
    {
        var playedAttempts = 0;
        var pending = new HashSet<(string Id, int Revision)>();
        var channel = new PlayerChannel
        {
            Report = (report, _) =>
            {
                if (report.Event == "played" && Interlocked.Increment(ref playedAttempts) == 1)
                {
                    channelPending(report);
                    return Task.FromException<PlaybackReportResult>(new HttpRequestException("offline"));
                }
                return Task.FromResult(new PlaybackReportResult(true, report.Event));
            },
            Flush = () =>
            {
                channelPending(null);
                return Task.CompletedTask;
            }
        };
        void channelPending(PlaybackReport? report)
        {
            if (report is { Event: "played" }) pending.Add((report.CallId, report.Revision));
            else if (report == null) pending.Clear();
        }
        channel.IsPending = (id, revision) => pending.Contains((id, revision));

        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc);
        var revisionsPlayed = new List<int>();
        machine.OnNowPlayingChanged += request =>
        {
            if (request == null) return;
            revisionsPlayed.Add(request.Call.PlaybackRevision);
            request.Complete();
        };
        var call = NewCall("revision");
        channel.PublishCall(call);
        ipc.SetState(TimeState.Breaking);
        await Eventually(() => Volatile.Read(ref playedAttempts) == 1, TimeSpan.FromSeconds(3));

        channel.PublishQueue([Clone(call, revision: 0)]);
        await Eventually(() => channel.FlushCount > 0);
        await Task.Delay(180);
        Check(revisionsPlayed.Count == 1, "queue sync must not replay a completed revision after report flush");

        channel.PublishQueue([Clone(call, revision: 1)]);
        await Eventually(() => revisionsPlayed.Count >= 2, TimeSpan.FromSeconds(2));
        Check(revisionsPlayed[1] == 1, "higher playback revision must permit explicit replay");
    }

    private static async Task IncomingCallSurvivesReceiptFlush()
    {
        var flush = Signal();
        var channel = new PlayerChannel { Flush = () => flush.Task };
        using var machine = Create(channel, ReadyForBreak());
        channel.PublishQueue([NewCall("from-snapshot")]);
        channel.PublishCall(NewCall("arrived-during-flush"));
        flush.SetResult();
        await Task.Delay(80);
        Check(machine.StatusSnapshot.QueueCount == 2, "a new pushed call must survive receipt flushing for an older queue snapshot");
    }

    private static async Task WaitStatusReasonsAreStable()
    {
        var channel = new PlayerChannel();
        var ipc = new ClassIslandIpc();
        var settings = new AppSettings { RequireDismissConfirmation = false, BufferEnabled = true, BufferSeconds = 3 };
        using var machine = Create(channel, ipc, settings: settings);
        Check(machine.StatusSnapshot.Reason == "waiting_schedule", "unavailable schedule reason");
        ipc.Connect(planUsable: true);
        Check(machine.StatusSnapshot.Reason == "waiting_schedule", "automatic mode waits for a usable schedule state");
        ipc.SetState(TimeState.OnClass);
        Check(machine.StatusSnapshot.Reason == "on_class", "on-class reason");
        ipc.SetState(TimeState.Breaking);
        Check(machine.StatusSnapshot.Reason == "buffering", "buffer countdown reason");
        await Task.Delay(40);
        using var manual = Create(new PlayerChannel(), new ClassIslandIpc(),
            settings: new AppSettings { RequireDismissConfirmation = true });
        Check(manual.StatusSnapshot.Reason == "waiting_confirmation", "manual mode waits for confirmation without ClassIsland");
    }

    private static async Task PreviousDayCallIsDropped()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.FromHours(8)));
        var channel = new PlayerChannel();
        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc, timeProvider: clock);
        ipc.SetState(TimeState.Breaking);
        var old = NewCall("old");
        old.CreatedAt = "2026-12-03T23:59:59+08:00";
        channel.PublishCall(old);
        channel.PublishQueue([old]);
        await Task.Delay(30);
        Check(machine.StatusSnapshot.QueueCount == 0, "previous-day call must not enter push or sync queue");
        Check(!channel.Reports.Any(r => r.CallId == old.Id), "expired call must not send playing or played");
    }

    private static async Task MidnightClearsIdleQueue()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 23, 59, 59, TimeSpan.FromHours(8)));
        var channel = new PlayerChannel();
        using var machine = Create(channel, ReadyForBreak(), timeProvider: clock);
        var call = NewCall("idle-midnight");
        call.CreatedAt = clock.GetUtcNow().ToString("O");
        channel.PublishCall(call);
        Check(machine.StatusSnapshot.QueueCount == 1, "today's waiting call should be queued");
        clock.Advance(TimeSpan.FromSeconds(1));
        await Eventually(() => machine.StatusSnapshot.QueueCount == 0);
        Check(!channel.Reports.Any(r => r.Event == "played"), "idle expiry must not report played");
    }

    private static async Task MidnightInterruptsPlayback()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 23, 59, 59, TimeSpan.FromHours(8)));
        var channel = new PlayerChannel();
        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc, timeProvider: clock);
        var stopped = false;
        machine.OnNowPlayingChanged += request => { if (request == null) stopped = true; };
        var call = NewCall("playing-midnight");
        call.CreatedAt = clock.GetUtcNow().ToString("O");
        channel.PublishCall(call);
        ipc.SetState(TimeState.Breaking);
        await Eventually(() => channel.Reports.Any(r => r.Event == "playing"));
        clock.Advance(TimeSpan.FromSeconds(1));
        await Eventually(() => stopped && channel.Reports.Any(r => r.Event == "interrupted"));
        Check(machine.StatusSnapshot.QueueCount == 0, "expired playback must not requeue");
        Check(!channel.Reports.Any(r => r.Event == "played"), "expiry must not report played");
    }

    private static async Task MidnightDuringSynthesisPreventsPlayback()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 23, 59, 59, TimeSpan.FromHours(8)));
        var entered = Signal();
        var release = Signal();
        var tts = new TtsService { Synthesize = async (_, _) => { entered.SetResult(); await release.Task; return null; } };
        var channel = new PlayerChannel();
        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc, tts, timeProvider: clock);
        var playbackCount = 0;
        machine.OnNowPlayingChanged += request => { if (request != null) playbackCount++; };
        var call = NewCall("tts-midnight");
        call.CreatedAt = clock.GetUtcNow().ToString("O");
        channel.PublishCall(call);
        ipc.SetState(TimeState.Breaking);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        clock.Advance(TimeSpan.FromSeconds(1));
        release.SetResult();
        await Eventually(() => channel.Reports.Any(r => r.Event == "interrupted"));
        Check(playbackCount == 0, "TTS finishing after midnight must not start playback");
        Check(!channel.Reports.Any(r => r.Event == "played"), "TTS expiry must not report played");
    }

    private static async Task PlaybackCompletionWaitsForUiAndDismissDelay()
    {
        var channel = new PlayerChannel();
        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc);
        var shown = Signal();
        var playbackCount = 0;
        PlaybackRequest? request = null;
        machine.OnNowPlayingChanged += value =>
        {
            if (value == null) return;
            playbackCount++;
            request = value;
            shown.TrySetResult();
        };
        var call = NewCall("actual-playback-duration");
        call.DismissDelaySeconds = 3;
        channel.PublishCall(call);
        ipc.SetState(TimeState.Breaking);
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var nextCall = NewCall("must-wait-for-current-playback");
        channel.PublishCall(nextCall);
        await Task.Yield();
        Check(!channel.Reports.Any(report => report.Event == "played"),
            "playback remains active until the UI reports actual audio completion");
        Check(playbackCount == 1, "the next call cannot start while the UI completion signal is pending");

        request!.Complete();
        await Eventually(() => channel.Reports.Any(report => report.Event == "played"));
        Check(request.Completion.IsCompletedSuccessfully, "the UI completion signal is observed before the played receipt");
    }

    private static async Task UiCancellationRetriesWithoutExternalEvents()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.FromHours(8)));
        var channel = new PlayerChannel();
        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc, timeProvider: clock);
        var firstShown = Signal();
        var retryShown = Signal();
        var requests = 0;
        PlaybackRequest? activeRequest = null;
        machine.OnNowPlayingChanged += request =>
        {
            if (request == null) return;
            if (Interlocked.Increment(ref requests) == 1)
            {
                activeRequest = request;
                firstShown.TrySetResult();
            }
            else retryShown.TrySetResult();
        };
        channel.PublishCall(NewCall("ui-close-retry"));
        ipc.SetState(TimeState.Breaking);
        await firstShown.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // 模拟窗口被关闭：取消 UI completion，但不改变 ClassIsland/队列状态。
        activeRequest!.Cancel();
        await Eventually(() => clock.HasTimerDueWithin(TimeSpan.FromSeconds(5)));
        clock.Advance(TimeSpan.FromSeconds(5));
        await retryShown.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Check(requests == 2, "a UI cancellation retries the queued call after five seconds without another event");
        Check(!channel.Reports.Any(report => report.Event == "played"), "cancelling the old UI request never reports played");
    }

    private static async Task PlaybackRequestWaitsForAudioAndDismissDelay()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.FromHours(8)));
        var request = new PlaybackRequest { Call = NewCall("audio-timeline"), DisplaySeconds = 8 };
        request.Call.DismissDelaySeconds = 3;
        var audio = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = request.WaitUntilCanDismissAsync(audio.Task, CancellationToken.None, clock);
        Check(!waiting.IsCompleted, "the dismissal timeline waits for every audio pass to finish");
        audio.SetResult(true);
        await Eventually(() => clock.HasTimerDueWithin(TimeSpan.FromSeconds(3)));
        clock.Advance(TimeSpan.FromSeconds(2));
        Check(!waiting.IsCompleted, "three-second dwell is not shortened");
        clock.Advance(TimeSpan.FromSeconds(1));
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));

        request.Call.DismissDelaySeconds = 0;
        var immediate = request.WaitUntilCanDismissAsync(Task.FromResult(true), CancellationToken.None, clock);
        await immediate.WaitAsync(TimeSpan.FromSeconds(2));

        request.Call.DismissDelaySeconds = 999;
        var capped = request.WaitUntilCanDismissAsync(Task.FromResult(true), CancellationToken.None, clock);
        await Eventually(() => clock.HasTimerDueWithin(TimeSpan.FromSeconds(300)));
        clock.Advance(TimeSpan.FromSeconds(299));
        Check(!capped.IsCompleted, "maximum dwell is clamped to 300 seconds");
        clock.Advance(TimeSpan.FromSeconds(1));
        await capped.WaitAsync(TimeSpan.FromSeconds(2));

        request.Call.DismissDelaySeconds = 0;
        var noAudio = request.WaitUntilCanDismissAsync(Task.FromResult(false), CancellationToken.None, clock);
        await Eventually(() => clock.HasTimerDueWithin(TimeSpan.FromSeconds(8)));
        clock.Advance(TimeSpan.FromSeconds(7));
        Check(!noAudio.IsCompleted, "failed or absent audio retains the eight-second reading minimum");
        clock.Advance(TimeSpan.FromSeconds(1));
        await noAudio.WaitAsync(TimeSpan.FromSeconds(2));
    }

    private static async Task MidnightStopsPlayingAcknowledgementRetry()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 23, 59, 59, TimeSpan.FromHours(8)));
        var attempts = 0;
        var channel = new PlayerChannel
        {
            Report = (report, _) => report.Event == "playing"
                ? FailPlaying()
                : Task.FromResult(new PlaybackReportResult(true, report.Event))
        };
        Task<PlaybackReportResult> FailPlaying()
        {
            Interlocked.Increment(ref attempts);
            return Task.FromException<PlaybackReportResult>(new HttpRequestException("offline"));
        }
        var ipc = ReadyForBreak();
        using var machine = Create(channel, ipc, timeProvider: clock);
        var call = NewCall("retry-midnight");
        call.CreatedAt = clock.GetUtcNow().ToString("O");
        channel.PublishCall(call);
        ipc.SetState(TimeState.Breaking);
        await Eventually(() => Volatile.Read(ref attempts) == 1);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Eventually(() => machine.StatusSnapshot.QueueCount == 0);
        clock.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(30);
        Check(Volatile.Read(ref attempts) == 1, "expired playing acknowledgement must stop retrying");
        Check(!channel.Reports.Any(r => r.Event == "played"), "expired retry must not report played");
    }

    private static async Task MidnightTimerUsesCapturedContext()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 23, 59, 59, TimeSpan.FromHours(8)));
        var context = new BufferedSynchronizationContext();
        var channel = new PlayerChannel();
        using var machine = CreateOnContext(channel, ReadyForBreak(), clock, context);
        var call = NewCall("context-midnight");
        call.CreatedAt = clock.GetUtcNow().ToString("O");
        channel.PublishCall(call);

        await Task.Run(() => clock.Advance(TimeSpan.FromSeconds(1)));
        Check(context.PendingCount == 1, "background timer must post to the captured context");
        Check(machine.StatusSnapshot.QueueCount == 1, "background timer must not mutate the queue directly");
        context.Drain();
        Check(machine.StatusSnapshot.QueueCount == 0, "posted midnight callback must clear expired queue");
    }

    private static async Task PostedMidnightCallbackDoesNothingAfterDispose()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 23, 59, 59, TimeSpan.FromHours(8)));
        var context = new BufferedSynchronizationContext();
        var channel = new PlayerChannel();
        var machine = CreateOnContext(channel, ReadyForBreak(), clock, context);
        var call = NewCall("disposed-midnight");
        call.CreatedAt = clock.GetUtcNow().ToString("O");
        channel.PublishCall(call);

        await Task.Run(() => clock.Advance(TimeSpan.FromSeconds(1)));
        Check(context.PendingCount == 1, "timer callback must be queued before disposal");
        machine.Dispose();
        context.Drain();
        Check(machine.StatusSnapshot.QueueCount == 1, "posted callback must not change disposed state machine");
        Check(context.PendingCount == 0, "disposed callback must not rearm the timer");
    }

    private static PlayerStateMachine CreateOnContext(PlayerChannel channel, ClassIslandIpc ipc,
        TimeProvider clock, SynchronizationContext context)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            return Create(channel, ipc, timeProvider: clock);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static PlayerStateMachine Create(PlayerChannel channel, ClassIslandIpc ipc,
        TtsService? tts = null, AppSettings? settings = null, TimeProvider? timeProvider = null)
        => new(channel, ipc, tts ?? new TtsService(), settings ?? new AppSettings
        {
            RequireDismissConfirmation = false,
            BufferEnabled = false,
            StopBeforeClassMinutes = 0
        }, timeProvider ?? new AcceleratedTimeProvider(10));

    private static ClassIslandIpc ReadyForBreak()
    {
        var ipc = new ClassIslandIpc();
        ipc.Connect(planUsable: true);
        return ipc;
    }

    private static CallItem NewCall(string id = "call") => new()
    {
        Id = id,
        Classid = "class",
        StudentName = "Student",
        Location = "Office",
        PlaybackRevision = 0
    };

    private static CallItem Clone(CallItem call, int revision) => new()
    {
        Id = call.Id,
        Classid = call.Classid,
        StudentName = call.StudentName,
        Location = call.Location,
        PlaybackRevision = revision
    };

    private static TaskCompletionSource Signal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task Eventually(Func<bool> predicate, TimeSpan? timeout = null)
    {
        var end = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(1));
        while (!predicate())
        {
            if (DateTime.UtcNow >= end) throw new TimeoutException("state machine condition was not reached");
            await Task.Delay(10);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

/// <summary>缩短等待时间，覆盖生产状态机的延迟和取消路径。</summary>
internal sealed class AcceleratedTimeProvider(double factor) : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        => new AcceleratedTimer(callback, state, Scale(dueTime), Scale(period));

    private TimeSpan Scale(TimeSpan time)
        => time == Timeout.InfiniteTimeSpan ? time : TimeSpan.FromTicks(Math.Max(1, (long)(time.Ticks / factor)));

    private sealed class AcceleratedTimer : ITimer
    {
        private readonly Timer _timer;
        public AcceleratedTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
            => _timer = new Timer(callback, state, due, period);
        public bool Change(TimeSpan dueTime, TimeSpan period) => _timer.Change(dueTime, period);
        public void Dispose() => _timer.Dispose();
        public ValueTask DisposeAsync() => _timer.DisposeAsync();
    }
}

internal sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now.ToUniversalTime();
    private readonly List<ManualTimer> _timers = [];

    public bool HasTimerDueWithin(TimeSpan duration)
        => _timers.Any(timer => timer.Due is { } due && due > _now && due <= _now + duration);

    public override DateTimeOffset GetUtcNow() => _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state, dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        var target = _now + by;
        while (true)
        {
            var next = _timers.Where(t => t.Due is { } due && due <= target)
                .OrderBy(t => t.Due).FirstOrDefault();
            if (next == null) break;
            _now = next.Due!.Value;
            next.Fire();
        }
        _now = target;
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly ManualTimeProvider _clock;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private TimeSpan _period;
        public DateTimeOffset? Due { get; private set; }

        public ManualTimer(ManualTimeProvider clock, TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
        {
            _clock = clock;
            _callback = callback;
            _state = state;
            Change(due, period);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _period = period;
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : _clock._now + dueTime;
            return true;
        }

        public void Fire()
        {
            Due = _period == Timeout.InfiniteTimeSpan ? null : _clock._now + _period;
            _callback(_state);
        }

        public void Dispose() => Due = null;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}

internal sealed class BufferedSynchronizationContext : SynchronizationContext
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
    public int PendingCount => _pending.Count;
    public override void Post(SendOrPostCallback callback, object? state) => _pending.Enqueue((callback, state));
    public void Drain()
    {
        while (_pending.TryDequeue(out var work)) work.Callback(work.State);
    }
}
