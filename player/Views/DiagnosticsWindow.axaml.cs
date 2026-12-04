using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Molecule.Player.Models;
using Molecule.Player.Services;
using Molecule.Player.Utils;

namespace Molecule.Player.Views;

public partial class DiagnosticsWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource _lifetime = new();
    private string _serverResult = "未检查";
    private string _audioResult = "未试听";
    private string _toastResult = "未发送";

    public DiagnosticsWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => RefreshLiveStatus();
        _timer.Start();
        RefreshLiveStatus();
    }

    private void RefreshLiveStatus()
    {
        RuntimeText.Text = $"系统：{System.Runtime.InteropServices.RuntimeInformation.OSDescription}；运行时：.NET {Environment.Version}；进程：{(Environment.Is64BitProcess ? "64 位" : "32 位")}";
        ConfigText.Text = $"配置文件：{AppSettings.CurrentFilePath}\n连接模式：{(App.Settings.EdgeMode ? "HTTP 轮询" : "WebSocket")}；服务器：{GetServerHost()}";
        ClassIslandText.Text = $"ClassIsland IPC：{(App.Ipc.IsConnected ? "已连接" : "未连接")}；课表判定：{(App.Ipc.CanJudgeDismiss ? "可用" : "不可用")}；当前状态：{App.Ipc.StateText}";
        ChannelText.Text = $"服务器通道：{(App.Channel.IsConnected ? "已连接" : "未连接")}";
        var status = App.Player.StatusSnapshot;
        var reportError = string.IsNullOrWhiteSpace(App.Channel.LastReportError) ? "无" : "有（详情未导出）";
        ReportText.Text = $"播报：{GetPlaybackStatusLabel(status.Reason)}；队列：{status.QueueCount}；缓冲：{status.BufferSeconds} 秒；待上报：{App.Channel.PendingReportCount}；最近错误：{reportError}；最近确认：{App.Channel.LastReportAcknowledgedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "无"}";
        ToastText.Text = $"系统通知：{NativeToast.DescribeSetting()}";
    }

    private async void OnServerCheckClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ServerButton.IsEnabled = false;
        ServerResultText.Text = "正在请求 /api/health…";
        try
        {
            var raw = AppSettings.ToHttpBase(App.Settings.ServerUrl);
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var configured)
                || configured.Scheme is not ("http" or "https"))
                throw new InvalidOperationException();
            // Keep a reverse-proxy base path, but never carry userinfo, query tokens, or fragments.
            var basePath = configured.AbsolutePath.TrimEnd('/');
            var endpointPath = $"{basePath}/api/health";
            var endpoint = new UriBuilder(configured.Scheme, configured.Host, configured.Port, endpointPath).Uri;
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var watch = Stopwatch.StartNew();
            using var response = await client.GetAsync(endpoint, _lifetime.Token);
            watch.Stop();
            if (!response.IsSuccessStatusCode)
                _serverResult = $"HTTP {(int)response.StatusCode}，请求失败";
            else
            {
                using var body = await response.Content.ReadAsStreamAsync(_lifetime.Token);
                using var json = await JsonDocument.ParseAsync(body, cancellationToken: _lifetime.Token);
                if (json.RootElement.ValueKind != JsonValueKind.Object
                    || !json.RootElement.TryGetProperty("ok", out var ok)
                    || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    _serverResult = "响应格式不符";
                else if (ok.ValueKind == JsonValueKind.True)
                    _serverResult = $"服务正常，{watch.ElapsedMilliseconds} ms";
                else
                    _serverResult = "服务未报告正常";
            }
            ServerResultText.Text = $"服务器检查：{_serverResult}";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            _serverResult = "请求失败、超时或响应格式不符";
            ServerResultText.Text = $"服务器检查：{_serverResult}";
        }
        finally { ServerButton.IsEnabled = true; }
    }

    private async void OnAudioClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (App.Settings.SpeechVolumeSafe == 0)
        {
            _audioResult = "配置音量为 0%，静音";
            AudioResultText.Text = $"音频检查：{_audioResult}";
            return;
        }
        AudioButton.IsEnabled = false;
        AudioResultText.Text = $"正在按已保存的 {App.Settings.SpeechVolumeSafe}% 音量播放样音…";
        try
        {
            await DiagnosticAudio.PlayPreviewAsync(App.Settings.SpeechVolumeSafe, _lifetime.Token);
            _audioResult = "播放完成";
            AudioResultText.Text = $"音频检查：{_audioResult}";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            _audioResult = "播放失败，请检查音频输出设备";
            AudioResultText.Text = $"音频检查：{_audioResult}";
        }
        finally { AudioButton.IsEnabled = true; }
    }

    private void OnToastClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var sent = NativeToast.TryShow("Molecule 诊断测试", "如果看到这条通知，系统通知发送正常");
        _toastResult = sent ? "已提交系统通知" : $"发送失败；设置：{NativeToast.DescribeSetting()}";
        ToastResultText.Text = $"通知检查：{_toastResult}";
        RefreshLiveStatus();
    }

    private async void OnExportClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出脱敏诊断",
                SuggestedFileName = "molecule-diagnostics.json",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
            });
            if (file == null || _lifetime.IsCancellationRequested) return;

            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek)
            {
                stream.SetLength(0);
                stream.Position = 0;
            }
            var report = new DiagnosticReport(
                DateTimeOffset.Now,
                Environment.OSVersion.Platform.ToString(),
                Environment.OSVersion.Version.ToString(),
                Environment.Version.ToString(),
                Environment.Is64BitProcess ? "x64" : "x86",
                App.Settings.EdgeMode ? "HTTP polling" : "WebSocket",
                GetServerHost(),
                SanitizeConfigPath(AppSettings.CurrentFilePath),
                RedactClassId(App.Settings.Classid),
                App.Ipc.IsConnected,
                App.Ipc.CanJudgeDismiss,
                App.Ipc.StateText,
                App.Channel.IsConnected,
                BuildExportReportStatus(),
                NativeToast.DescribeSetting(),
                _serverResult,
                _audioResult,
                _toastResult);
            await JsonSerializer.SerializeAsync(stream, report, new JsonSerializerOptions { WriteIndented = true }, _lifetime.Token);
            ExportResultText.Text = "诊断文件已保存（已脱敏）";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!_lifetime.IsCancellationRequested) ExportResultText.Text = "导出失败，无法写入所选文件";
        }
    }

    private static string RedactClassId(string classId)
    {
        var compact = new string(classId.Where(char.IsLetterOrDigit).ToArray());
        return compact.Length == 0 ? "未设置" : $"…{compact[^Math.Min(6, compact.Length)..]}";
    }

    private static string SanitizeConfigPath(string path)
    {
        var userRoot = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return !string.IsNullOrWhiteSpace(userRoot)
            ? path.Replace(userRoot, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
            : Path.GetFileName(path);
    }

    private static string GetServerHost()
    {
        var raw = AppSettings.ToHttpBase(App.Settings.ServerUrl);
        return Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.Host
            : "invalid";
    }

    private static string GetPlaybackStatusLabel(string reason) => reason switch
    {
        "on_class" => "上课中",
        "waiting_confirmation" => "等待教师确认",
        "waiting_schedule" => "等待课表状态",
        "buffering" => "缓冲中",
        "near_class" => "即将上课",
        "playing" => "正在播报",
        "idle" => "待机",
        "offline" => "离线",
        _ => string.IsNullOrWhiteSpace(reason) ? "未知" : reason
    };

    private static string BuildExportReportStatus()
    {
        var status = App.Player.StatusSnapshot;
        return $"phase={status.Phase}; reason={status.Reason}; queue={status.QueueCount}; buffer_seconds={status.BufferSeconds}; pending_reports={App.Channel.PendingReportCount}; report_error={(string.IsNullOrWhiteSpace(App.Channel.LastReportError) ? "none" : "present")}; last_ack={App.Channel.LastReportAcknowledgedAt?.ToUniversalTime().ToString("O") ?? "none"}";
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.OnClosed(e);
    }

    private sealed record DiagnosticReport(
        DateTimeOffset GeneratedAt,
        string Platform,
        string PlatformVersion,
        string DotNetRuntime,
        string ProcessArchitecture,
        string ConnectionMode,
        string ServerHost,
        string ConfigFilePath,
        string ClassIdSuffix,
        bool ClassIslandConnected,
        bool ClassPlanUsable,
        string ClassIslandState,
        bool ServerChannelConnected,
        string PlaybackAndReportStatus,
        string NotificationSetting,
        string ServerHealthCheck,
        string AudioCheck,
        string NotificationCheck);
}
