using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Molecule.Player.Models;

namespace Molecule.Player.Services;

/// <summary>串行 HTTP 上报和有界本地完成回执。</summary>
internal sealed class PlaybackReporter : IDisposable
{
    private readonly string _baseUrl;
    private readonly string _classid;
    private readonly HttpClient _http;
    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _storeLock = new();
    private readonly List<PlaybackReport> _pending = [];
    private HashSet<string> _pendingCompletionKeys = [];
    private readonly HashSet<string> _knownCompletions = [];
    private readonly Queue<string> _knownCompletionOrder = new();
    private HashSet<string> _knownCompletionSnapshot = [];
    private string _scope = "";
    public string Scope => _scope;
    public static string ScopeFor(AppSettings settings) => settings.EdgeBaseUrl.TrimEnd('/') + "|" + settings.Classid;
    private readonly CancellationTokenSource _retryCts = new();
    private string _file = "";
    private readonly Dictionary<PlaybackReport, PlaybackReportResult> _results = [];
    private readonly Queue<PlaybackReport> _resultOrder = new();
    public int PendingCount { get { lock (_storeLock) return _pending.Count; } }
    public string? LastError { get; private set; }
    private long _lastAcknowledgedUtcTicks;
    public DateTimeOffset? LastAcknowledgedAt
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastAcknowledgedUtcTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }
    public bool IsPending(string id, int revision)
    {
        var key = $"{id}:{revision}";
        return Volatile.Read(ref _pendingCompletionKeys).Contains(key) || Volatile.Read(ref _knownCompletionSnapshot).Contains(key);
    }

    public PlaybackReporter(AppSettings settings, HttpClient? http = null, string? directory = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _directory = directory ?? Path.GetDirectoryName(AppSettings.CurrentFilePath)!;
        _baseUrl = settings.EdgeBaseUrl;
        _classid = settings.Classid;
        EnsureScope();
        _ = RetryLoopAsync(_retryCts.Token);
    }

    private void EnsureScope()
    {
        var scope = _baseUrl.TrimEnd('/') + "|" + _classid;
        if (scope == _scope) return;
        _scope = scope;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..20];
        _file = Path.Combine(_directory, $"playback-outbox-{hash}.json");
        _pending.Clear();
        try
        {
            if (File.Exists(_file)) _pending.AddRange(JsonSerializer.Deserialize<List<PlaybackReport>>(File.ReadAllText(_file)) ?? []);
        }
        catch { LastError = "本地回执文件无法读取"; }
        RefreshPendingKeys();
    }

    private void Save()
    {
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_pending));
        File.Move(temp, _file, true);
        RefreshPendingKeys();
    }

    private void RefreshPendingKeys() => Volatile.Write(ref _pendingCompletionKeys,
        _pending.Where(x => x.Event == "played").Select(x => $"{x.CallId}:{x.Revision}").ToHashSet());

    public async Task<PlaybackReportResult> SendAsync(PlaybackReport report, CancellationToken token)
    {
        if (report.Event == "heartbeat") return await PostAsync(report, token);
        var terminal = report.Event is "played" or "interrupted";
        if (terminal)
        {
            // 本地写入不等待慢速网络请求；即使等待网络锁时取消，回执仍可重放。
            lock (_storeLock)
            {
                if (!_pending.Contains(report) && !_results.ContainsKey(report))
                {
                    if (_pending.Count >= 1024) throw new IOException("本地回执队列已满");
                    _pending.Add(report);
                    Save();
                }
            }
        }
        await _gate.WaitAsync(token);
        try
        {
            if (!await FlushLockedAsync(token)) throw new IOException("待上报回执尚未送达");
            if (terminal)
            {
                lock (_storeLock)
                    return _results.TryGetValue(report, out var terminalResult) ? terminalResult : throw new InvalidDataException("回执未处理");
            }
            var result = await PostAsync(report, token);
            return result;
        }
        finally { _gate.Release(); }
    }

    public async Task FlushAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try { await FlushLockedAsync(token); }
        finally { _gate.Release(); }
    }

    private async Task<bool> FlushLockedAsync(CancellationToken token)
    {
        while (true)
        {
            PlaybackReport report;
            lock (_storeLock)
            {
                if (_pending.Count == 0) return true;
                report = _pending[0];
            }
            PlaybackReportResult result;
            try { result = await PostAsync(report, token); }
            catch { return false; }
            lock (_storeLock)
            {
                if (_results.TryAdd(report, result)) _resultOrder.Enqueue(report);
                if (_resultOrder.Count > 2048) _results.Remove(_resultOrder.Dequeue());
                if (report.Event == "played" && result.Accepted)
                {
                    var key = $"{report.CallId}:{report.Revision}";
                    if (_knownCompletions.Add(key)) _knownCompletionOrder.Enqueue(key);
                    if (_knownCompletionOrder.Count > 2048) _knownCompletions.Remove(_knownCompletionOrder.Dequeue());
                    Volatile.Write(ref _knownCompletionSnapshot, new HashSet<string>(_knownCompletions));
                }
                // 已明确拒绝的旧尝试无需继续重试。
                _pending.RemoveAt(0);
                Save();
            }
        }
    }

    private async Task RetryLoopAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            while (await timer.WaitForNextTickAsync(token))
                if (PendingCount > 0)
                    try { await FlushAsync(token); }
                    catch (Exception) when (!token.IsCancellationRequested) { LastError = "回执重试失败"; }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public void Dispose() { _retryCts.Cancel(); _http.Dispose(); }

    private async Task<PlaybackReportResult> PostAsync(PlaybackReport report, CancellationToken token)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync($"{_baseUrl}/api/player/report", report, token);
            response.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
            var root = json.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean() || !root.TryGetProperty("accepted", out var accepted))
                throw new InvalidDataException("播报确认格式错误");
            LastError = null;
            Interlocked.Exchange(ref _lastAcknowledgedUtcTicks, DateTimeOffset.UtcNow.Ticks);
            return new PlaybackReportResult(accepted.GetBoolean(), root.TryGetProperty("status", out var status) ? status.GetString() : null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LastError = ex is HttpRequestException ? "播报确认网络错误" : ex is TaskCanceledException ? "播报确认超时" : "播报确认失败";
            throw;
        }
    }

    public async Task StatusAsync(PlayerStatusSnapshot status, CancellationToken token)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync($"{_baseUrl}/api/player/status",
                new { classid = _classid, snapshot = status }, token);
            response.EnsureSuccessStatusCode();
        }
        catch { /* 状态是遥测，不阻塞播报 */ }
    }
}
