using System.Collections.ObjectModel;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class DesktopIconBoundsSourceTests
{
    private static readonly WidgetDesktopTargets Targets = new(100, 101, 102);

    [Fact]
    public async Task GeometryIsReadOnMtaAndRoundsOutwardForLabelsAndNegativeMonitorOrigins()
    {
        var native = new Native { Elements = [new(DesktopIconElementKind.Item, false, -1900.2, -99.8, 81.4, 70.2),
            new(DesktopIconElementKind.InlineEdit, false, 120.5, 200.5, 150.1, 32.1)] };
        using var source = new WindowsDesktopIconBoundsSource(Targets, native);
        var result = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(ApartmentState.MTA, native.ReadApartment);
        Assert.Equal(new DesktopIconBounds[] { new(-1901, -100, -1818, -29), new(120, 200, 271, 233) }, result);
        Assert.Equal(102, native.ReadWindow);
        Assert.Equal(500U, native.SubscriptionProcess);
        var immutable = Assert.IsType<ReadOnlyCollection<DesktopIconBounds>>(result);
        Assert.Throws<NotSupportedException>(() => ((IList<DesktopIconBounds>)immutable).Add(default));
    }

    [Fact]
    public async Task OffscreenElementsCanBeSkippedButDuplicateGeometryIsCollapsed()
    {
        var item = new DesktopIconElementGeometry(DesktopIconElementKind.Item, false, 10, 20, 30, 40);
        var native = new Native { Elements = [item, item, new(DesktopIconElementKind.Item, true, double.NaN, double.NaN, 0, 0)] };
        using var source = new WindowsDesktopIconBoundsSource(Targets, native);
        Assert.Equal(new(10, 20, 40, 60), Assert.Single(await source.ReadAsync(CancellationToken.None)));
    }

    [Theory]
    [InlineData(double.NaN, 0, 20, 20)]
    [InlineData(0, double.PositiveInfinity, 20, 20)]
    [InlineData(0, 0, 0, 20)]
    [InlineData(0, 0, 20, -1)]
    [InlineData(2147483640, 0, 20, 20)]
    [InlineData(-2147483650, 0, 20, 20)]
    public async Task InvalidVisibleGeometryFailsTheEntireSnapshot(double left, double top, double width, double height)
    {
        var native = new Native { Elements = [new(DesktopIconElementKind.Item, false, 1, 1, 10, 10),
            new(DesktopIconElementKind.Item, false, left, top, width, height)] };
        using var source = new WindowsDesktopIconBoundsSource(Targets, native);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task UnknownVisibleElementCannotSilentlyBecomeAnInputHoleOmission()
    {
        var native = new Native { Elements = [new(DesktopIconElementKind.Unknown, false, 0, 0, 10, 10)] };
        using var source = new WindowsDesktopIconBoundsSource(Targets, native);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public void ForeignProcessAndWrongHierarchyAreRejectedBeforeSubscribing()
    {
        var foreign = new Native(); foreign.Processes[102] = 501;
        Assert.Throws<InvalidOperationException>(() => new WindowsDesktopIconBoundsSource(Targets, foreign));
        Assert.Equal(0, foreign.SubscribeCount);
        var detached = new Native(); detached.Parents[102] = 100;
        Assert.Throws<InvalidOperationException>(() => new WindowsDesktopIconBoundsSource(Targets, detached));
        Assert.Equal(0, detached.SubscribeCount);
    }

    [Fact]
    public async Task ShellRestartDuringProviderCallRejectsOtherwiseValidGeometry()
    {
        var native = new Native();
        native.BeforeRead = () => native.Processes[100] = 501;
        using var source = new WindowsDesktopIconBoundsSource(Targets, native);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadAsync(CancellationToken.None));
        Assert.Equal(1, native.ReadCount);
    }

    [Fact]
    public async Task ChangedParentsAfterConstructionAreRejectedBeforeAutomation()
    {
        var native = new Native(); using var source = new WindowsDesktopIconBoundsSource(Targets, native);
        native.Parents[101] = 999;
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadAsync(CancellationToken.None));
        Assert.Equal(0, native.ReadCount);
    }

    [Fact]
    public void NativeChangesAreFilteredToDesktopItemsAndNeverTriggerAutomationInsideCallback()
    {
        var native = new Native(); using var source = new WindowsDesktopIconBoundsSource(Targets, native);
        var changes = 0; source.Changed += () => changes++;
        native.Raise(new(0x800B, 102, -4, 1)); // Item moved.
        native.Raise(new(0x800C, 103, 0, 0)); // Inline rename editor.
        native.Raise(new(0x8001, 101, 0, 0)); // Destroyed known host, whose owner may already be unavailable.
        native.Raise(new(0x800B, 999, 0, 0)); // Other Explorer window.
        native.Raise(new(0x800B, 104, 0, 0)); // Our process's embedded window.
        native.Raise(new(0x8005, 102, -4, 1)); // Focus alone does not change geometry.
        native.Raise(new(0x800B, 102, -8, 0)); // Caret-only movement.
        Assert.Equal(3, changes); Assert.Equal(0, native.ReadCount);
    }

    [Fact]
    public async Task CancellationBeforeReadingDoesNotCallAutomationOrBreakTheNextRead()
    {
        var native = new Native(); using var source = new WindowsDesktopIconBoundsSource(Targets, native);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.ReadAsync(cancellation.Token));
        Assert.Equal(0, native.ReadCount);
        Assert.Empty(await source.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CancellationDoesNotStartAnotherProviderWhileTheFirstCallIsStillRunning()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var native = new Native { BeforeRead = () => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException(); } };
        using var source = new WindowsDesktopIconBoundsSource(Targets, native);
        using var cancellation = new CancellationTokenSource();
        var first = source.ReadAsync(cancellation.Token);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        cancellation.Cancel(); var second = source.ReadAsync(CancellationToken.None);
        try { Assert.False(second.IsCompleted); Assert.Equal(1, native.ReadCount); }
        finally { release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Empty(await second); Assert.Equal(1, native.MaxConcurrentReads);
    }

    [Fact]
    public async Task DisposalUnhooksOnlyItsSubscriptionAndInvalidatesPendingReadAndLateCallbacks()
    {
        var native = new Native(); var source = new WindowsDesktopIconBoundsSource(Targets, native);
        var changes = 0; source.Changed += () => changes++;
        native.BeforeRead = source.Dispose;
        await Assert.ThrowsAsync<ObjectDisposedException>(() => source.ReadAsync(CancellationToken.None));
        source.Dispose(); native.Raise(new(0x800B, 102, -4, 1));
        Assert.Equal(new nint[] { 77 }, native.Unsubscribed); Assert.Equal(0, changes);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => source.ReadAsync(CancellationToken.None));
    }

    private sealed class Native : IDesktopIconBoundsNative
    {
        internal readonly Dictionary<nint, uint> Processes = new() { [100] = 500, [101] = 500, [102] = 500, [103] = 500, [104] = 600, [999] = 500 };
        internal readonly Dictionary<nint, nint> Parents = new() { [101] = 100, [102] = 101, [103] = 102, [104] = 102 };
        internal readonly List<nint> Unsubscribed = [];
        internal IReadOnlyList<DesktopIconElementGeometry> Elements { get; set; } = [];
        internal Action? BeforeRead { get; set; }
        internal ApartmentState ReadApartment;
        internal nint ReadWindow;
        internal uint SubscriptionProcess;
        internal int SubscribeCount, ReadCount, MaxConcurrentReads;
        private int _inFlight;
        private Action<DesktopIconNativeEvent>? _callback;
        public nint ShellWindow() => 100;
        public uint Process(nint window) => Processes.GetValueOrDefault(window);
        public nint Parent(nint window) => Parents.GetValueOrDefault(window);
        public bool IsVisible(nint window) => window is 100 or 101 or 102;
        public string ClassName(nint window) => window switch { 100 => "Progman", 101 => "SHELLDLL_DefView", 102 => "SysListView32", _ => "Edit" };
        public bool IsDescendant(nint parent, nint window) => Parent(window) == parent;
        public IReadOnlyList<DesktopIconElementGeometry> ReadElements(nint listView, CancellationToken cancellationToken)
        {
            var concurrent = Interlocked.Increment(ref _inFlight);
            MaxConcurrentReads = Math.Max(MaxConcurrentReads, concurrent);
            try { Interlocked.Increment(ref ReadCount); ReadApartment = Thread.CurrentThread.GetApartmentState(); ReadWindow = listView; BeforeRead?.Invoke(); return Elements; }
            finally { Interlocked.Decrement(ref _inFlight); }
        }
        public nint Subscribe(uint process, Action<DesktopIconNativeEvent> callback) { SubscribeCount++; SubscriptionProcess = process; _callback = callback; return 77; }
        public void Unsubscribe(nint subscription) => Unsubscribed.Add(subscription);
        internal void Raise(DesktopIconNativeEvent value) => _callback?.Invoke(value);
    }
}
