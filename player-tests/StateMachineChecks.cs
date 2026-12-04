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
        Console.WriteLine("PlayerStateMachine regression checks passed (7 cases)");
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
        machine.OnNowPlayingChanged += request => { if (request != null) revisionsPlayed.Add(request.Call.PlaybackRevision); };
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

    private static PlayerStateMachine Create(PlayerChannel channel, ClassIslandIpc ipc,
        TtsService? tts = null, AppSettings? settings = null)
        => new(channel, ipc, tts ?? new TtsService(), settings ?? new AppSettings
        {
            RequireDismissConfirmation = false,
            BufferEnabled = false,
            StopBeforeClassMinutes = 0
        }, new AcceleratedTimeProvider(10));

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
