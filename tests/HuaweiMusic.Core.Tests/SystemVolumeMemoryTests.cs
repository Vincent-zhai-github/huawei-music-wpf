namespace HuaweiMusic.Core.Tests;

public sealed class SystemVolumeMemoryTests
{
    [Fact]
    public void RestoringIsOnlyNeededWhenTheRememberedValueDiffers()
    {
        Assert.True(SystemVolumeMemory.NeedsRestore(0.3, 1));
        Assert.True(SystemVolumeMemory.NeedsRestore(0, 1));
        Assert.False(SystemVolumeMemory.NeedsRestore(0.3, 0.302));
        Assert.False(SystemVolumeMemory.NeedsRestore(null, 1));
        Assert.False(SystemVolumeMemory.NeedsRestore(double.NaN, 1));
        Assert.False(SystemVolumeMemory.NeedsRestore(1.4, 1));
    }

    [Fact]
    public void EquivalentValuesAreNotSavedAgain()
    {
        Assert.True(SystemVolumeMemory.Equivalent(0.3, 0.303));
        Assert.False(SystemVolumeMemory.Equivalent(0.3, 0.31));
        Assert.False(SystemVolumeMemory.Equivalent(0.3, null));
        Assert.False(SystemVolumeMemory.Equivalent(double.NaN, 0.3));
    }

    [Fact]
    public void SanitizeClampsToTheAudibleRange()
    {
        Assert.Equal(0, SystemVolumeMemory.Sanitize(-1));
        Assert.Equal(1, SystemVolumeMemory.Sanitize(2));
        Assert.Equal(1, SystemVolumeMemory.Sanitize(double.NaN));
        Assert.Equal(0.42, SystemVolumeMemory.Sanitize(0.42));
    }
}
