using Molecule.Player.Models;

namespace Molecule.Player.Services;

/// <summary>
///     通道门面:按设置选择具体实现(WebSocket 长连接或 HTTP 轮询),对外只暴露一个 IPlayerChannel。
///
///     这样上层只订阅一次事件:在设置里切换「边缘服务」开关时,只替换内部通道,
///     既不需要重新接线,也不会漏订阅或多订阅。
/// </summary>
public class PlayerChannel : IPlayerChannel
{
    private readonly AppSettings _settings;
    private IPlayerChannel _inner;
    private PlaybackReporter _reporter;
    private readonly List<PlaybackReporter> _retiredReporters = [];

    public PlayerChannel(AppSettings settings)
    {
        _settings = settings;
        _reporter = new PlaybackReporter(settings);
        _inner = Create();
        Hook(_inner);
    }

    public bool IsConnected => _inner.IsConnected;

    public event Action<bool>? OnConnectionChanged;

    public event Action<CallItem>? OnCallCreated;
    public event Action<CallItem>? OnCallCancel;
    public event Action<List<CallItem>>? OnQueueSync;
    public event Action<string>? OnPlayerCommand;
    public event Action? OnConnectionRebuilding;

    /// <summary>
    ///     按当前设置重建通道并重连。设置保存后调用 ——
    ///     模式(长连接 ↔ 轮询)或地址变化都必须重建通道,而不是简单重连。
    /// </summary>
    public void Rebuild()
    {
        OnConnectionRebuilding?.Invoke();
        if (_reporter.Scope != PlaybackReporter.ScopeFor(_settings))
        {
            _retiredReporters.Add(_reporter);
            var scope = PlaybackReporter.ScopeFor(_settings);
            var existing = _retiredReporters.FindIndex(r => r.Scope == scope);
            if (existing >= 0)
            {
                _reporter = _retiredReporters[existing];
                _retiredReporters.RemoveAt(existing);
            }
            else _reporter = new PlaybackReporter(_settings);
        }
        _inner.Stop();
        _inner = Create();
        Hook(_inner);
        _ = _inner.StartAsync();
    }

    private IPlayerChannel Create()
        => _settings.EdgeMode ? new PollingChannel(_settings, _reporter) : new ServerClient(_settings, _reporter);

    /// <summary>
    ///     把内部通道的事件转发给本对象的订阅者。
    ///     转发时核对当前通道，丢弃切换前旧连接的迟到事件。
    /// </summary>
    private void Hook(IPlayerChannel channel)
    {
        channel.OnConnectionChanged += (v) => { if (ReferenceEquals(channel, _inner)) OnConnectionChanged?.Invoke(v); };
        channel.OnCallCreated += (c) => { if (ReferenceEquals(channel, _inner)) OnCallCreated?.Invoke(c); };
        channel.OnCallCancel += (c) => { if (ReferenceEquals(channel, _inner)) OnCallCancel?.Invoke(c); };
        channel.OnQueueSync += (l) => { if (ReferenceEquals(channel, _inner)) OnQueueSync?.Invoke(l); };
        channel.OnPlayerCommand += (a) => { if (ReferenceEquals(channel, _inner)) OnPlayerCommand?.Invoke(a); };
    }

    public Task StartAsync() => _inner.StartAsync();

    public Task<PlaybackReportResult> ReportPlaybackAsync(PlaybackReport report, CancellationToken token = default)
        => _reporter.SendAsync(report, token);

    public Task FlushReportsAsync(CancellationToken token = default) => _reporter.FlushAsync(token);
    public bool IsCompletionPending(string id, int revision) => _reporter.IsPending(id, revision);
    public int PendingReportCount => _reporter.PendingCount;
    public string? LastReportError => _reporter.LastError;
    public DateTimeOffset? LastReportAcknowledgedAt => _reporter.LastAcknowledgedAt;
    public Task ReportStatusAsync(PlayerStatusSnapshot status, CancellationToken token = default)
        => _inner is PollingChannel polling
            ? polling.ReportStatusAsync(status, token)
            : _reporter.StatusAsync(status, token);

    public void SetIdle(bool idle) => _inner.SetIdle(idle);

    public void Stop()
    {
        _inner.Stop();
        _reporter.Dispose();
        foreach (var reporter in _retiredReporters) reporter.Dispose();
        _retiredReporters.Clear();
    }

    public void Restart() => Rebuild();
}
