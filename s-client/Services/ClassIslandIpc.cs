using ClassIsland.Shared.Enums;
using ClassIsland.Shared.IPC;
using ClassIsland.Shared.IPC.Abstractions.Services;
using ClassIsland.Shared.Models.Profile;
using dotnetCampus.Ipc.CompilerServices.GeneratedProxies;

namespace SClient.Services;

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

    /// <summary>当前时间项</summary>
    public TimeLayoutItem? CurrentTimeLayoutItem { get; private set; }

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

    /// <summary>上课(ClassIsland OnClassNotifyId)</summary>
    public event Action? OnClass;

    /// <summary>课间休息 / 下课(ClassIsland OnBreakingTimeNotifyId)</summary>
    public event Action? OnBreaking;

    /// <summary>放学(ClassIsland OnAfterSchoolNotifyId)</summary>
    public event Action? OnAfterSchool;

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
                _client = new IpcClient();

                // 需在 Connect 前注册事件处理器。
                // ClassIsland 内置 4 个通知:上课 / 课间休息 / 放学 / 当前时间点状态变化,
                // 全部订阅,避免"只靠轮询 CurrentState"造成上课/下课切换滞后。
                _client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.CurrentTimeStateChangedNotifyId,
                    OnTimeStateChanged);
                _client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.OnClassNotifyId, OnClassEvent);
                _client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.OnBreakingTimeNotifyId, OnBreakingEvent);
                _client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.OnAfterSchoolNotifyId, OnAfterSchoolEvent);

                await _client.Connect();
                _lessons = _client.Provider.CreateIpcProxy<IPublicLessonsService>(_client.PeerProxy);
                IsConnected = true;
                OnConnectionChanged?.Invoke(true);

                // 连接后读取一次初始状态
                RefreshState();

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
                IsConnected = false;
                _client = null;
                _lessons = null;
                OnConnectionChanged?.Invoke(false);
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

    private void OnTimeStateChanged()
    {
        RefreshState();
    }

    private void OnClassEvent()
    {
        // 先刷新缓存状态,再广播"上课"
        RefreshState();
        IsAfterSchool = false;
        OnClass?.Invoke();
    }

    private void OnBreakingEvent()
    {
        // 先刷新缓存状态,再广播"课间休息 / 下课"
        RefreshState();
        OnBreaking?.Invoke();
    }

    private void OnAfterSchoolEvent()
    {
        // 注意顺序:RefreshState 在 OnClass 时会清掉放学标记,所以刷新之后再置位
        RefreshState();
        IsAfterSchool = true;
        OnAfterSchool?.Invoke();
    }

    private void RefreshState()
    {
        if (_lessons == null) return;
        try
        {
            var state = _lessons.CurrentState;
            CurrentState = state;
            OnClassTimeLeft = _lessons.OnClassLeftTime;
            CurrentTimeLayoutItem = _lessons.CurrentTimeLayoutItem;
            _classPlanUsable = _lessons.IsClassPlanLoaded && _lessons.IsClassPlanEnabled;
            // 状态回到上课,清除放学标记
            if (state == TimeState.OnClass) IsAfterSchool = false;
            OnStateChanged?.Invoke(state);
        }
        catch
        {
            /* IPC 调用失败忽略 */
        }
    }
}