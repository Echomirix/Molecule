using Avalonia.Threading;
using ClassIsland.Shared.Enums;
using ClassIsland.Shared.IPC;
using ClassIsland.Shared.IPC.Abstractions.Services;
using dotnetCampus.Ipc.CompilerServices.GeneratedProxies;

namespace Molecule.Player.Services;

/// <summary>
///     ClassIsland IPC 集成:
///     - 连接命名管道,监听上课/课间/放学/状态变化事件
///     - 通过 IPublicLessonsService 获取当前状态与课间剩余时间
///     - ClassIsland 未运行时每 5 秒轮询重连(方案 §8.1)
/// </summary>
public class ClassIslandIpc : IDisposable
{
    /// <summary>课表是否可用(已加载且启用);不可用时按纯手动模式处理</summary>
    private bool _classPlanUsable;

    private IpcClient? _client;

    private CancellationTokenSource? _cts;

    private IPublicLessonsService? _lessons;

    /// <summary>仅当 Connect() 成功并拿到服务后才为 true(避免连接挂起窗口误报)</summary>
    public bool IsConnected { get; private set; }

    public TimeState CurrentState { get; private set; } = TimeState.None;

    /// <summary>距离下一节课上课的剩余时间(课间状态下即剩余课间)</summary>
    public TimeSpan OnClassTimeLeft { get; private set; } = TimeSpan.Zero;

    /// <summary>当前是否放学(放学无 TimeState,靠事件标记)</summary>
    public bool IsAfterSchool { get; private set; }

    /// <summary>当前是否处于课间(ClassIsland 的"课间休息")</summary>
    public bool IsBreaking => IsConnected && CurrentState == TimeState.Breaking;

    /// <summary>课表上是否处于上课(含"准备上课")</summary>
    public bool IsOnClass =>
        IsConnected && CurrentState is TimeState.OnClass or TimeState.PrepareOnClass;

    /// <summary>课表上是否已下课(课间或放学)</summary>
    public bool IsDismissed => IsConnected && (IsBreaking || IsAfterSchool);

    /// <summary>是否具备"按课表判断是否已下课"的能力(未连接或课表不可用时走手动)</summary>
    public bool CanJudgeDismiss => IsConnected && _classPlanUsable;

    /// <summary>课表上下课状态文本(供磁吸挂件展示)</summary>
    public string StateText
    {
        get
        {
            if (!IsConnected) return "未连接";
            if (IsAfterSchool) return "放学";
            return CurrentState switch
            {
                TimeState.OnClass => "上课",
                TimeState.PrepareOnClass => "准备上课",
                TimeState.Breaking => "课间休息",
                _ => "—"
            };
        }
    }

    /// <summary>
    ///     剩余课间时长;不在课间或无法判断时为 null。
    ///     注意这里用的是"距离下一节课上课的剩余时间"(OnClassLeftTime)。
    ///     之前误用了 OnBreakingTimeLeftTime —— ClassIsland 对它的定义是"距下课剩余时间",
    ///     在课间状态下该值趋近 0,于是刚进课间就被判定成"剩余不足 3 分钟"而不播报。
    /// </summary>
    public TimeSpan? BreakingTimeLeft =>
        IsBreaking && OnClassTimeLeft > TimeSpan.Zero ? OnClassTimeLeft : null;

    public void Dispose()
    {
        _cts?.Cancel();
        IsConnected = false;
        _client = null;
        _lessons = null;
    }

    /// <summary>当前时间点状态变化(IPC 通知 + 每秒轮询都会触发)</summary>
    public event Action<TimeState>? OnStateChanged;

    public event Action<bool>? OnConnectionChanged;

    public async Task StartAsync()
    {
        _cts = new CancellationTokenSource();
        await ConnectLoopAsync(_cts.Token);
    }

    private async Task ConnectLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
            try
            {
                var client = new IpcClient();
                _client = client;

                // 需在 Connect 前注册事件处理器。
                // ClassIsland 内置 4 个通知:上课 / 课间休息 / 放学 / 当前时间点状态变化,
                // 全部订阅,避免"只靠轮询 CurrentState"造成上课/下课切换滞后。
                client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.CurrentTimeStateChangedNotifyId,
                    () => QueueRefresh(client));
                client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.OnClassNotifyId,
                    () => QueueRefresh(client));
                client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.OnBreakingTimeNotifyId,
                    () => QueueRefresh(client));
                client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.OnAfterSchoolNotifyId,
                    () => QueueRefresh(client, afterSchool: true));

                await client.Connect();
                token.ThrowIfCancellationRequested();
                var peer = client.PeerProxy ?? throw new IOException("ClassIsland 未返回 IPC 对端");
                _lessons = client.Provider.CreateIpcProxy<IPublicLessonsService>(peer);
                IsConnected = true;

                // 连接后读取一次初始状态
                RefreshState();
                OnConnectionChanged?.Invoke(true);

                // 保持连接:等待取消或连接断开(IPC 无主动断开事件,这里周期性刷新状态并探活)
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(1000, token);
                    RefreshState();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // ClassIsland 未运行或连接失败,5 秒后重试
                var wasConnected = IsConnected;
                IsConnected = false;
                _classPlanUsable = false;
                IsAfterSchool = false;
                CurrentState = TimeState.None;
                OnClassTimeLeft = TimeSpan.Zero;
                _client = null;
                _lessons = null;
                if (wasConnected) OnConnectionChanged?.Invoke(false);
                try
                {
                    await Task.Delay(5000, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
    }

    private void QueueRefresh(IpcClient client, bool afterSchool = false)
    {
        // IPC 回调来自后台线程，统一在 UI 线程更新课表和播放状态。
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_client, client) || !IsConnected) return;
            try
            {
                RefreshState(afterSchool);
            }
            catch
            {
                // 下一次轮询会检测断线并负责重连。
            }
        });
    }

    private void RefreshState(bool afterSchool = false)
    {
        if (_lessons == null) return;
        var state = _lessons.CurrentState;
        var classLeft = _lessons.OnClassLeftTime;
        var usable = _lessons.IsClassPlanLoaded && _lessons.IsClassPlanEnabled;

        IsAfterSchool = usable && state is not (TimeState.OnClass or TimeState.PrepareOnClass) &&
                        (afterSchool || IsAfterSchool);
        CurrentState = state;
        OnClassTimeLeft = classLeft;
        _classPlanUsable = usable;
        OnStateChanged?.Invoke(state);
    }
}
