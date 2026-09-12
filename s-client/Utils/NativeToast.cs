using System.Diagnostics;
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
///     两条关键设置(解决"有过历史通知后,新通知只进通知中心、不弹横幅提醒"):
///     - Scenario = Reminder:按"提醒"呈现 —— 不自动消失,并可穿透专注助手(勿扰),
///       不会被折叠进通知中心
///     - Tag 每次唯一:相同 Tag 的新通知会替换旧通知(只更新、不弹横幅),
///       只有唯一 Tag 才能做到每次呼叫都重新提醒
///     任一步骤失败都返回 false,由调用方决定是否降级。
/// </summary>
public static class NativeToast
{
    private const string Aumid = "SClient.ClassCallDisplay";
    private const string DisplayName = "教室呼叫显示端";

    /// <summary>固定分组便于在通知中心归类;Tag 则每次唯一(见 TryShow)</summary>
    private const string Group = "ClassCall";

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

            var content = ToastNotificationManager.GetTemplateContent(ToastTemplateType.ToastText02);
            var texts = content.GetElementsByTagName("text");
            texts[0]?.AppendChild(content.CreateTextNode(title));
            texts[1]?.AppendChild(content.CreateTextNode(body));

            // 提醒场景:停留显示,且专注助手(勿扰)下依然提醒,不会被折叠进通知中心。
            // 注意:ToastNotification.Scenario 属性及其 ToastScenario 枚举在 CsWinRT 投影中
            // 不可用,所以直接写 toast 根节点的 XML 属性(等价效果)。
            if (content.SelectSingleNode("/toast") is Windows.Data.Xml.Dom.XmlElement root)
            {
                root.SetAttribute("scenario", "reminder");
            }

            var toast = new ToastNotification(content)
            {
                // 唯一 Tag(长度需 ≤16):同 Tag 只会替换旧通知、不弹横幅
                Tag = $"call{Interlocked.Increment(ref _seq) % 100000}",
                Group = Group,
                SuppressPopup = false,
                // 提醒类通知不会自动消失,给个过期时间避免通知中心长期堆积
                ExpirationTime = DateTimeOffset.Now.AddMinutes(5),
            };
            notifier.Show(toast);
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
