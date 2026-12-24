using System.Diagnostics;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Infrastructure.Windows.Interop;

namespace NebulaLauncher.Tests;

public sealed class ScreenLockInputTimeoutTests
{
    [Fact]
    public void MissingFinalKeyUpExpiresDrainWithoutAnotherKeyMessage()
    {
        var filter = UnlockingFilter();
        var started = 10000L;
        Assert.True(filter.HasBlockedKeys);
        Assert.Equal(ScreenLockInputTimeout.None, ScreenLockInputTimeoutPolicy.Evaluate(started + 1999,
            started, started, active: false, draining: true));
        // Only a timer advances here: none of the suppressed keys received a key-up.
        Assert.Equal(ScreenLockInputTimeout.ReleaseDrainExpired, ScreenLockInputTimeoutPolicy.Evaluate(started + 2000,
            started + 2000, started, active: false, draining: true));
        Assert.True(filter.HasBlockedKeys);
    }

    [Fact]
    public void DrainingRemainsCoveredByHeartbeatAfterActiveFlagWasCleared()
    {
        Assert.Equal(ScreenLockInputTimeout.HeartbeatLost, ScreenLockInputTimeoutPolicy.Evaluate(20000,
            10000, 19500, active: false, draining: true));
    }

    [Theory]
    [InlineData(9999, ScreenLockInputTimeout.None)]
    [InlineData(10000, ScreenLockInputTimeout.HeartbeatLost)]
    [InlineData(11000, ScreenLockInputTimeout.HeartbeatLost)]
    public void LockedGuardFailsOpenAtHeartbeatDeadline(long elapsed, ScreenLockInputTimeout expected)
    {
        Assert.Equal(expected, ScreenLockInputTimeoutPolicy.Evaluate(500 + elapsed, 500, 0,
            active: true, draining: false));
    }

    [Fact]
    public void InactiveGuardDoesNotReportObsoleteDeadlines()
    {
        Assert.Equal(ScreenLockInputTimeout.None, ScreenLockInputTimeoutPolicy.Evaluate(100000, 100, 100,
            active: false, draining: false));
    }

    [Fact]
    public void OrdinaryReleaseStillConsumesTheLastKeyUpBeforeItsDeadline()
    {
        var filter = UnlockingFilter();
        Assert.True(filter.SuppressDuringRelease(0x4C, false));
        Assert.True(filter.SuppressDuringRelease(0xA2, false));
        Assert.True(filter.SuppressDuringRelease(0xA0, false));
        Assert.False(filter.HasBlockedKeys);
        Assert.False(filter.SuppressDuringRelease(0x41, true));
    }

    [Fact]
    public async Task AbortDoesNotWaitForDiagnosticWriterAndContainsNoInputValues()
    {
        var diagnostics = new WaitingDiagnostics();
        using var guard = new WindowsScreenInputGuard(diagnostics: diagnostics);
        try
        {
            // No Engage: this creates no thread, hooks, desktop changes or input suppression.
            await Task.Run(guard.Abort).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(diagnostics.Entered.Wait(TimeSpan.FromSeconds(2)));
            Assert.Equal("guard.force-released", diagnostics.EventName);
            Assert.Equal("abort", diagnostics.Reason);
            Assert.True(diagnostics.Success);
        }
        finally { diagnostics.Continue.Set(); }
    }

    [Fact]
    public async Task DiagnosticWriterFailureCannotPreventAbortOrDisposal()
    {
        var diagnostics = new FailingDiagnostics();
        var guard = new WindowsScreenInputGuard(diagnostics: diagnostics);
        await Task.Run(() => { guard.Abort(); guard.Dispose(); }).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(diagnostics.Called.Wait(TimeSpan.FromSeconds(2)));
        Assert.False(guard.IsReleasing);
    }

    [Fact]
    public async Task DeferredGuardDiagnosticsCaptureOriginBeforeWaitingForEarlierDelivery()
    {
        var diagnostics = new DelayedOriginDiagnostics();
        using var guard = new WindowsScreenInputGuard(diagnostics: diagnostics);
        try
        {
            // No Engage: only exercise diagnostic queuing, never install an input hook.
            guard.Abort();
            Assert.True(diagnostics.FirstEntered.Wait(TimeSpan.FromSeconds(2)));
            var source = await Task.Factory.StartNew(() =>
            {
                var before = Stopwatch.GetTimestamp();
                var threadId = Environment.CurrentManagedThreadId;
                guard.Abort();
                return (Before: before, After: Stopwatch.GetTimestamp(), ThreadId: threadId);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await Task.Delay(100);
            diagnostics.Continue.Set();
            Assert.True(diagnostics.SecondDelivered.Wait(TimeSpan.FromSeconds(2)));
            var origin = Assert.IsType<ScreenLockDiagnosticOrigin>(diagnostics.DelayedOrigin);
            Assert.Equal(source.ThreadId, origin.ManagedThreadId);
            Assert.InRange(origin.StopwatchTimestamp, source.Before, source.After);
            Assert.Equal(DateTimeKind.Utc, origin.TimestampUtc.Kind);
        }
        finally { diagnostics.Continue.Set(); }
    }

    private static ScreenLockInputFilter UnlockingFilter()
    {
        var filter = new ScreenLockInputFilter();
        filter.Keyboard(0xA2, true); filter.Keyboard(0xA0, true);
        Assert.True(filter.Keyboard(0x4C, true).RequestUnlock);
        return filter;
    }

    private sealed class WaitingDiagnostics : IScreenLockDiagnostics
    {
        public readonly ManualResetEventSlim Entered = new(), Continue = new();
        public string? EventName, Reason;
        public bool? Success;
        public void Record(string eventName, string? reason = null, long? generation = null, bool? success = null, int? error = null,
            ScreenLockDiagnosticOrigin? origin = null)
        {
            EventName = eventName; Reason = reason; Success = success;
            Entered.Set(); Continue.Wait(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class FailingDiagnostics : IScreenLockDiagnostics
    {
        public readonly ManualResetEventSlim Called = new();
        public void Record(string eventName, string? reason = null, long? generation = null, bool? success = null, int? error = null,
            ScreenLockDiagnosticOrigin? origin = null)
        { Called.Set(); throw new IOException("fixture writer failure"); }
    }

    private sealed class DelayedOriginDiagnostics : IScreenLockDiagnostics
    {
        public readonly ManualResetEventSlim FirstEntered = new(), Continue = new(), SecondDelivered = new();
        public ScreenLockDiagnosticOrigin? DelayedOrigin;
        private int _count;
        public void Record(string eventName, string? reason = null, long? generation = null, bool? success = null, int? error = null,
            ScreenLockDiagnosticOrigin? origin = null)
        {
            switch (Interlocked.Increment(ref _count))
            {
                case 1: FirstEntered.Set(); Continue.Wait(TimeSpan.FromSeconds(5)); break;
                case 2: DelayedOrigin = origin; SecondDelivered.Set(); break;
            }
        }
    }
}
