using HuaweiMusic.Core;

namespace HuaweiMusic.Core.Tests;

public sealed class StartupRegistryPlanTests
{
    [Fact]
    public void CommandValueQuotesTheExecutablePath()
    {
        Assert.Equal(
            "\"C:\\Program Files\\Huawei\\Music\\HuaweiMusic.exe\"",
            StartupRegistryPlan.CommandValue(@"C:\Program Files\Huawei\Music\HuaweiMusic.exe"));
        Assert.Equal("\"D:\\app.exe\"", StartupRegistryPlan.CommandValue("  D:\\app.exe  "));
        Assert.Equal(string.Empty, StartupRegistryPlan.CommandValue(null));
        Assert.Equal(string.Empty, StartupRegistryPlan.CommandValue("   "));
    }

    [Fact]
    public void PlanOnlyTouchesTheRegistryWhenStatesDiverge()
    {
        Assert.Equal(StartupRegistryAction.Write, StartupRegistryPlan.Plan(settingEnabled: true, registryHasValue: false));
        Assert.Equal(StartupRegistryAction.None, StartupRegistryPlan.Plan(settingEnabled: true, registryHasValue: true));
        Assert.Equal(StartupRegistryAction.Delete, StartupRegistryPlan.Plan(settingEnabled: false, registryHasValue: true));
        Assert.Equal(StartupRegistryAction.None, StartupRegistryPlan.Plan(settingEnabled: false, registryHasValue: false));
    }

    [Fact]
    public void KeyAndValueNameUseTheDesktopIdentity()
    {
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Run", StartupRegistryPlan.RunKeyPath);
        Assert.Equal("HuaweiMusic.Desktop", StartupRegistryPlan.ValueName);
    }
}
