using System.Text.Json;
using System.Text.Json.Serialization;

namespace SClient.Models;

/// <summary>S 端本地配置(存 %AppData%/ClassCallDisplay/settings.json)</summary>
public class AppSettings
{
    /// <summary>教室 classid(首次启动生成)</summary>
    public string Classid { get; set; } = "";

    /// <summary>服务器 WebSocket 地址(ws://host/ws)</summary>
    public string ServerUrl { get; set; } = "ws://127.0.0.1:3000/ws";

    /// <summary>目标屏幕:0=主屏,1=扩展屏,2=全部</summary>
    public int ScreenMode { get; set; }

    /// <summary>是否启用"确认下课"后的缓冲期(默认关闭:确认/下课即直接播放)</summary>
    public bool BufferEnabled { get; set; }

    /// <summary>磁吸挂件垂直位置(屏幕设备像素;-1 表示未自定义,自动垂直居中)</summary>
    public int PanelY { get; set; } = -1;

    /// <summary>同一条播报的语音重复播放次数(1 = 只播一遍)</summary>
    public int AudioRepeatCount { get; set; } = 1;

    /// <summary>重复播放之间的静默间隔秒数(仅重复次数 &gt; 1 时生效)</summary>
    public double AudioRepeatIntervalSec { get; set; } = 2;

    /// <summary>钳制后的重复次数(1-10):防止手改 settings.json 写入非法值</summary>
    [JsonIgnore]
    public int RepeatCountSafe => Math.Clamp(AudioRepeatCount, 1, 10);

    /// <summary>钳制后的间隔秒数(0-60)</summary>
    [JsonIgnore]
    public double RepeatIntervalSafe => Math.Clamp(AudioRepeatIntervalSec, 0, 60);

    /// <summary>
    ///     是否使用边缘服务(轮询模式)。
    ///     true:走 HTTP 轮询 —— 用于 Cloudflare Workers 等 Serverless 部署,
    ///           那里是请求级执行环境,无法维持 WebSocket 长连接;
    ///     false:走 WebSocket 长连接(常驻服务器),消息即时到达。
    /// </summary>
    public bool EdgeMode { get; set; }

    /// <summary>
    ///     轮询间隔(秒)。呼叫到达与撤销生效的延迟最长等于该值。
    ///     默认 30 秒;过短会显著增加请求量,过长会让教师端觉得"没反应"。
    /// </summary>
    public int PollIntervalSeconds { get; set; } = 30;

    /// <summary>钳制后的轮询间隔(3-300 秒)</summary>
    [JsonIgnore]
    public int PollIntervalSafe => Math.Clamp(PollIntervalSeconds, 3, 300);

    /// <summary>
    ///     边缘模式使用的 HTTP 基地址,由 <see cref="ServerUrl" /> 推导。
    ///     这样在设置里切换开关时,不需要让用户把地址重填一遍。
    /// </summary>
    [JsonIgnore]
    public string EdgeBaseUrl => ToHttpBase(ServerUrl);

    /// <summary>WebSocket 地址 → 等价的 HTTP 基地址(https 对应 wss;去掉 WebSocket 专属的 /ws 路径)</summary>
    public static string ToHttpBase(string url)
    {
        var u = (url ?? "").Trim();
        if (u.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) u = "https://" + u[6..];
        else if (u.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) u = "http://" + u[5..];
        if (u.EndsWith("/ws", StringComparison.OrdinalIgnoreCase)) u = u[..^3];
        return u.TrimEnd('/');
    }

    /// <summary>HTTP 基地址 → 等价的 WebSocket 地址(反向推导,切换开关时回填输入框)</summary>
    public static string ToWsUrl(string url)
    {
        var u = (url ?? "").Trim();
        if (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) u = "wss://" + u[8..];
        else if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) u = "ws://" + u[7..];
        if (!u.EndsWith("/ws", StringComparison.OrdinalIgnoreCase)) u = u.TrimEnd('/') + "/ws";
        return u;
    }

    /// <summary>是否已完成首次配置(在设置窗口点过一次“保存”后置为 true)</summary>
    public bool SetupCompleted { get; set; }

    /// <summary>是否需要弹出首次配置引导:仅首次启动(保存过之后不再自动弹出)</summary>
    public bool NeedsSetup => !SetupCompleted;

    private static string FilePath
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ClassCallDisplay");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "settings.json");
        }
    }

    /// <summary>是否为非本机的服务器地址</summary>
    private static bool IsRemoteUrl(string url)
    {
        return !string.IsNullOrWhiteSpace(url)
               && !url.StartsWith("ws://127.0.0.1")
               && !url.StartsWith("ws://localhost");
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                // 兼容旧配置:已经填过非默认服务器地址的,视为完成过首次配置,不再重复弹窗
                if (!s.SetupCompleted && IsRemoteUrl(s.ServerUrl)) s.SetupCompleted = true;
                return s;
            }
        }
        catch
        {
            /* 忽略损坏配置 */
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            /* 忽略写失败 */
        }
    }
}