using Avalonia;
using Avalonia.Media;

namespace Molecule.Player;

internal class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new FontManagerOptions
            {
                DefaultFamilyName = "avares://ClassCallDisplay/Assets/Fonts#Noto Sans SC",
                FontFallbacks = new[]
                {
                    new FontFallback { FontFamily = new FontFamily("avares://ClassCallDisplay/Assets/Fonts#Noto Sans SC") },
                    new FontFallback { FontFamily = new FontFamily("Microsoft YaHei UI") },
                    new FontFallback { FontFamily = new FontFamily("Microsoft YaHei") },
                    new FontFallback { FontFamily = new FontFamily("Segoe UI Emoji") }
                }
            })
            .LogToTrace();
    }
}
