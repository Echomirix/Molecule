using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Molecule.Player.Models;
using Molecule.Player.Services;
using Molecule.Player.Utils;

namespace Molecule.Player.Views;

public partial class SettingsWindow : Window
{
    private CancellationTokenSource? _speechPreviewCts;

    public event Action? SettingsSaved;

    public SettingsWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        FitToScreen();
        ServerUrlBox.Text = App.Settings.ServerUrl;
        EdgeModeBox.IsChecked = App.Settings.EdgeMode;
        PollIntervalBox.Value = App.Settings.PollIntervalSafe;
        PollOnlyBreakingBox.IsChecked = App.Settings.PollOnlyWhenBreaking;
        IdlePollBox.Value = App.Settings.IdlePollIntervalSafe;
        ConfigPathText.Text = AppSettings.CurrentFilePath;

        // 先按已保存的模式刷新一次,再挂事件 —— 避免初始化赋值时重复触发
        UpdateEdgeModeUi();
        EdgeModeBox.IsCheckedChanged += (_, _) => UpdateEdgeModeUi();
        ScreenModeBox.SelectedIndex = Math.Clamp(App.Settings.ScreenMode, 0, 2);
        RequireDismissBox.IsChecked = App.Settings.RequireDismissConfirmation;
        BufferBox.IsChecked = App.Settings.BufferEnabled;
        BufferSecondsBox.Value = App.Settings.BufferSecondsSafe;
        StopBeforeClassBox.Value = App.Settings.StopBeforeClassMinutesSafe;
        SpeechVolumeBox.Value = App.Settings.SpeechVolumeSafe;
        MaxVolumeBox.IsChecked = App.Settings.MaximizeVolumeDuringPlayback;
        SpeechVolumeBox.IsEnabled = MaxVolumeBox.IsChecked != true;
        MaxVolumeBox.IsCheckedChanged += (_, _) => SpeechVolumeBox.IsEnabled = MaxVolumeBox.IsChecked != true;
        RepeatCountBox.Value = App.Settings.RepeatCountSafe;
        RepeatIntervalBox.Value = (decimal)App.Settings.RepeatIntervalSafe;
        AutoStartBox.IsChecked = AutoStart.IsEnabled();   // 以注册表为准
        ToastSettingText.Text = NativeToast.DescribeSetting();
        ClassIdText.Text = App.Settings.Classid;
        HintText.Text = "";
    }

    private void FitToScreen()
    {
        var screen = Screens.Primary;
        if (screen == null) return;
        var availableWidth = Math.Max(1, screen.WorkingArea.Width / screen.Scaling - 32);
        var availableHeight = Math.Max(1, screen.WorkingArea.Height / screen.Scaling - 32);
        MinWidth = Math.Min(520, availableWidth);
        MinHeight = Math.Min(540, availableHeight);
        Width = Math.Min(620, availableWidth);
        Height = Math.Min(760, availableHeight);
    }

    /// <summary>发送一条测试通知:用于现场确认系统是否放行本应用的通知横幅</summary>
    private void OnTestToastClicked(object? sender, RoutedEventArgs e)
    {
        var ok = NativeToast.TryShow("测试通知", "看到这条横幅说明系统通知正常");
        HintText.Foreground = new SolidColorBrush(Color.Parse(ok ? "#34C759" : "#FF3B30"));
        HintText.Text = ok
            ? "已发送测试通知,请查看屏幕右下角"
            : "发送失败:请在「设置 → 系统 → 通知」中允许本应用通知";
        ToastSettingText.Text = NativeToast.DescribeSetting();
    }

    private async void OnTestSpeechClicked(object? sender, RoutedEventArgs e)
    {
        if (_speechPreviewCts != null) return;

        var volume = MaxVolumeBox.IsChecked == true ? AppSettings.MaxSpeechVolume : ReadSpeechVolume();
        SpeechPreviewStatus.IsVisible = true;
        if (volume == 0)
        {
            SpeechPreviewStatus.Text = "当前试听音量为 0%，处于静音。";
            return;
        }

        using var cts = new CancellationTokenSource();
        _speechPreviewCts = cts;
        TestSpeechButton.IsEnabled = false;
        SpeechPreviewStatus.Text = $"正在以 {volume}% 音量试听…";

        try
        {
            await DiagnosticAudio.PlayPreviewAsync(volume, cts.Token);
            SpeechPreviewStatus.Text = $"已按 {volume}% 音量试听。";
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            SpeechPreviewStatus.Text = "试听失败，请检查音频输出设备。";
        }
        finally
        {
            _speechPreviewCts = null;
            TestSpeechButton.IsEnabled = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _speechPreviewCts?.Cancel();
        base.OnClosed(e);
    }

    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard != null) await clipboard.SetTextAsync(App.Settings.Classid);
        HintText.Foreground = new SolidColorBrush(Color.Parse("#34C759"));
        HintText.Text = "已复制教室编号";
    }

    private void OnDiagnosticsClicked(object? sender, RoutedEventArgs e)
        => new DiagnosticsWindow().Show(this);

    /// <summary>弹出「绑定教师」二维码窗口(二维码内容即本教室编号)</summary>
    private void OnShowBindCodeClicked(object? sender, RoutedEventArgs e)
    {
        var classid = App.Settings.Classid;
        if (string.IsNullOrWhiteSpace(classid) || classid == "------")
        {
            HintText.Foreground = new SolidColorBrush(Color.Parse("#FF3B30"));
            HintText.Text = "尚未获取到教室编号,请先确认服务器地址并保存";
            return;
        }

        new BindCodeWindow(classid).Show(this);
    }

    /// <summary>
    ///     点击非输入区域时主动清除焦点。
    ///     Avalonia 与浏览器 / Windows 原生不同:点击不可聚焦的元素(TextBlock、面板、空白处)
    ///     不会转移键盘焦点,于是 NumericUpDown 会一直停在编辑态 —— 表现就是"点其他地方不失焦",
    ///     而它内部的文本也始终没有提交(点保存时读到的还是旧值)。
    /// </summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsInputElement(e.Source as Visual)) FocusManager?.ClearFocus();
    }

    /// <summary>
    ///     按当前模式刷新界面:
    ///     - 地址的占位提示与说明文字:轮询用 HTTP 地址,长连接用 ws 地址;
    ///     - 已填的地址自动转成对应格式,免得用户为了换个模式还要手改;
    ///     - 轮询间隔 / 仅课间 / 保活间隔只在边缘模式下有意义,未勾选时整块隐藏。
    /// </summary>
    private void UpdateEdgeModeUi()
    {
        var edge = EdgeModeBox.IsChecked == true;

        ServerUrlBox.Watermark = edge ? "https://your-worker.example.workers.dev" : "ws://你的服务器:3000/ws";
        ServerUrlHintText.Text = edge
            ? "边缘服务的 HTTP 基地址(Cloudflare Workers 等域名),不要带 /ws 路径"
            : "WebSocket 地址,例如 wss://your-domain.com/ws(HTTPS 时用 wss://)";

        var current = ServerUrlBox.Text?.Trim();
        if (!string.IsNullOrEmpty(current))
            ServerUrlBox.Text = edge ? AppSettings.ToHttpBase(current) : AppSettings.ToWsUrl(current);

        EdgeOptionsPanel.IsVisible = edge;
    }

    /// <summary>沿可视树判断点击源是否属于输入类控件;它们自己会获取焦点,无需干预</summary>
    private static bool IsInputElement(Visual? source)
    {
        for (var v = source; v != null; v = v.GetVisualParent())
        {
            if (v is TextBox or NumericUpDown or ComboBox or ToggleSwitch or Button) return true;
            if (v is Window) break;
        }

        return false;
    }

    /// <summary>
    ///     读取数字输入框的当前值。
    ///     NumericUpDown 只在失焦时才把输入文本提交成 Value(见其 OnLostFocus 里的 CommitInput),
    ///     而 Avalonia 点击不可聚焦元素又不会转移焦点 —— 因此直接读 Value 有拿到旧值的风险。
    ///     Text 是随输入实时同步的,这里以它为准,解析失败才回退到 Value。
    /// </summary>
    private static decimal? ReadNumber(NumericUpDown box)
    {
        var text = box.Text?.Trim();
        if (!string.IsNullOrEmpty(text) && decimal.TryParse(text, out var parsed)) return parsed;
        return box.Value;
    }

    private int ReadSpeechVolume()
        => (int)Math.Clamp(ReadNumber(SpeechVolumeBox) ?? App.Settings.SpeechVolumeSafe, 0m,
            AppSettings.MaxSpeechVolume);

    private void OnSaveClicked(object? sender, RoutedEventArgs e)
    {
        // 必须在结束编辑之前取数:失焦会把无法解析的文本回退成旧值。
        var repeatCount = ReadNumber(RepeatCountBox);
        var repeatInterval = ReadNumber(RepeatIntervalBox);
        var bufferSeconds = ReadNumber(BufferSecondsBox);
        var stopBeforeClass = ReadNumber(StopBeforeClassBox);
        var speechVolume = ReadSpeechVolume();
        var pollInterval = ReadNumber(PollIntervalBox);
        var idlePollInterval = ReadNumber(IdlePollBox);

        // 结束编辑态:合法值会提交到 Value,非法值回退显示
        FocusManager?.ClearFocus();

        var edgeMode = EdgeModeBox.IsChecked == true;
        var rawUrl = ServerUrlBox.Text?.Trim() ?? "";

        // 地址格式随模式而定:轮询用 http(s),长连接用 ws(s)。
        // 切换开关时地址往往还是旧格式,这里按模式统一规范化并回填,
        // 免得用户为了换个模式还要重填一遍地址。
        if (string.IsNullOrEmpty(rawUrl)
            || !(rawUrl.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)
                 || rawUrl.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)
                 || rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                 || rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            HintText.Foreground = new SolidColorBrush(Color.Parse("#FF3B30"));
            HintText.Text = "地址需以 ws:// wss:// http:// 或 https:// 开头";
            return;
        }

        var url = edgeMode ? AppSettings.ToHttpBase(rawUrl) : AppSettings.ToWsUrl(rawUrl);
        ServerUrlBox.Text = url; // 回填规范化结果,让用户看到实际使用的地址

        // 地址与模式都是"建立连接时"读取的:任一变化都必须重建通道,
        // 否则旧连接会一直指向旧地址 / 旧协议,要等它自己断开(最长 30 秒退避)才换。
        var connectionChanged = edgeMode != App.Settings.EdgeMode
                                || !string.Equals(App.Settings.ServerUrl, url, StringComparison.Ordinal);

        App.Settings.ServerUrl = url;
        App.Settings.EdgeMode = edgeMode;
        App.Settings.PollIntervalSeconds = (int)(pollInterval ?? 30m);
        // 这两项由状态机每次判定时读取,保存即生效,无需重建通道
        App.Settings.PollOnlyWhenBreaking = PollOnlyBreakingBox.IsChecked == true;
        App.Settings.IdlePollIntervalSeconds = (int)(idlePollInterval ?? 0m);
        App.Settings.ScreenMode = ScreenModeBox.SelectedIndex >= 0 ? ScreenModeBox.SelectedIndex : 0;
        var confirmationChanged = App.Settings.RequireDismissConfirmation != (RequireDismissBox.IsChecked == true);
        App.Settings.RequireDismissConfirmation = RequireDismissBox.IsChecked == true;
        App.Settings.BufferEnabled = BufferBox.IsChecked == true;
        App.Settings.BufferSeconds = (int)Math.Clamp(bufferSeconds ?? 30m, 0m, 3600m);
        App.Settings.StopBeforeClassMinutes = (int)Math.Clamp(stopBeforeClass ?? 3m, 0m, 120m);
        App.Settings.SpeechVolume = speechVolume;
        App.Settings.MaximizeVolumeDuringPlayback = MaxVolumeBox.IsChecked == true;
        App.Settings.AudioRepeatCount = (int)(repeatCount ?? 1m);
        App.Settings.AudioRepeatIntervalSec = (double)(repeatInterval ?? 2m);
        App.Settings.SetupCompleted = true; // 标记已完成首次配置,后续启动不再自动弹出
        App.Settings.Save();

        if (connectionChanged) App.Channel.Rebuild();
        App.Player.ApplySettings(confirmationChanged);
        SettingsSaved?.Invoke();

        // 开机自启动:写当前用户注册表 Run 项
        if (!AutoStart.SetEnabled(AutoStartBox.IsChecked == true))
        {
            HintText.Foreground = new SolidColorBrush(Color.Parse("#FF3B30"));
            HintText.Text = "其他设置已保存,但开机自启动写入注册表失败(可能被安全策略或安全软件拦截)";
            return; // 保留窗口,让用户看到提示
        }

        Close(); // 保存后自动关闭
    }
}
