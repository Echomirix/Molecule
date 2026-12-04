using Molecule.Player.Models;
using ClassIsland.Shared.Enums;

namespace ClassIsland.Shared.Enums
{
    public enum TimeState { None, OnClass, PrepareOnClass, Breaking }
}

namespace Molecule.Player.Services
{
    public sealed class ClassIslandIpc
    {
        private bool _planUsable;
        public bool IsConnected { get; private set; }
        public TimeState CurrentState { get; private set; }
        public TimeSpan OnClassTimeLeft { get; set; }
        public bool IsAfterSchool { get; private set; }
        public bool IsBreaking => IsConnected && CurrentState == TimeState.Breaking;
        public bool IsOnClass => IsConnected && CurrentState is TimeState.OnClass or TimeState.PrepareOnClass;
        public bool IsDismissed => IsConnected && (IsBreaking || IsAfterSchool);
        public bool CanJudgeDismiss => IsConnected && _planUsable;
        public TimeSpan? BreakingTimeLeft => IsBreaking && OnClassTimeLeft > TimeSpan.Zero ? OnClassTimeLeft : null;
        public string StateText => !IsConnected ? "未连接" : IsAfterSchool ? "放学" : CurrentState.ToString();
        public event Action<TimeState>? OnStateChanged;
        public event Action<bool>? OnConnectionChanged;

        public void Connect(bool planUsable)
        {
            IsConnected = true;
            _planUsable = planUsable;
            OnConnectionChanged?.Invoke(true);
        }

        public void SetState(TimeState state, bool afterSchool = false)
        {
            CurrentState = state;
            IsAfterSchool = afterSchool;
            OnStateChanged?.Invoke(state);
        }
    }

    public sealed class TtsService
    {
        public Func<string, CancellationToken, Task<string?>> Synthesize { get; set; }
            = (_, _) => Task.FromResult<string?>(null);
        public Task<string?> SynthesizeAsync(string text, CancellationToken cancellationToken = default)
            => Synthesize(text, cancellationToken);
    }

    /// <summary>为生产状态机所检查的通道门面提供可控替身。</summary>
    internal sealed class PlayerChannel : IPlayerChannel
    {
        public bool IsConnected { get; set; } = true;
        public Func<PlaybackReport, CancellationToken, Task<PlaybackReportResult>> Report { get; set; }
            = (report, _) => Task.FromResult(new PlaybackReportResult(true, report.Event));
        public Func<Task> Flush { get; set; } = () => Task.CompletedTask;
        public Func<string, int, bool> IsPending { get; set; } = (_, _) => false;
        public readonly System.Collections.Concurrent.ConcurrentQueue<PlaybackReport> Reports = new();
        public int FlushCount { get; private set; }

        public event Action<bool>? OnConnectionChanged;
        public event Action? OnConnectionRebuilding;
        public event Action<CallItem>? OnCallCreated;
        public event Action<CallItem>? OnCallCancel;
        public event Action<List<CallItem>>? OnQueueSync;
        public event Action<string>? OnPlayerCommand;

        public void PublishCall(CallItem call) => OnCallCreated?.Invoke(call);
        public void PublishCancel(CallItem call) => OnCallCancel?.Invoke(call);
        public void PublishQueue(List<CallItem> calls) => OnQueueSync?.Invoke(calls);
        public void PublishCommand(string command) => OnPlayerCommand?.Invoke(command);
        public void PublishConnection(bool connected)
        {
            IsConnected = connected;
            OnConnectionChanged?.Invoke(connected);
        }

        public Task<PlaybackReportResult> ReportPlaybackAsync(PlaybackReport report, CancellationToken token = default)
        {
            Reports.Enqueue(report);
            return Report(report, token);
        }

        public Task FlushReportsAsync()
        {
            FlushCount++;
            return Flush();
        }

        public bool IsCompletionPending(string id, int revision) => IsPending(id, revision);
        public Task StartAsync() => Task.CompletedTask;
        public Task ReportStatusAsync(PlayerStatusSnapshot status, CancellationToken token = default) => Task.CompletedTask;
        public void SetIdle(bool idle) { }
        public void Stop() { }
        public void Restart() => OnConnectionRebuilding?.Invoke();
    }
}

namespace NAudio.Wave
{
    public abstract class WaveStream : IDisposable
    {
        public virtual TimeSpan TotalTime => TimeSpan.Zero;
        public void Dispose() { }
    }

    public sealed class WaveFileReader : WaveStream
    {
        public WaveFileReader(string path) => _ = path;
    }

    public sealed class MediaFoundationReader : WaveStream
    {
        public MediaFoundationReader(string path) => _ = path;
    }
}
