using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Molecule.Player.Models;

namespace Molecule.Player.Services;

/// <summary>
///     轮询通道:用于边缘 / Serverless 部署(如 Cloudflare Workers)。
///
///     为什么必须轮询:边缘平台是"请求级执行环境",函数执行完即回收,无法持有 WebSocket 长连接。
///
///     一次 GET /api/player/sync 覆盖了长连接下的全部下行:
///       queue     → OnQueueSync     全量队列对账(替代 queue.sync 与 call.created)
///       cancelled → OnCallCancel    自上次拉取后被撤销的条目
///       commands  → OnPlayerCommand 远程确认上课 / 下课
///     播报状态用 POST /api/player/report 上报。
///
///     代价:呼叫到达与撤销生效的延迟最长等于一个轮询周期(见设置里的轮询间隔)。
/// </summary>
public class PollingChannel : IPlayerChannel
{
    private readonly AppSettings _settings;
    private readonly PlaybackReporter _reporter;
    private HttpClient _http = CreateHttp();
    private CancellationTokenSource? _cts;

    /// <summary>当前等待周期的取消源:SetIdle(false) 时打断等待,立即进入下一轮</summary>
    private CancellationTokenSource? _delayCts;

    /// <summary>上次成功拉取的服务器时间,用于只取增量的撤销记录</summary>
    private DateTime? _since;

    private bool _connected;

    /// <summary>待机中(上课):不拉数据,只低频保活</summary>
    private volatile bool _idle;

    private readonly object _statusLock = new();
    private readonly SemaphoreSlim _statusPostLock = new(1, 1);
    private PlayerStatusSnapshot? _latestStatus;
    private string? _latestStatusKey;

    internal PollingChannel(AppSettings settings, PlaybackReporter reporter)
    {
        _settings = settings;
        _reporter = reporter;
    }

    public bool IsConnected => _connected;

    public event Action<bool>? OnConnectionChanged;

#pragma warning disable CS0067 // 轮询以 OnQueueSync 做全量对账,无需"新增一条"的增量事件
    public event Action<CallItem>? OnCallCreated;
#pragma warning restore CS0067

    public event Action<CallItem>? OnCallCancel;
    public event Action<List<CallItem>>? OnQueueSync;
    public event Action<string>? OnPlayerCommand;

    public Task StartAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _ = LoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (_idle)
            {
                // 待机(上课):不拉数据 —— 呼叫只在课间播报,上课期间拉取毫无收益。
                // 保活间隔为 0 时连保活都省掉,此时本机在服务端会显示为离线,
                // 但下课由本机 IPC 事件立刻唤醒,所以这个"离线"只存在于上课期间。
                if (_settings.IdlePollIntervalSafe > 0) await KeepAliveAsync(token);
            }
            else
            {
                SetConnected(await PollOnceAsync(token));
            }

            // 保活间隔为 0(不保活)时无限等待,直到 SetIdle(false) 把它唤醒
            var seconds = _idle ? _settings.IdlePollIntervalSafe : _settings.PollIntervalSafe;
            var delay = seconds > 0 ? TimeSpan.FromSeconds(seconds) : Timeout.InfiniteTimeSpan;
            if (!await WaitAsync(delay, token)) return;
        }
    }

    /// <summary>待机期间的保活:只为刷新服务端的 last_seen_at,不做任何查询</summary>
    private async Task KeepAliveAsync(CancellationToken token)
    {
        try
        {
            using var res = await _http.GetAsync(
                BuildSnapshotUrl($"{_settings.EdgeBaseUrl}/api/player/ping?classid={Uri.EscapeDataString(_settings.Classid)}"), token);
        }
        catch
        {
            /* 保活失败无需处理,下一轮继续 */
        }
    }

    /// <summary>
    ///     可被 <see cref="SetIdle" /> 打断的等待(下课时要立刻恢复拉取,不能干等一个待机周期)。
    ///     返回 false 表示通道已整体取消,循环应当退出。
    /// </summary>
    private async Task<bool> WaitAsync(TimeSpan delay, CancellationToken token)
    {
        _delayCts?.Dispose();
        _delayCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            await Task.Delay(delay, _delayCts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            // token 取消 = 通道停止;仅 _delayCts 取消 = 被唤醒,立即进入下一轮
            return !token.IsCancellationRequested;
        }
    }

    /// <summary>拉取一轮;返回是否成功(失败视为离线,下一轮自动重试)</summary>
    private async Task<bool> PollOnceAsync(CancellationToken token)
    {
        try
        {
            var url = $"{_settings.EdgeBaseUrl}/api/player/sync?classid={Uri.EscapeDataString(_settings.Classid)}";
            if (_since is { } since) url += $"&since={Uri.EscapeDataString(since.ToString("O"))}";
            url = BuildSnapshotUrl(url);

            using var res = await _http.GetAsync(url, token);
            if (!res.IsSuccessStatusCode) return false;

            await using var stream = await res.Content.ReadAsStreamAsync(token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            var root = doc.RootElement;

            // 撤销优先处理:这是让"正在播报的那条"停下的唯一途径
            if (root.TryGetProperty("cancelled", out var cancelled) && cancelled.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in cancelled.EnumerateArray())
                {
                    var id = el.ToString();
                    if (string.IsNullOrEmpty(id)) continue;
                    OnCallCancel?.Invoke(new CallItem { Id = id, Classid = _settings.Classid });
                }
            }

            // 队列全量对账:调用方据此重建待播队列(幂等,重复送来的条目由其自行去重)
            var list = new List<CallItem>();
            if (root.TryGetProperty("queue", out var queue) && queue.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in queue.EnumerateArray())
                {
                    var call = CallItem.FromJson(el);
                    if (call != null) list.Add(call);
                }
            }

            OnQueueSync?.Invoke(list);

            // 远程指令(服务端已标记投递,不会重复下发)
            if (root.TryGetProperty("commands", out var commands) && commands.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in commands.EnumerateArray())
                {
                    var action = el.TryGetProperty("action", out var a) ? a.GetString() : null;
                    if (!string.IsNullOrEmpty(action)) OnPlayerCommand?.Invoke(action);
                }
            }

            if (root.TryGetProperty("server_time", out var st)
                && DateTime.TryParse(st.GetString(), null, DateTimeStyles.RoundtripKind, out var t))
            {
                _since = t;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch
        {
            return false; // 网络异常:当作离线,下一轮自动重试
        }
    }

    public Task<PlaybackReportResult> ReportPlaybackAsync(PlaybackReport report, CancellationToken token = default)
        => _reporter.SendAsync(report, token);

    public Task ReportStatusAsync(PlayerStatusSnapshot status, CancellationToken token = default)
    {
        var key = $"{status.Phase}|{status.Reason}|{status.QueueCount}|{status.ClassIslandConnected}";
        var changed = false;
        lock (_statusLock)
        {
            _latestStatus = status;
            if (key != _latestStatusKey)
            {
                _latestStatusKey = key;
                changed = true;
            }
        }
        if (changed) _ = PostLatestChangedStatusAsync(key, status, token);
        return Task.CompletedTask;
    }

    private async Task PostLatestChangedStatusAsync(
        string key,
        PlayerStatusSnapshot status,
        CancellationToken token)
    {
        try
        {
            await _statusPostLock.WaitAsync(token);
            try
            {
                lock (_statusLock)
                {
                    if (_latestStatusKey != key) return;
                }
                await _reporter.StatusAsync(status, token);
            }
            finally
            {
                _statusPostLock.Release();
            }
        }
        catch
        {
            // The latest status is also carried by the next sync/ping request.
        }
    }

    private string BuildSnapshotUrl(string url)
    {
        PlayerStatusSnapshot? snapshot;
        lock (_statusLock) snapshot = _latestStatus;
        var intervalSeconds = _idle ? _settings.IdlePollIntervalSafe : _settings.PollIntervalSafe;
        return PollingStatusQuery.Append(url, snapshot, intervalSeconds);
    }

    public void SetIdle(bool idle)
    {
        if (_idle == idle) return;
        _idle = idle;

        // 恢复活跃(下课了)时立刻拉一次,不必等当前待机周期走完。
        // 注意"下课"是本机 IPC 事件感知的,不依赖轮询,所以恢复是即时的。
        if (!idle) _delayCts?.Cancel();
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;

        _delayCts?.Cancel();
        _delayCts?.Dispose();
        _delayCts = null;

        _http.Dispose();
        _http = CreateHttp(); // Restart 会紧接着复用本实例,这里补一个新的
        SetConnected(false);
    }

    public void Restart()
    {
        Stop();
        _ = StartAsync();
    }

    private static HttpClient CreateHttp() => new() { Timeout = TimeSpan.FromSeconds(15) };

    private void SetConnected(bool value)
    {
        if (_connected == value) return;
        _connected = value;
        OnConnectionChanged?.Invoke(value);
    }
}
