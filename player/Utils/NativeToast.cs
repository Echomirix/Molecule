using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using Microsoft.Win32;
using Windows.UI.Notifications;

namespace Molecule.Player.Utils;

/// <summary>
///     Windows 原生 Toast 通知(Windows.UI.Notifications)。
///     未打包(unpackaged)应用必须提供 AUMID,否则 CreateToastNotifier 会抛异常。
///     这里在首次发送时把 AUMID 写进注册表
///     HKCU\Software\Classes\AppUserModelId\{Aumid}(DisplayName + IconUri),
///     并创建带相同 AUMID 的开始菜单快捷方式（Win10 桌面 Toast 的必要条件）。
///     通知中显示的应用名与图标即为本程序。
///
///     当前通知没有动作按钮，因此系统会把 reminder 场景按普通通知处理。
///     横幅能否出现仍取决于系统通知设置和专注助手；定时清理通知中心残留。
///     - Tag 每次唯一:相同 Tag 的新通知只会替换旧通知(静默更新、不弹横幅)
///     任一步骤失败都返回 false,由调用方决定是否降级。
/// </summary>
public static class NativeToast
{
    // 沿用已注册的 Windows 通知标识，升级后继续使用原有通知设置。
    private const string Aumid = "SClient.ClassCallDisplay";
    private const string DisplayName = "教室呼叫显示端";

    /// <summary>固定分组便于归类;Tag 每次唯一(见 TryShow)</summary>
    private const string Group = "ClassCall";

    /// <summary>
    /// 横幅保留时长(秒)。系统普通通知约 5-7 秒,这里放宽到 20 秒:
    /// 教室播报端播报时是全屏 + Topmost 窗口,横幅可能被压在下面,
    /// 等屏幕释放后仍能看到;不被遮挡时 20 秒也不算久留。
    /// </summary>
    private const int HideAfterSeconds = 20;

    private static bool _registered;
    private static int _seq;

    /// <summary>发送一条原生通知;失败返回 false</summary>
    public static bool TryShow(string title, string body)
    {
        // Toast 需要 Windows 10 1703(15063)及以上
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return false;

        try
        {
            EnsureRegistered();

            var notifier = ToastNotificationManager.CreateToastNotifier(Aumid);
            // 系统或用户关闭了本应用的通知:直接判定失败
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
            // 临时故障允许下次发送时重试
            Debug.WriteLine($"[toast] 原生通知发送失败: {ex.Message}");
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
    /// 未提供动作按钮时，系统会把 reminder 当作普通通知；指定普通通知音。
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

            // 若横幅仍在屏幕上则尝试收起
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
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            throw new InvalidOperationException("无法确定通知快捷方式的程序路径");
        key?.SetValue("IconUri", exe);
        EnsureStartMenuShortcut(exe);
        _registered = true;
    }

    /// <summary>Win10 要求开始菜单快捷方式设置 System.AppUserModel.ID。</summary>
    private static void EnsureStartMenuShortcut(string exe)
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrEmpty(programs)) throw new InvalidOperationException("无法确定开始菜单路径");
        var path = Path.Combine(programs, "ClassCallDisplay.lnk");
        Directory.CreateDirectory(programs);

        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(exe);
            link.SetDescription(DisplayName);

            var propertyStore = (IPropertyStore)link;
            var key = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
            var value = new PropVariant { ValueType = 31, StringValue = Marshal.StringToCoTaskMemUni(Aumid) };
            try
            {
                propertyStore.SetValue(ref key, ref value);
                propertyStore.Commit();
            }
            finally
            {
                PropVariantClear(ref value);
            }

            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid formatId, uint propertyId)
    {
        public Guid FormatId = formatId;
        public uint PropertyId = propertyId;
    }

    // PROPVARIANT 的 x64 原生大小为 24 字节；本程序固定发布为 win-x64。
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort ValueType;
        [FieldOffset(8)] public nint StringValue;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath();
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory();
        void SetWorkingDirectory();
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation();
        void SetIconLocation();
        void SetRelativePath();
        void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount();
        void GetAt();
        void GetValue();
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID();
        void IsDirty();
        void Load();
        void Save([MarshalAs(UnmanagedType.LPWStr)] string fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted();
        void GetCurFile();
    }
}
