namespace HuaweiMusic.Core;

public enum StartupRegistryAction
{
    None,
    Write,
    Delete,
}

public static class StartupRegistryPlan
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public const string ValueName = "HuaweiMusic.Desktop";

    public static string CommandValue(string? exePath)
    {
        var path = exePath?.Trim();
        return string.IsNullOrEmpty(path) ? string.Empty : $"\"{path}\"";
    }

    public static StartupRegistryAction Plan(bool settingEnabled, bool registryHasValue)
    {
        return (settingEnabled, registryHasValue) switch
        {
            (true, false) => StartupRegistryAction.Write,
            (false, true) => StartupRegistryAction.Delete,
            _ => StartupRegistryAction.None,
        };
    }
}
