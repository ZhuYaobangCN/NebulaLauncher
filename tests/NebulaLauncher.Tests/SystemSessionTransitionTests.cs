using NebulaLauncher.Infrastructure.Windows.Interop;

namespace NebulaLauncher.Tests;

public sealed class SystemSessionTransitionTests
{
    [Fact]
    public void SuspendBlocksDesktopReadinessUntilResume()
    {
        var state = new SystemSessionTransitions();
        Assert.True(state.CanAcceptDesktop(true, true));
        var transition = state.ApplyPowerEvent(4);
        Assert.True(transition.Recognized); Assert.True(transition.Interrupted);
        Assert.False(transition.CheckDesktop); Assert.True(state.IsSuspended);
        Assert.False(state.CanAcceptDesktop(true, true));
        Assert.False(state.ApplySessionEvent(15).CheckDesktop);
        Assert.True(state.IsBlocked);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(18)]
    public void ResumeAlwaysInterruptsOldLocksEvenWhenSuspendWasMissed(int code)
    {
        var state = new SystemSessionTransitions();
        var transition = state.ApplyPowerEvent(code);
        Assert.True(transition.Recognized); Assert.True(transition.Interrupted);
        Assert.True(transition.CheckDesktop); Assert.False(state.IsSuspended);
        Assert.True(state.CanAcceptDesktop(true, true));
        Assert.False(state.CanAcceptDesktop(false, true));
        Assert.False(state.CanAcceptDesktop(true, false));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(18)]
    public void ResumeCannotClearAnExplicitWindowsLock(int code)
    {
        var state = new SystemSessionTransitions();
        state.ApplySessionEvent(7); state.ApplyPowerEvent(4);
        var transition = state.ApplyPowerEvent(code);
        Assert.True(transition.Interrupted); Assert.False(transition.CheckDesktop);
        Assert.False(state.IsSuspended); Assert.True(state.IsLocked);
        Assert.False(state.CanAcceptDesktop(true, true));
        Assert.True(state.ApplySessionEvent(8).CheckDesktop);
        Assert.False(state.IsBlocked);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(11)]
    public void ResumeAndDesktopReadyCannotClearDisconnectedOrLoggedOffSession(int code)
    {
        var state = new SystemSessionTransitions();
        var transition = state.ApplySessionEvent(code);
        Assert.True(transition.Interrupted); Assert.False(transition.CheckDesktop);
        state.ApplyPowerEvent(4);
        Assert.False(state.ApplyPowerEvent(18).CheckDesktop);
        Assert.False(state.ApplySessionEvent(15).CheckDesktop);
        Assert.True(state.IsDisconnected); Assert.False(state.CanAcceptDesktop(true, true));
        Assert.True(state.ApplySessionEvent(1).CheckDesktop);
        Assert.False(state.IsBlocked);
    }

    [Fact]
    public void ReadyAndConnectCannotEraseAWindowsLock()
    {
        var state = new SystemSessionTransitions(); state.ApplySessionEvent(7);
        foreach (var code in new[] { 1, 3, 5, 15 })
        {
            Assert.False(state.ApplySessionEvent(code).CheckDesktop);
            Assert.True(state.IsLocked); Assert.False(state.CanAcceptDesktop(true, true));
        }
        Assert.True(state.ApplySessionEvent(8).CheckDesktop);
    }

    [Fact]
    public void WindowsUnlockDuringSuspendCannotStartDesktopReadiness()
    {
        var state = new SystemSessionTransitions();
        state.ApplySessionEvent(7); state.ApplyPowerEvent(4);
        Assert.False(state.ApplySessionEvent(8).CheckDesktop);
        Assert.False(state.IsLocked); Assert.True(state.IsSuspended);
        Assert.True(state.ApplyPowerEvent(18).CheckDesktop);
    }

    [Fact]
    public void UnrecognizedNotificationsPreserveLatches()
    {
        var state = new SystemSessionTransitions();
        state.ApplySessionEvent(7); state.ApplyPowerEvent(4);
        Assert.Equal(default, state.ApplySessionEvent(999));
        Assert.Equal(default, state.ApplyPowerEvent(10));
        Assert.True(state.IsLocked); Assert.True(state.IsSuspended);
        Assert.False(state.CanAcceptDesktop(true, true));
    }

    [Fact]
    public void UnlockDoesNotClearASeparateDisconnectLatch()
    {
        var state = new SystemSessionTransitions();
        state.ApplySessionEvent(7); state.ApplySessionEvent(4);
        Assert.False(state.ApplySessionEvent(8).CheckDesktop);
        Assert.False(state.IsLocked); Assert.True(state.IsDisconnected);
        Assert.True(state.ApplySessionEvent(3).CheckDesktop);
    }
}
