using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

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
        ClassIdText.Text = App.Settings.Classid;
        HintText.Text = "";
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
        App.Settings.SetupCompleted = true; // 标记已完成首次配置,后续启动不再自动弹出
        App.Settings.Save();

        Close(); // 保存后自动关闭
    }
}