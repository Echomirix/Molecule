using System.Net;
using System.Text;
using Molecule.Player.Models;
using Molecule.Player.Services;

var pollSnapshot = new PlayerStatusSnapshot("buffering", "buffering", 2, 17, true);
var syncUri = new Uri(PollingStatusQuery.Append("https://example.invalid/api/player/sync?classid=room%20id", pollSnapshot, 30));
var syncQuery = System.Web.HttpUtility.ParseQueryString(syncUri.Query);
if (syncQuery["interval_sec"] != "30" || syncQuery["snapshot"] != System.Text.Json.JsonSerializer.Serialize(pollSnapshot))
    throw new Exception("D1 sync URL should carry the current snake_case snapshot and polling interval");
var pingUri = new Uri(PollingStatusQuery.Append("https://example.invalid/api/player/ping?classid=id", pollSnapshot, 300));
var pingQuery = System.Web.HttpUtility.ParseQueryString(pingUri.Query);
if (pingQuery["interval_sec"] != "300" || pingQuery["snapshot"] != syncQuery["snapshot"])
    throw new Exception("D1 ping should carry the same status snapshot and its keepalive interval");
if (PollingStatusQuery.Append("https://example.invalid/api/player/ping?classid=id", null, 0)
    != "https://example.invalid/api/player/ping?classid=id&interval_sec=0")
    throw new Exception("Idle polling without keepalive should not attach an unnecessary status payload");
Console.WriteLine("Polling status query regression checks passed");

await StateMachineChecks.RunAsync();
VolumeBoostChecks.Run();
EdgeGecChecks.Run();

var defaultAudioSettings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!;
if (!defaultAudioSettings.MaximizeVolumeDuringPlayback || defaultAudioSettings.PlaybackVolume != 500)
    throw new Exception("旧配置升级后应默认启用最大播报音量。");
defaultAudioSettings.MaximizeVolumeDuringPlayback = false;
defaultAudioSettings.SpeechVolume = 175;
if (defaultAudioSettings.PlaybackVolume != 175)
    throw new Exception("关闭自动音量后应使用手动设置的增益。");

var directory = Path.Combine(Path.GetTempPath(), "molecule-reports-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    var settings = new AppSettings { ServerUrl = "ws://one.invalid/ws", Classid = Guid.NewGuid().ToString() };
    var handler = new StubHandler { Online = false };
    var http = new HttpClient(handler);
    var first = new PlaybackReport(settings.Classid, "call-1", "played", "attempt-1", 0);
    var second = new PlaybackReport(settings.Classid, "call-2", "interrupted", "attempt-2", 0);
    using (var reporter = new PlaybackReporter(settings, http, directory))
    {
        await Throws(() => reporter.SendAsync(first, default));
        await Throws(() => reporter.SendAsync(second, default));
        Check(reporter.PendingCount == 2, "two offline reports must be durable");
    }
    handler.Online = true;
    handler.RejectCall = "call-2";
    using (var reporter = new PlaybackReporter(settings, new HttpClient(handler), directory))
    {
        await reporter.FlushAsync();
        Check(reporter.PendingCount == 0, "acked and definitively rejected reports leave outbox");
        Check(reporter.IsPending("call-1", 0), "stale queue snapshot after startup ACK must be suppressed");
        Check(!reporter.IsPending("call-1", 1), "higher requeue revision must be playable");
        Check(!reporter.IsPending("call-2", 0), "rejected interruption is not a completion");
        Check(handler.ReceivedCalls.TakeLast(2).SequenceEqual(new[] { "call-1", "call-2" }), "ordered replay");
        Check(reporter.LastAcknowledgedAt != null, "ack timestamp");
    }
    var other = new AppSettings { ServerUrl = "ws://two.invalid/ws", Classid = settings.Classid };
    using (var reporter = new PlaybackReporter(other, new HttpClient(handler), directory))
    {
        Check(reporter.PendingCount == 0, "different server has isolated outbox");
    }
    var blocked = new StubHandler { Online = true, BlockPlaying = true };
    using (var reporter = new PlaybackReporter(settings, new HttpClient(blocked), directory))
    {
        var playing = reporter.SendAsync(new PlaybackReport(settings.Classid, "call-3", "playing", "attempt-3", 0), default);
        await blocked.PlayingStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var terminal = new PlaybackReport(settings.Classid, "call-3", "interrupted", "attempt-3", 0);
        using var cancelled = new CancellationTokenSource();
        var sending = reporter.SendAsync(terminal, cancelled.Token);
        Check(reporter.PendingCount == 1, "terminal report must persist before network gate");
        var outbox = Directory.GetFiles(directory, "playback-outbox-*.json").Single(path =>
            File.ReadAllText(path).Contains("call-3"));
        Check(File.ReadAllText(outbox).Contains("interrupted"), "terminal report must be on disk while playing request blocks");
        cancelled.Cancel();
        try { await sending; throw new Exception("cancelled wait unexpectedly succeeded"); }
        catch (OperationCanceledException) { }
        Check(reporter.PendingCount == 1, "cancellation must preserve terminal report");
        blocked.ReleasePlaying.TrySetResult();
        await playing;
        await reporter.FlushAsync();
        Check(reporter.PendingCount == 0, "durable terminal report eventually replays");
    }
    Console.WriteLine("PlaybackReporter regression checks passed");
}
finally { Directory.Delete(directory, true); }

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
static async Task Throws(Func<Task> action)
{
    try { await action(); }
    catch (HttpRequestException) { return; }
    catch (IOException) { return; }
    throw new Exception("expected offline error");
}
sealed class StubHandler : HttpMessageHandler
{
    public bool Online;
    public string? RejectCall;
    public readonly List<string> ReceivedCalls = [];
    public bool BlockPlaying;
    public readonly TaskCompletionSource PlayingStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource ReleasePlaying = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (!Online) throw new HttpRequestException("offline");
        var body = await request.Content!.ReadAsStringAsync(token);
        using var json = System.Text.Json.JsonDocument.Parse(body);
        var call = json.RootElement.GetProperty("call_id").GetString()!;
        if (BlockPlaying && json.RootElement.GetProperty("event").GetString() == "playing")
        {
            PlayingStarted.TrySetResult();
            await ReleasePlaying.Task.WaitAsync(token);
        }
        ReceivedCalls.Add(call);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"ok\":true,\"accepted\":{(call == RejectCall ? "false" : "true")}}}", Encoding.UTF8, "application/json")
        };
    }
}
