using System.Diagnostics;
using Windows.UI.Notifications;
using Microsoft.Win32;

namespace SClient.Utils;

/// <summary>
///     Windows 原生 Toast 通知(Windows.UI.Notifications)。
///     未打包(unpackaged)应用必须提供 AUMID,否则 CreateToastNotifier 会抛异常。
///     这里在首次发送时把 AUMID 写进注册表
///     HKCU\Software\Classes\AppUserModelId\{Aumid}(DisplayName + IconUri),
///     通知中显示的应用名与图标即为本程序。
///     任一步骤失败都返回 false,由调用方降级到应用内浮窗。
/// </summary>
public static class NativeToast
{
    private const string Aumid = "SClient.ClassCallDisplay";
    private const string DisplayName = "教室呼叫显示端";

    private static bool _registered;
    private static bool _unavailable;

    /// <summary>发送一条原生通知;失败返回 false</summary>
    public static bool TryShow(string title, string body)
    {
        if (_unavailable) return false;
        // Toast 需要 Windows 10 1703(15063)及以上
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return false;

        try
        {
            EnsureRegistered();

            var content = ToastNotificationManager.GetTemplateContent(ToastTemplateType.ToastText02);
            var texts = content.GetElementsByTagName("text");
            texts[0]?.AppendChild(content.CreateTextNode(title));
            texts[1]?.AppendChild(content.CreateTextNode(body));

            ToastNotificationManager.CreateToastNotifier(Aumid).Show(new ToastNotification(content));
            return true;
        }
        catch (Exception ex)
        {
            // 常见原因:系统/组策略关闭了通知、AUMID 注册未生效
            Debug.WriteLine($"[toast] 原生通知发送失败,后续降级到浮窗: {ex.Message}");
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