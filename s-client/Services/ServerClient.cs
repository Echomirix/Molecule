using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using SClient.Models;

namespace SClient.Services;

/// <summary>
///     S 端与中心服务器的 WebSocket 连接:
///     - 连接 ws://host/ws?classid=xxx
///     - 接收 call.created(新呼叫)、call.cancel(撤销)、queue.sync(补播)
///     - 上报 call.playing / call.played
/// </summary>
public class ServerClient
{
    private readonly AppSettings _settings;
    private CancellationTokenSource? _cts;
    private ClientWebSocket? _ws;

    public ServerClient(AppSettings settings)
    {
        _settings = settings;
    }

    public bool IsConnected => _ws?.State == WebSocketState.Open;

    private string WsUrl => $"{_settings.ServerUrl}?classid={_settings.Classid}";

    public event Action<CallItem>? OnCallCreated;
    public event Action<CallItem>? OnCallCancel;
    public event Action<List<CallItem>>? OnQueueSync;

    /// <summary>服务端下发的播放器指令:action = dismiss(确认下课) / on_class(确认上课)</summary>
    public event Action<string>? OnPlayerCommand;

    public event Action<bool>? OnConnectionChanged;

    public async Task StartAsync()
    {
        _cts = new CancellationTokenSource();
        await ConnectLoopAsync(_cts.Token);
    }

    private async Task ConnectLoopAsync(CancellationToken token)
    {
        var retryDelay = TimeSpan.FromSeconds(1);
        while (!token.IsCancellationRequested)
            try
            {
                _ws = new ClientWebSocket();
                await _ws.ConnectAsync(new Uri(WsUrl), token);
                OnConnectionChanged?.Invoke(true);
                retryDelay = TimeSpan.FromSeconds(1);

                // 心跳与接收并行:教室呼叫是低频事件,链路经常长时间没有业务数据,
                // 而 NAT / 代理 / 防火墙会静默丢弃空闲连接(表现为"教室莫名离线,
                // 要等下一条消息或超时才恢复")。定期上报让链路保持活跃。
                using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                var heartbeat = HeartbeatLoopAsync(heartbeatCts.Token);
                try
                {
                    await ReceiveLoopAsync(_ws, token);
                }
                finally
                {
                    heartbeatCts.Cancel();
                    try
                    {
                        await heartbeat;
                    }
                    catch
                    {
                        /* 取消导致的异常,忽略 */
                    }
                }
            }
            catch (Exception)
            {
                // 主动停止(Restart / 退出)引发的异常:直接结束循环。
                // 用异常类型无关的写法兜住 dispose / 取消 / 连接失败的所有路径,
                // 避免 Restart 时抛出未被观察的 Task 异常。
                if (token.IsCancellationRequested) break;

                OnConnectionChanged?.Invoke(false);
                // 指数退避重连
                await Task.Delay(retryDelay, token).ContinueWith(_ => { });
                retryDelay = TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 2, 30));
            }
    }

    /// <summary>
    ///     心跳:每 30 秒上报一次 player.status(服务端 handleSMessage 已有该分支)。
    ///     发送失败不在这里处理 —— 接收循环会感知连接断开并触发重连。
    /// </summary>
    private async Task HeartbeatLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await SendAsync(new {type = "player.status"});
            }
            catch
            {
                /* 交给接收循环感知并重连 */
            }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken token)
    {
        var buffer = new byte[64 * 1024];
        var sb = new StringBuilder();
        while (ws.State == WebSocketState.Open && !token.IsCancellationRequested)
        {
            sb.Clear();
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (result.MessageType == WebSocketMessageType.Close) return;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            } while (!result.EndOfMessage);

            HandleMessage(sb.ToString());
        }
    }

    private void HandleMessage(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();

            switch (type)
            {
                case "call.created":
                {
                    var call = DeserializeCall(root.GetProperty("call"));
                    if (call != null) OnCallCreated?.Invoke(call);
                    break;
                }
                case "call.cancel":
                {
                    var call = DeserializeCall(root.GetProperty("call"));
                    if (call != null) OnCallCancel?.Invoke(call);
                    break;
                }
                case "player.command":
                {
                    var action = root.TryGetProperty("action", out var a) ? a.GetString() : null;
                    if (!string.IsNullOrEmpty(action)) OnPlayerCommand?.Invoke(action);
                    break;
                }
                case "queue.sync":
                {
                    var list = new List<CallItem>();
                    if (root.TryGetProperty("calls", out var arr))
                        foreach (var el in arr.EnumerateArray())
                        {
                            var c = DeserializeCall(el);
                            if (c != null) list.Add(c);
                        }

                    OnQueueSync?.Invoke(list);
                    break;
                }
            }
        }
        catch
        {
            /* 忽略无法解析的消息 */
        }
    }

    private static CallItem? DeserializeCall(JsonElement el)
    {
        try
        {
            return new CallItem
            {
                Id = el.TryGetProperty("id", out var id) ? id.ToString() : "",
                Classid = el.TryGetProperty("classid", out var cid) ? cid.GetString() ?? "" : "",
                TeacherId = el.TryGetProperty("teacher_id", out var tid) && tid.ValueKind != JsonValueKind.Null
                    ? tid.GetString()
                    : null,
                Kind = el.TryGetProperty("kind", out var k) ? k.GetString() ?? "call" : "call",
                StudentName = el.TryGetProperty("student_name", out var sn) ? sn.GetString() ?? "" : "",
                Content = el.TryGetProperty("content", out var ct) ? ct.GetString() ?? "" : "",
                Reason = el.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "",
                Location = el.TryGetProperty("location", out var loc) ? loc.GetString() ?? "办公室" : "办公室",
                TeacherName = el.TryGetProperty("teacher_name", out var tn) ? tn.GetString() ?? "" : "",
                Status = el.TryGetProperty("status", out var st) ? st.GetString() ?? "queued" : "queued",
                CreatedAt = el.TryGetProperty("created_at", out var ca) ? ca.ToString() : null
            };
        }
        catch
        {
            return null;
        }
    }

    private async Task SendAsync(object payload)
    {
        if (_ws?.State != WebSocketState.Open) return;
        var json = JsonSerializer.Serialize(payload);
        var bytes = Encoding.UTF8.GetBytes(json);
        await _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    public Task ReportPlaying(string callId)
    {
        return SendAsync(new { type = "call.playing", call_id = callId });
    }

    public Task ReportPlayed(string callId)
    {
        return SendAsync(new { type = "call.played", call_id = callId });
    }

    public void Stop()
    {
        _cts?.Cancel();
        try
        {
            _ws?.Dispose();
        }
        catch
        {
        }
    }

    /// <summary>
    ///     用当前设置重新建立连接。
    ///     服务器地址只在建连时读取,不重连的话旧连接会一直指向老地址,
    ///     要等它自己断开(指数退避最长 30 秒)才会切换到新地址。
    /// </summary>
    public void Restart()
    {
        Stop();
        _ = StartAsync();
    }
}