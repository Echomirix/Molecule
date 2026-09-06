using System;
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
        ClassIdText.Text = App.Settings.Classid;
        HintText.Text = "";
    }

    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null)
        {
            await clipboard.SetTextAsync(App.Settings.Classid);
        }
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
        App.Settings.Save();

        HintText.Foreground = new SolidColorBrush(Color.Parse("#34C759"));
        HintText.Text = "已保存。服务器地址将在下次启动时生效";
    }
}
