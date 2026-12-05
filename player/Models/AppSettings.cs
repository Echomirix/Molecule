using System.Text.Json;
using System.Text.Json.Serialization;

namespace Molecule.Player.Models;

/// <summary>教室播报端本地配置，优先保存在程序目录，不可写时回退到 AppData。</summary>
public class AppSettings
{
    public const int MaxSpeechVolume = 500;

    /// <summary>教室 classid(首次启动生成)</summary>
    public string Classid { get; set; } = "";

    /// <summary>服务器 WebSocket 地址(ws://host/ws)</summary>
    public string ServerUrl { get; set; } = "ws://127.0.0.1:3000/ws";

    /// <summary>目标屏幕:0=主屏,1=扩展屏,2=全部</summary>
    public int ScreenMode { get; set; }

    /// <summary>是否需要老师确认下课。关闭后由 ClassIsland 课表触发。</summary>
    public bool RequireDismissConfirmation { get; set; } = true;

    /// <summary>下课后是否启用缓冲期，默认关闭。</summary>
    public bool BufferEnabled { get; set; }

    public int BufferSeconds { get; set; } = 30;
    public int StopBeforeClassMinutes { get; set; } = 3;
    public int SpeechVolume { get; set; } = 100;

    /// <summary>正式播报期间临时拉满系统与应用音量，并使用最大语音增益。</summary>
    public bool MaximizeVolumeDuringPlayback { get; set; } = true;

    [JsonIgnore]
    public int PlaybackVolume => MaximizeVolumeDuringPlayback ? MaxSpeechVolume : SpeechVolumeSafe;

    [JsonIgnore]
    public int BufferSecondsSafe => Math.Clamp(BufferSeconds, 0, 3600);

    [JsonIgnore]
    public int StopBeforeClassMinutesSafe => Math.Clamp(StopBeforeClassMinutes, 0, 120);

    [JsonIgnore]
    public int SpeechVolumeSafe => Math.Clamp(SpeechVolume, 0, MaxSpeechVolume);

    /// <summary>折叠挂件顶部的屏幕设备像素 Y；-1 表示未自定义，自动垂直居中。</summary>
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

    /// <summary>钳制后的轮询间隔(2-3600 秒)</summary>
    [JsonIgnore]
    public int PollIntervalSafe => Math.Clamp(PollIntervalSeconds, 2, 3600);

    /// <summary>
    ///     仅课间轮询:检测到 ClassIsland 已经下课才开始拉取,上课期间只做低频保活。
    ///
    ///     依据是播报本身只在课间/放学发生 —— 上课时拉取毫无意义,却占了绝大多数请求量。
    ///     注意"下课"由本机 IPC 事件立刻感知,不依赖轮询,所以恢复是即时的。
    ///     未连接 ClassIsland(纯手动模式)时必须保持正常轮询,否则永远收不到呼叫。
    /// </summary>
    public bool PollOnlyWhenBreaking { get; set; }

    /// <summary>
    ///     上课(待机)期间的保活间隔(秒)。**0 = 完全不发请求**(默认)。
    ///
    ///     HTTP 轮询没有"连接"需要维持,保活的唯一作用是让服务端的 last_seen_at 不过期,
    ///     进而影响两处显示:教师端发呼叫时的"教室是否在线"提示、管理后台的在线圆点与统计。
    ///     与播报无关 —— 上课期间的呼叫本来就会入队、下课照常播。
    ///     所以不在意这个显示时,设为 0 最省:上课期间一个请求都不发。
    /// </summary>
    public int IdlePollIntervalSeconds { get; set; }

    /// <summary>钳制后的待机间隔:0 = 不保活;否则 30-3600 秒</summary>
    [JsonIgnore]
    public int IdlePollIntervalSafe
        => IdlePollIntervalSeconds <= 0 ? 0 : Math.Clamp(IdlePollIntervalSeconds, 30, 3600);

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

    /// <summary>旧版本使用的配置路径(升级时用于迁移,之后不再写入)</summary>
    private static string LegacyFilePath
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ClassCallDisplay");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "settings.json");
        }
    }

    private static string? _resolvedPath;

    /// <summary>
    ///     配置文件路径:优先放在**程序所在目录**(便携、现场可直接改),
    ///     该目录不可写时(例如装在 Program Files)回退到 %AppData%\ClassCallDisplay。
    ///     结果缓存 —— 进程生命周期内不会变,不必每次读写都探测磁盘权限。
    /// </summary>
    private static string FilePath => _resolvedPath ??= ResolveFilePath();

    private static string ResolveFilePath()
    {
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
        if (!string.IsNullOrEmpty(exeDir))
        {
            var local = Path.Combine(exeDir, "settings.json");
            if (CanWriteTo(exeDir)) return local;
        }

        return LegacyFilePath;
    }

    /// <summary>用"建一个临时文件再删掉"来判断目录是否可写(比检查 ACL 更可靠)</summary>
    private static bool CanWriteTo(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".write-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>配置是否存放在程序目录(供设置窗口提示实际路径)</summary>
    public static string CurrentFilePath => FilePath;

    /// <summary>是否为非本机的服务器地址</summary>
    private static bool IsRemoteUrl(string url)
    {
        return !string.IsNullOrWhiteSpace(url)
               && !url.StartsWith("ws://127.0.0.1")
               && !url.StartsWith("ws://localhost");
    }

    public static AppSettings Load()
    {
        var path = FilePath;
        MigrateLegacyIfNeeded(path);

        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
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

    /// <summary>
    ///     配置位置从 %AppData% 改到程序目录后,首次运行时把旧配置复制过来,
    ///     避免升级后看起来"配置丢了"。旧文件保留不删,出问题还能回退。
    /// </summary>
    private static void MigrateLegacyIfNeeded(string path)
    {
        try
        {
            var legacy = LegacyFilePath;
            if (path == legacy || File.Exists(path) || !File.Exists(legacy)) return;
            File.Copy(legacy, path);
        }
        catch
        {
            /* 迁移失败不致命:继续用默认配置,用户重填即可 */
        }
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
