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

    public PlayerChannel(AppSettings settings)
    {
        _settings = settings;
        _inner = Create();
        Hook(_inner);
    }

    public bool IsConnected => _inner.IsConnected;

    public event Action<bool>? OnConnectionChanged;

    public event Action<CallItem>? OnCallCreated;
    public event Action<CallItem>? OnCallCancel;
    public event Action<List<CallItem>>? OnQueueSync;
    public event Action<string>? OnPlayerCommand;

    /// <summary>
    ///     按当前设置重建通道并重连。设置保存后调用 ——
    ///     模式(长连接 ↔ 轮询)或地址变化都必须重建通道,而不是简单重连。
    /// </summary>
    public void Rebuild()
    {
        _inner.Stop();
        _inner = Create();
        Hook(_inner);
        _ = _inner.StartAsync();
    }

    private IPlayerChannel Create()
        => _settings.EdgeMode ? new PollingChannel(_settings) : new ServerClient(_settings);

    /// <summary>
    ///     把内部通道的事件转发给本对象的订阅者。
    ///     用 lambda 订阅无法解绑,但旧通道在 Rebuild 时已经 Stop,不会再发出任何事件,
    ///     因此不存在重复触发或串台的问题。
    /// </summary>
    private void Hook(IPlayerChannel channel)
    {
        channel.OnConnectionChanged += (v) => OnConnectionChanged?.Invoke(v);
        channel.OnCallCreated += (c) => OnCallCreated?.Invoke(c);
        channel.OnCallCancel += (c) => OnCallCancel?.Invoke(c);
        channel.OnQueueSync += (l) => OnQueueSync?.Invoke(l);
        channel.OnPlayerCommand += (a) => OnPlayerCommand?.Invoke(a);
    }

    public Task StartAsync() => _inner.StartAsync();

    public Task ReportPlaying(string callId) => _inner.ReportPlaying(callId);

    public Task ReportPlayed(string callId) => _inner.ReportPlayed(callId);

    public void SetIdle(bool idle) => _inner.SetIdle(idle);

    public void Stop() => _inner.Stop();

    public void Restart() => _inner.Restart();
}
