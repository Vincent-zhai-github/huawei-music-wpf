using System.IO;
using HuaweiMusic.Core;
using Microsoft.Win32;

namespace HuaweiMusic.Wpf;

internal static class StartupLauncher
{
    public static string? Apply(bool enabled)
    {
        try
        {
            var command = StartupRegistryPlan.CommandValue(Environment.ProcessPath);
            if (enabled && command.Length == 0)
            {
                return "无法确定当前程序路径，开机自启动未设置。";
            }

            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPlan.RunKeyPath, writable: true);
            if (key == null)
            {
                return enabled ? "无法打开注册表 Run 键，开机自启动未设置。" : null;
            }

            var hasValue = key.GetValue(StartupRegistryPlan.ValueName) != null;
            switch (StartupRegistryPlan.Plan(enabled, hasValue))
            {
                case StartupRegistryAction.Write:
                    key.SetValue(StartupRegistryPlan.ValueName, command, RegistryValueKind.String);
                    break;
                case StartupRegistryAction.Delete:
                    key.DeleteValue(StartupRegistryPlan.ValueName, throwOnMissingValue: false);
                    break;
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"开机自启动设置失败：{ex.Message}";
        }
    }
}
