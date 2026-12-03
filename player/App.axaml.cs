using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Molecule.Player.Models;
using Molecule.Player.Services;
using Molecule.Player.Views;
using Application = Avalonia.Application;

namespace Molecule.Player;

public class App : Application
{
    public static AppSettings Settings { get; private set; } = null!;
    public static PlayerChannel Channel { get; private set; } = null!;
    public static ClassIslandIpc Ipc { get; private set; } = null!;
    public static TtsService Tts { get; private set; } = null!;
    public static PlayerStateMachine Player { get; private set; } = null!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 加载/生成配置
            Settings = AppSettings.Load();
            if (string.IsNullOrEmpty(Settings.Classid))
            {
                Settings.Classid = Guid.NewGuid().ToString();
                Settings.Save();
            }

            // 初始化服务。
            // 通道由设置决定:常驻服务器走 WebSocket,边缘 / Serverless 部署走 HTTP 轮询;
            // 切换开关时由 PlayerChannel.Rebuild() 内部换实现,上层订阅关系不变。
            Channel = new PlayerChannel(Settings);
            Ipc = new ClassIslandIpc();
            Tts = new TtsService();
            Player = new PlayerStateMachine(Channel, Ipc, Tts, Settings);

            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
