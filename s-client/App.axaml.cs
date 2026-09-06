using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SClient.Services;
using SClient.Models;
using SClient.Views;
using Application = Avalonia.Application;

namespace SClient;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = null!;
    public static ServerClient Server { get; private set; } = null!;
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

            // 初始化服务
            Server = new ServerClient(Settings);
            Ipc = new ClassIslandIpc();
            Tts = new TtsService();
            Player = new PlayerStateMachine(Server, Ipc, Tts);

            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
