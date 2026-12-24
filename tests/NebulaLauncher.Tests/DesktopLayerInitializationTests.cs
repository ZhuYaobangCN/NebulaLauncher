using System.Collections.Concurrent;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class DesktopLayerInitializationTests
{
    private static readonly WidgetDesktopTargets Targets = new(100, 101, 102);
    private static readonly DesktopLayerState MissingLayer = new(100, 200, Targets, true, 0);
    private const int Worker = 700;

    [Fact]
    public void ExistingWallpaperWorkerIsAdoptedWithoutSendingAnyShellRequest()
    {
        var native = new Native { State = MissingLayer with { WallpaperWorker = Worker } };
        var layers = new WindowsDesktopLayerInitialization(native);

        var lease = layers.Prepare(Targets);
        Assert.Equal(native.State, lease);
        Assert.Equal(lease, layers.Capture(Targets));
        Assert.True(layers.IsReady(Targets)); Assert.True(layers.IsCurrent(lease));
        Assert.Empty(native.Calls);
    }

    [Fact]
    public void ClassicDesktopDoesNotRequireOrRequestRaisedWallpaperSeparation()
    {
        var native = new Native { State = MissingLayer with { RequiresLayer = false } };
        var layers = new WindowsDesktopLayerInitialization(native);

        var lease = layers.Prepare(Targets);

        Assert.Equal(native.State, lease); Assert.True(layers.IsReady(Targets)); Assert.True(layers.IsCurrent(lease));
        Assert.Empty(native.Calls);
    }

    [Fact]
    public void MissingRaisedLayerRequiresBoundedReadinessAndInitializationFollowedByAWorkerReadback()
    {
        var native = new Native(); var layers = new WindowsDesktopLayerInitialization(native);

        var prepared = layers.Prepare(Targets);

        Assert.Equal(Worker, prepared.WallpaperWorker); Assert.True(layers.IsCurrent(prepared));
        Assert.Equal(new nuint[] { 0xA, 0xD }, native.Calls.Select(call => call.Operation));
        Assert.Equal(new nint[] { 0, 1 }, native.Calls.Select(call => call.Value));
        Assert.All(native.Calls, call =>
        {
            Assert.Equal(MissingLayer.Shell, call.Shell); Assert.Equal(0x052CU, call.Message);
            Assert.Equal(0x22U, call.Flags); Assert.Equal(1000U, call.TimeoutMilliseconds);
        });
        Assert.True(native.Reads >= 4, "Preparation must re-read Shell identities and the resulting worker, not trust message success.");
    }

    [Fact]
    public void WorkerCreatedByTheReadinessQuerySkipsTheInitializationRequest()
    {
        var native = new Native();
        native.OnSend = call =>
        {
            if (call.Operation == 0xA) native.State = native.State with { WallpaperWorker = Worker };
            return new(true, 0);
        };

        var lease = new WindowsDesktopLayerInitialization(native).Prepare(Targets);

        Assert.Equal(Worker, lease.WallpaperWorker); Assert.Equal((nuint)0xA, Assert.Single(native.Calls).Operation);
    }

    [Theory]
    [InlineData("query-timeout", 1)]
    [InlineData("query-rejected", 1)]
    [InlineData("initialization-timeout", 2)]
    [InlineData("initialization-rejected", 2)]
    [InlineData("missing-worker", 2)]
    public void FailedRequestsOrAbsentReadbackNeverProduceASuccessLease(string failure, int calls)
    {
        var native = new Native { CreateWorker = false };
        native.OnSend = call => failure switch
        {
            "query-timeout" when call.Operation == 0xA => new(false, 0, 1460),
            "query-rejected" when call.Operation == 0xA => new(true, 0x80004005),
            "initialization-timeout" when call.Operation == 0xD => new(false, 0, 1460),
            "initialization-rejected" when call.Operation == 0xD => new(true, 0x80004005),
            _ => new(true, 0)
        };
        var layers = new WindowsDesktopLayerInitialization(native);

        Assert.Throws<InvalidOperationException>(() => layers.Prepare(Targets));
        Assert.False(layers.IsReady(Targets)); Assert.Throws<InvalidOperationException>(() => layers.Capture(Targets));

        Assert.Equal(calls, native.Calls.Count); Assert.Equal(0, native.State.WallpaperWorker);
    }

    [Fact]
    public void FailureRetriesOnlyAfterFiveMonotonicSecondsAndThenRequiresARealWorker()
    {
        var clock = new Clock(); var native = new Native { CreateWorker = false };
        var layers = new WindowsDesktopLayerInitialization(native, clock);
        Assert.Throws<InvalidOperationException>(() => layers.Prepare(Targets));
        Assert.Equal(2, native.Calls.Count);
        clock.Advance(4999);
        Assert.Throws<InvalidOperationException>(() => layers.Prepare(Targets));
        Assert.Equal(2, native.Calls.Count);

        native.CreateWorker = true; clock.Advance(1);
        var prepared = layers.Prepare(Targets);
        Assert.Equal(Worker, prepared.WallpaperWorker); Assert.Equal(4, native.Calls.Count);
        Assert.Equal(prepared, layers.Prepare(Targets)); Assert.Equal(4, native.Calls.Count);
    }

    [Fact]
    public void IndependentlyRestoredWorkerCanBeAdoptedDuringTheFailureBackoff()
    {
        var native = new Native { CreateWorker = false };
        var layers = new WindowsDesktopLayerInitialization(native, new Clock());
        Assert.Throws<InvalidOperationException>(() => layers.Prepare(Targets));
        native.State = native.State with { WallpaperWorker = Worker };

        Assert.Equal(Worker, layers.Prepare(Targets).WallpaperWorker);

        Assert.Equal(2, native.Calls.Count);
    }

    [Theory]
    [InlineData("shell")]
    [InlineData("process")]
    [InlineData("icon-view")]
    [InlineData("input-parent")]
    public void ChangedShellGenerationDoesNotInheritThePreviousFailuresBackoff(string change)
    {
        var native = new Native { CreateWorker = false };
        var layers = new WindowsDesktopLayerInitialization(native, new Clock());
        Assert.Throws<InvalidOperationException>(() => layers.Prepare(Targets));
        native.State = Changed(native.State, change);
        native.CreateWorker = true;

        var prepared = layers.Prepare(native.State.Targets);

        Assert.Equal(native.State, prepared); Assert.Equal(Worker, prepared.WallpaperWorker);
        Assert.Equal(4, native.Calls.Count);
    }

    [Theory]
    [InlineData("shell", false)]
    [InlineData("process", false)]
    [InlineData("icon-view", false)]
    [InlineData("input-parent", false)]
    [InlineData("shell", true)]
    [InlineData("process", true)]
    [InlineData("icon-view", true)]
    [InlineData("input-parent", true)]
    public void ShellOrViewReplacementDuringAnyRequestRejectsTheStaleGeneration(string change, bool duringInitialization)
    {
        var native = new Native();
        native.OnSend = call =>
        {
            if (call.Operation == (duringInitialization ? (nuint)0xD : 0xA)) native.State = Changed(native.State, change);
            return new(true, 0);
        };

        Assert.Throws<InvalidOperationException>(() => new WindowsDesktopLayerInitialization(native).Prepare(Targets));

        Assert.Equal(duringInitialization ? 2 : 1, native.Calls.Count);
        Assert.All(native.Calls, call => Assert.Equal(MissingLayer.Shell, call.Shell));
    }

    [Fact]
    public void StaleShellDetectedAfterInitialReadCannotReceiveEvenTheReadinessRequest()
    {
        var native = new Native { ShellProcessCurrent = false };

        Assert.Throws<InvalidOperationException>(() => new WindowsDesktopLayerInitialization(native).Prepare(Targets));

        Assert.Empty(native.Calls);
    }

    [Fact]
    public void ConcurrentWidgetsShareOneSerializedInitialization()
    {
        var native = new Native { SendDelayMilliseconds = 3 };
        var layers = new WindowsDesktopLayerInitialization(native);
        var leases = new ConcurrentBag<DesktopLayerState>();

        Parallel.For(0, 16, _ => leases.Add(layers.Prepare(Targets)));

        Assert.Equal(16, leases.Count); Assert.All(leases, lease => Assert.Equal(Worker, lease.WallpaperWorker));
        Assert.Equal(new nuint[] { 0xA, 0xD }, native.Calls.Select(call => call.Operation));
        Assert.Equal(1, native.MaximumConcurrentSends);
    }

    [Fact]
    public void ConcurrentFailuresShareTheSameRetryBackoffWithoutRepeatingShellRequests()
    {
        var native = new Native { CreateWorker = false, SendDelayMilliseconds = 3 };
        var layers = new WindowsDesktopLayerInitialization(native, new Clock());

        Parallel.For(0, 16, _ => Assert.Throws<InvalidOperationException>(() => layers.Prepare(Targets)));

        Assert.Equal(2, native.Calls.Count); Assert.Equal(1, native.MaximumConcurrentSends);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(701)]
    public void LostOrReplacedWorkerInvalidatesTheLeaseWithoutAnyReadOnlyRepair(int replacement)
    {
        var native = new Native { State = MissingLayer with { WallpaperWorker = Worker } };
        var layers = new WindowsDesktopLayerInitialization(native);
        var lease = layers.Prepare(Targets);
        native.State = native.State with { WallpaperWorker = replacement };

        Assert.False(layers.IsCurrent(lease)); Assert.Equal(replacement != 0, layers.IsReady(Targets));
        if (replacement == 0) Assert.Throws<InvalidOperationException>(() => layers.Capture(Targets));
        else Assert.Equal(replacement, layers.Capture(Targets).WallpaperWorker);

        Assert.Empty(native.Calls);
    }

    [Fact]
    public void CapturingAnUnpreparedDesktopIsStrictlyReadOnlyAndCannotReportReady()
    {
        var native = new Native(); var layers = new WindowsDesktopLayerInitialization(native);

        Assert.False(layers.IsReady(Targets)); Assert.False(layers.IsCurrent(MissingLayer));
        Assert.Throws<InvalidOperationException>(() => layers.Capture(Targets));

        Assert.Empty(native.Calls); Assert.Equal(MissingLayer, native.State);
    }

    [Fact]
    public void PreviouslySuccessfulWorkerLossRequiresFreshPreparationInsteadOfPermanentSuccessCaching()
    {
        var native = new Native(); var layers = new WindowsDesktopLayerInitialization(native);
        var old = layers.Prepare(Targets);
        native.State = native.State with { WallpaperWorker = 0 };
        Assert.False(layers.IsCurrent(old)); Assert.Equal(2, native.Calls.Count);

        var restored = layers.Prepare(Targets);

        Assert.Equal(Worker, restored.WallpaperWorker); Assert.Equal(4, native.Calls.Count);
    }

    private static DesktopLayerState Changed(DesktopLayerState state, string part) => part switch
    {
        "shell" => state with { Shell = 300 },
        "process" => state with { ProcessId = 301 },
        "icon-view" => state with { Targets = state.Targets with { IconView = 302 } },
        "input-parent" => state with { Targets = state.Targets with { InputParent = 303 } },
        _ => throw new ArgumentException("Unknown fixture identity part.", nameof(part))
    };

    private readonly record struct Call(nint Shell, uint Message, nuint Operation, nint Value, uint Flags, uint TimeoutMilliseconds);

    private sealed class Native : IDesktopLayerInitializationNative
    {
        public DesktopLayerState State = MissingLayer;
        public ConcurrentQueue<Call> Calls { get; } = new();
        public bool CreateWorker = true, ShellProcessCurrent = true;
        public int Reads, MaximumConcurrentSends, SendDelayMilliseconds;
        public Func<Call, DesktopLayerMessageResult>? OnSend;
        private int _concurrentSends;
        public DesktopLayerState Read(WidgetDesktopTargets expected)
        {
            Interlocked.Increment(ref Reads);
            if (State.Targets != expected) throw new InvalidOperationException("Fixture desktop view changed.");
            return State;
        }
        public bool IsShellProcessCurrent(DesktopLayerState expected) => ShellProcessCurrent &&
            State.Shell == expected.Shell && State.ProcessId == expected.ProcessId;
        public DesktopLayerMessageResult Send(nint shell, uint message, nuint operation, nint value, uint flags, uint timeoutMilliseconds)
        {
            var call = new Call(shell, message, operation, value, flags, timeoutMilliseconds);
            Calls.Enqueue(call);
            var concurrent = Interlocked.Increment(ref _concurrentSends);
            MaximumConcurrentSends = Math.Max(MaximumConcurrentSends, concurrent);
            try
            {
                if (SendDelayMilliseconds > 0) Thread.Sleep(SendDelayMilliseconds);
                var result = OnSend?.Invoke(call) ?? new(true, 0);
                if (result.Completed && result.Result == 0 && operation == 0xD && value == 1 && CreateWorker)
                    State = State with { WallpaperWorker = Worker };
                return result;
            }
            finally { Interlocked.Decrement(ref _concurrentSends); }
        }
    }

    private sealed class Clock : TimeProvider
    {
        private long _milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _milliseconds;
        public void Advance(long milliseconds) => _milliseconds += milliseconds;
    }
}
