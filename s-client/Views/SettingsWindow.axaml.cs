using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SClient.Utils;

namespace SClient.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        ServerUrlBox.Text = App.Settings.ServerUrl;
        ScreenModeBox.SelectedIndex = Math.Clamp(App.Settings.ScreenMode, 0, 2);
        BufferBox.IsChecked = App.Settings.BufferEnabled;
        RepeatCountBox.Value = App.Settings.RepeatCountSafe;
        RepeatIntervalBox.Value = (decimal)App.Settings.RepeatIntervalSafe;
        AutoStartBox.IsChecked = AutoStart.IsEnabled();   // 以注册表为准
        ToastSettingText.Text = NativeToast.DescribeSetting();
        ClassIdText.Text = App.Settings.Classid;
        HintText.Text = "";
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

    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard != null) await clipboard.SetTextAsync(App.Settings.Classid);
        HintText.Foreground = new SolidColorBrush(Color.Parse("#34C759"));
        HintText.Text = "已复制教室编号";
    }

    private void OnSaveClicked(object? sender, RoutedEventArgs e)
    {
        var url = ServerUrlBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(url) || !(url.StartsWith("ws://") || url.StartsWith("wss://")))
        {
            HintText.Foreground = new SolidColorBrush(Color.Parse("#FF3B30"));
            HintText.Text = "服务器地址需以 ws:// 或 wss:// 开头";
            return;
        }

        App.Settings.ServerUrl = url;
        App.Settings.ScreenMode = ScreenModeBox.SelectedIndex >= 0 ? ScreenModeBox.SelectedIndex : 0;
        App.Settings.BufferEnabled = BufferBox.IsChecked == true;
        App.Settings.AudioRepeatCount = (int)(RepeatCountBox.Value ?? 1m);
        App.Settings.AudioRepeatIntervalSec = (double)(RepeatIntervalBox.Value ?? 2m);
        App.Settings.SetupCompleted = true; // 标记已完成首次配置,后续启动不再自动弹出
        App.Settings.Save();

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