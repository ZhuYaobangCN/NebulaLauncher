using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class ScreenFlipTests
{
    [Theory]
    [InlineData(0u, 2u)]
    [InlineData(1u, 3u)]
    [InlineData(2u, 0u)]
    [InlineData(3u, 1u)]
    public void SecondPressRestoresOriginalDisplayAndOrientationEvenAfterPointerChanges(uint original, uint flipped)
    {
        var driver = new FakeDisplays(original);
        var service = new ScreenFlipService(driver);
        Assert.True(service.Toggle().Success);
        Assert.Equal(flipped, driver.Displays["A"].QuarterTurns);
        driver.PointerDisplay = "B";
        Assert.True(service.Toggle().Success);
        Assert.Equal(original, driver.Displays["A"].QuarterTurns);
        Assert.Equal(0u, driver.Displays["B"].QuarterTurns);
        Assert.False(service.HasPendingRestore);
        Assert.Equal(1, driver.PointerReads);
        Assert.True(service.Toggle().Success);
        Assert.Equal(2u, driver.Displays["B"].QuarterTurns);
        Assert.True(service.Restore().Success);
    }

    [Fact]
    public void DriverRejectionDoesNotCreateARestoreSession()
    {
        var driver = new FakeDisplays(0) { Reject = true };
        var service = new ScreenFlipService(driver);
        Assert.False(service.Toggle().Success);
        Assert.False(service.HasPendingRestore);
        Assert.Equal(0u, driver.Displays["A"].QuarterTurns);
    }

    [Fact]
    public void RestoreFailureAndTemporaryDisconnectCanBeRetried()
    {
        var driver = new FakeDisplays(0); var service = new ScreenFlipService(driver);
        Assert.True(service.Toggle().Success);
        driver.Reject = true;
        Assert.False(service.Restore().Success);
        Assert.True(service.HasPendingRestore);
        driver.Reject = false;
        var state = driver.Displays["A"]; driver.Displays.Remove("A");
        Assert.False(service.Toggle().Success);
        Assert.True(service.HasPendingRestore);
        driver.Displays["A"] = state;
        Assert.True(service.Toggle().Success);
        Assert.Equal(0u, driver.Displays["A"].QuarterTurns);
    }

    [Fact]
    public void ReusedDisplayNameDoesNotRotateADifferentMonitor()
    {
        var driver = new FakeDisplays(0); var service = new ScreenFlipService(driver);
        service.Toggle();
        driver.Displays["A"] = new("A", "replacement", 2);
        Assert.False(service.Restore().Success);
        Assert.Equal(2u, driver.Displays["A"].QuarterTurns);
        Assert.False(service.HasPendingRestore);
        Assert.Equal(1, driver.Applies);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public void ExternalOrientationChangesArePreserved(uint externallyChosen)
    {
        var driver = new FakeDisplays(0); var service = new ScreenFlipService(driver);
        service.Toggle();
        driver.Displays["A"] = driver.Displays["A"] with { QuarterTurns = externallyChosen };
        service.Restore();
        Assert.Equal(externallyChosen, driver.Displays["A"].QuarterTurns);
        Assert.Equal(1, driver.Applies);
        Assert.False(service.HasPendingRestore);
    }

    private sealed class FakeDisplays(uint original) : IDisplayOrientationController
    {
        public Dictionary<string, DisplayOrientation> Displays { get; } = new()
        { ["A"] = new("A", "monitor-a", original), ["B"] = new("B", "monitor-b", 0) };
        public string PointerDisplay { get; set; } = "A";
        public int PointerReads { get; private set; }
        public int Applies { get; private set; }
        public bool Reject { get; set; }
        public DisplayOrientation GetAtPointer() { PointerReads++; return Read(PointerDisplay); }
        public DisplayOrientation Read(string deviceName) => Displays.TryGetValue(deviceName, out var state)
            ? state : throw new InvalidOperationException("屏幕未连接。");
        public void Apply(DisplayOrientation expected, uint quarterTurns)
        {
            if (Reject) throw new InvalidOperationException("驱动拒绝旋转。");
            Assert.Equal(expected, Read(expected.DeviceName));
            Displays[expected.DeviceName] = expected with { QuarterTurns = quarterTurns };
            Applies++;
        }
    }
}
