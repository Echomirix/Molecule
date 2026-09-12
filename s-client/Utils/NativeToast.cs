using System.Diagnostics;
using System.Security;
using System.Threading;
using Microsoft.Win32;
using Windows.UI.Notifications;

namespace SClient.Utils;

/// <summary>
///     Windows 原生 Toast 通知(Windows.UI.Notifications)。
///     未打包(unpackaged)应用必须提供 AUMID,否则 CreateToastNotifier 会抛异常。
///     这里在首次发送时把 AUMID 写进注册表
///     HKCU\Software\Classes\AppUserModelId\{Aumid}(DisplayName + IconUri),
///     通知中显示的应用名与图标即为本程序。
///
///     关于"既不被折叠、又像普通通知一样几秒后消失":
///     - 能穿透专注助手(勿扰)、不被折叠的只有 alarm / reminder / incomingcall 等"需要
///       用户处理"的场景,而它们按设计会一直停留 —— 系统层面没有两者兼得的类型
///     - 因此这里用 scenario="reminder" 保证每次都弹出,再在 HideAfterSeconds 后主动
///       收起横幅并清掉通知中心残留,行为即等价于"响一声 + 几秒后消失"的普通通知
///     - Tag 每次唯一:相同 Tag 的新通知只会替换旧通知(静默更新、不弹横幅)
///     任一步骤失败都返回 false,由调用方决定是否降级。
/// </summary>
public static class NativeToast
{
    private const string Aumid = "SClient.ClassCallDisplay";
    private const string DisplayName = "教室呼叫显示端";

    /// <summary>固定分组便于归类;Tag 每次唯一(见 TryShow)</summary>
    private const string Group = "ClassCall";

    /// <summary>
    /// 横幅保留时长(秒)。系统普通通知约 5-7 秒,这里放宽到 20 秒:
    /// S 端播报时是全屏 + Topmost 窗口,横幅可能被压在下面,
    /// 等屏幕释放后仍能看到;不被遮挡时 20 秒也不算久留。
    /// </summary>
    private const int HideAfterSeconds = 20;

    private static bool _registered;
    private static bool _unavailable;
    private static int _seq;

    /// <summary>发送一条原生通知;失败返回 false</summary>
    public static bool TryShow(string title, string body)
    {
        if (_unavailable) return false;
        // Toast 需要 Windows 10 1703(15063)及以上
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return false;

        try
        {
            EnsureRegistered();

            var notifier = ToastNotificationManager.CreateToastNotifier(Aumid);
            // 系统或用户关闭了本应用的通知:直接判定失败,
            // 让调用方保留全屏画面(而不是收起后什么都看不到)
            if (notifier.Setting != NotificationSetting.Enabled) return false;

            // 唯一 Tag(长度需 ≤16):同 Tag 只会替换旧通知、不弹横幅
            var tag = $"call{Interlocked.Increment(ref _seq) % 100000}";
            var toast = new ToastNotification(BuildContent(title, body))
            {
                Tag = tag,
                Group = Group,
                SuppressPopup = false,
                // 兜底:万一 Hide 未生效,提醒也不会长期留在通知中心
                ExpirationTime = DateTimeOffset.Now.AddMinutes(1),
            };

            notifier.Show(toast);
            ScheduleHide(notifier, toast, tag);
            return true;
        }
        catch (Exception ex)
        {
            // 常见原因:系统/组策略关闭了通知、AUMID 注册未生效
            Debug.WriteLine($"[toast] 原生通知发送失败,后续降级: {ex.Message}");
            _unavailable = true;
            return false;
        }
    }

    /// <summary>
    /// 构造 toast XML。
    ///
    /// 模板必须用 ToastGeneric:ToastText01/02 是 Windows 8 时代的旧模板,
    /// 在 scenario="reminder" 的"提醒"渲染路径下取不到 <text> 文本,
    /// 通知会退化成系统占位文案(中文显示为"新通知",英文为 "New notification")。
    /// ToastGeneric 是 Windows 10/11 的现行模板,<text> 按出现顺序即为标题、正文。
    ///
    /// scenario="reminder":不折叠、可穿透专注助手;声音显式指定为普通通知音(只响一次),
    /// 因为 reminder 默认音更长更响。停留问题由 ScheduleHide 的定时收起解决。
    /// 注意:ToastNotification.Scenario 属性及其 ToastScenario 枚举在 CsWinRT 投影中不可用,
    /// 只能通过 XML 属性设置。
    /// </summary>
    private static Windows.Data.Xml.Dom.XmlDocument BuildContent(string title, string body)
    {
        // <audio> 在 Windows 10/11 schema 中只支持 src / loop / silent,
        // 这里只给 src(旧写法里的 sound="Default" 是遗留属性,已移除)
        var xml = "<toast scenario=\"reminder\">"
                  + "<visual><binding template=\"ToastGeneric\">"
                  + $"<text>{SecurityElement.Escape(title)}</text>"
                  + $"<text>{SecurityElement.Escape(body)}</text>"
                  + "</binding></visual>"
                  + "<audio src=\"ms-winsoundevent:Notification.Default\"/>"
                  + "</toast>";

        var doc = new Windows.Data.Xml.Dom.XmlDocument();
        doc.LoadXml(xml);
        return doc;
    }

    /// <summary>
    /// 延时收起提醒:先关掉屏幕上的横幅,再清掉通知中心里的残留,
    /// 使其表现与普通通知的"几秒后自动消失"一致。
    /// </summary>
    private static void ScheduleHide(ToastNotifier notifier, ToastNotification toast, string tag)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(HideAfterSeconds));

            // Hide 只对 alarm/reminder 这类仍在屏幕上的通知有意义
            try
            {
                notifier.Hide(toast);
            }
            catch
            {
                /* 已经不在屏幕上 */
            }

            try
            {
                ToastNotificationManager.History.Remove(tag, Group, Aumid);
            }
            catch
            {
                /* 已经不在通知中心 */
            }
        });
    }

    /// <summary>
    /// 通知是否可用(只检查,不发送)。
    /// 系统或策略关闭通知时返回 false,调用方应据此放弃"收起画面"等动作 ——
    /// 这种状态下通知永远不会出现,收起画面等于什么都看不到。
    /// </summary>
    public static bool IsAvailable() => GetSetting() == NotificationSetting.Enabled;

    /// <summary>当前系统通知设置状态(供设置窗口展示,便于现场判断通知被谁关掉了)</summary>
    public static string DescribeSetting()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return "系统版本过低(需 Win10 1703+)";

        var setting = GetSetting();
        return setting switch
        {
            NotificationSetting.Enabled => "已启用",
            NotificationSetting.DisabledForApplication => "已关闭(应用级)",
            NotificationSetting.DisabledForUser => "已关闭(用户级)",
            NotificationSetting.DisabledByGroupPolicy => "已关闭(组策略)",
            NotificationSetting.DisabledByManifest => "已关闭(清单)",
            null => "不可用",
            _ => setting.ToString()!,
        };
    }

    /// <summary>读取系统通知设置;平台不支持或异常时返回 null</summary>
    private static NotificationSetting? GetSetting()
    {
        if (_unavailable) return null;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return null;

        try
        {
            EnsureRegistered();
            return ToastNotificationManager.CreateToastNotifier(Aumid).Setting;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>注册 AUMID(幂等,只做一次)</summary>
    private static void EnsureRegistered()
    {
        if (_registered) return;

        using var key = Registry.CurrentUser.CreateSubKey($@"SOFTWARE\Classes\AppUserModelId\{Aumid}");
        key?.SetValue("DisplayName", DisplayName);
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) key?.SetValue("IconUri", exe);
        _registered = true;
    }
}
