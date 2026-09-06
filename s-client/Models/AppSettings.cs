using System.Text.Json;

namespace SClient.Models;

/// <summary>S 端本地配置(存 %AppData%/ClassCallDisplay/settings.json)</summary>
public class AppSettings
{
    /// <summary>教室 classid(首次启动生成)</summary>
    public string Classid { get; set; } = "";

    /// <summary>服务器 WebSocket 地址(ws://host/ws)</summary>
    public string ServerUrl { get; set; } = "ws://127.0.0.1:3000/ws";

    /// <summary>目标屏幕:0=主屏,1=扩展屏,2=全部</summary>
    public int ScreenMode { get; set; } = 0;

    /// <summary>是否已完成首次配置(服务器地址仍为默认值则视为未配置)</summary>
    public bool NeedsSetup =>
        string.IsNullOrWhiteSpace(ServerUrl) ||
        ServerUrl.StartsWith("ws://127.0.0.1") ||
        ServerUrl.StartsWith("ws://localhost");

    private static string FilePath
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClassCallDisplay");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "settings.json");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch { /* 忽略损坏配置 */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 忽略写失败 */ }
    }
}
