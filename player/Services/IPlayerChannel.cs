using Molecule.Player.Models;

namespace Molecule.Player.Services;

/// <summary>
///     教室播报端与中心服务器的通道抽象。两种实现:
///
///     - <see cref="ServerClient" />:WebSocket 长连接,消息即时到达(常驻服务器模式);
///     - <see cref="PollingChannel" />:HTTP 轮询,用于边缘 / Serverless 部署 ——
///       那里是请求级执行环境,无法维持长连接。
///
///     上层(PlayerStateMachine、主窗口)只依赖本接口与下列事件,
///     因此在设置里切换通道不需要改动任何业务代码。
/// </summary>
public interface IPlayerChannel
{
    /// <summary>是否已连通;重连中或轮询失败时为 false</summary>
    bool IsConnected { get; }

    /// <summary>连接状态变化(供 UI 显示)</summary>
    event Action<bool>? OnConnectionChanged;

    /// <summary>新呼叫入队</summary>
    event Action<CallItem>? OnCallCreated;

    /// <summary>呼叫被撤销(若正在播报,调用方需立即停止)</summary>
    event Action<CallItem>? OnCallCancel;

    /// <summary>全量队列对账(连接建立时,或轮询的每一轮)</summary>
    event Action<List<CallItem>>? OnQueueSync;

    /// <summary>服务端下发的播放器指令:dismiss=确认下课 / on_class=确认上课</summary>
    event Action<string>? OnPlayerCommand;

    /// <summary>启动。内部自行处理重连 / 重试,调用方无需关心</summary>
    Task StartAsync();

    /// <summary>
    ///     告知通道当前是否处于"待机"(例如上课中,不会有呼叫播报)。
    ///     轮询实现会降到低频保活以减少请求;长连接实现无需处理(空实现)。
    ///     恢复活跃时会立即拉取一次,不必等当前等待周期走完。
    /// </summary>
    void SetIdle(bool idle);

    /// <summary>可靠 HTTP 播报确认；只有服务端接受 playing 后才允许播放。</summary>
    Task<PlaybackReportResult> ReportPlaybackAsync(PlaybackReport report, CancellationToken token = default);

    /// <summary>尽力上报当前状态。</summary>
    Task ReportStatusAsync(PlayerStatusSnapshot status, CancellationToken token = default);

    /// <summary>停止并释放资源</summary>
    void Stop();

    /// <summary>用当前设置重新建立连接(设置保存后调用)</summary>
    void Restart();
}
