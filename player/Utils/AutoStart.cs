using Microsoft.Win32;

namespace Molecule.Player.Utils;

/// <summary>
/// 开机自启动:写当前用户注册表
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run。
///
/// - 只影响当前用户,不需要管理员权限
/// - 以注册表为准判断状态:即使用户在"任务管理器 → 启动"里禁用,设置窗口也能如实反映
/// - 单文件发布(SelfContained + PublishSingleFile)下 Assembly.Location 为空,
///   必须用 Environment.ProcessPath 取可执行文件路径
/// </summary>
public static class AutoStart
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>注册表值名(在任务管理器启动项里以该名字显示)</summary>
    private const string ValueName = "ClassCallDisplay";

    /// <summary>当前是否已设为开机自启动(以注册表项是否存在为准)</summary>
    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 设置 / 取消开机自启动,返回是否成功(可能被组策略或安全软件拦截)。
    /// 启用时总是写入当前可执行文件路径,顺带修正程序被移动或升级后失效的旧路径。
    /// </summary>
    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key == null) return false;

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return false;
                // 路径可能含空格,按注册表约定加引号
                key.SetValue(ValueName, $"\"{exe}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}
