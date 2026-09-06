using ClassIsland.Shared.IPC;
using ClassIsland.Shared.IPC.Abstractions.Services;
using ClassIsland.Shared.Enums;
using ClassIsland.Shared.Models.Profile;
using dotnetCampus.Ipc.CompilerServices.GeneratedProxies;

namespace SClient.Services;

/// <summary>
/// ClassIsland IPC 集成:
///  - 连接命名管道,监听上课/课间/放学/状态变化事件
///  - 通过 IPublicLessonsService 获取当前状态与课间剩余时间
///  - ClassIsland 未运行时每 5 秒轮询重连(方案 §8.1)
/// </summary>
public class ClassIslandIpc : IDisposable
{
    private IpcClient? _client;
    private IPublicLessonsService? _lessons;
    private CancellationTokenSource? _cts;
    /// <summary>仅当 Connect() 成功并拿到服务后才为 true(避免连接挂起窗口误报)</summary>
    private bool _connected;

    public event Action<TimeState>? OnStateChanged;
    public event Action? OnAfterSchool;
    public event Action<bool>? OnConnectionChanged;

    public bool IsConnected => _connected;

    private TimeState _currentState = TimeState.None;
    public TimeState CurrentState => _currentState;

    private TimeSpan _breakingTimeLeft = TimeSpan.Zero;
    public TimeSpan BreakingTimeLeft => _breakingTimeLeft;

    private TimeSpan _onClassTimeLeft = TimeSpan.Zero;
    public TimeSpan OnClassTimeLeft => _onClassTimeLeft;

    /// <summary>当前时间项(用于取课间开始时间 = 下课点)</summary>
    private TimeLayoutItem? _currentItem;
    public TimeLayoutItem? CurrentTimeLayoutItem => _currentItem;

    /// <summary>当前是否放学(放学无 TimeState,靠事件标记)</summary>
    public bool IsAfterSchool { get; private set; }

    public async Task StartAsync()
    {
        _cts = new CancellationTokenSource();
        await ConnectLoopAsync(_cts.Token);
    }

    private async Task ConnectLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                _client = new IpcClient();

                // 需在 Connect 前注册事件处理器
                _client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.CurrentTimeStateChangedNotifyId, OnTimeStateChanged);
                _client.JsonIpcProvider.AddNotifyHandler(IpcRoutedNotifyIds.OnAfterSchoolNotifyId, OnAfterSchoolEvent);

                await _client.Connect();
                _lessons = _client.Provider.CreateIpcProxy<IPublicLessonsService>(_client.PeerProxy);
                _connected = true;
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
                _connected = false;
                _client = null;
                _lessons = null;
                OnConnectionChanged?.Invoke(false);
                try { await Task.Delay(5000, token); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private void OnTimeStateChanged()
    {
        RefreshState();
    }

    private void OnAfterSchoolEvent()
    {
        IsAfterSchool = true;
        OnAfterSchool?.Invoke();
    }

    private void RefreshState()
    {
        if (_lessons == null) return;
        try
        {
            var state = _lessons.CurrentState;
            _currentState = state;
            _breakingTimeLeft = _lessons.OnBreakingTimeLeftTime;
            _onClassTimeLeft = _lessons.OnClassLeftTime;
            _currentItem = _lessons.CurrentTimeLayoutItem;
            // 状态回到上课,清除放学标记
            if (state == TimeState.OnClass) IsAfterSchool = false;
            OnStateChanged?.Invoke(state);
        }
        catch { /* IPC 调用失败忽略 */ }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _connected = false;
        _client = null;
        _lessons = null;
    }
}
