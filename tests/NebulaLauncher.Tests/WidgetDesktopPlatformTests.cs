using System.Collections.Concurrent;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class WidgetDesktopPlatformTests
{
    private static readonly WidgetDesktopTargets Targets = new(100, 101, 102);
    private static readonly WidgetDesktopBounds Bounds = new(-1300, -180, 360, 240, 18);
    private const int Input = 201, Display = 202, Companion = 203;

    [Fact]
    public void PreparingSourcesUsesTheExplicitPreparationPathButAttachmentChecksStayReadOnly()
    {
        var native = new Native();
        var platform = new WindowsWidgetDesktopPlatform(native, _ => new Reader(), action => action());

        Assert.Equal(Targets, platform.GetTargets()); Assert.Equal(1, native.Preparations);
        using var attachment = platform.Attach(Input, Display, Targets);
        var mutations = native.Mutations.Count;
        for (var index = 0; index < 5; index++) Assert.True(attachment.IsAlive);
        native.TargetsAvailable = false;
        for (var index = 0; index < 5; index++) Assert.False(attachment.IsAlive);

        Assert.Equal(1, native.Preparations); Assert.Equal(mutations, native.Mutations.Count);
    }

    [Fact]
    public void FailedPreparationCannotCreateSourcesOrAnAttachmentAsASideEffect()
    {
        var native = new Native { PreparationFails = true }; var readerCreations = 0;
        var platform = new WindowsWidgetDesktopPlatform(native,
            _ => { readerCreations++; return new Reader(); }, action => action());

        Assert.Throws<InvalidOperationException>(() => platform.GetTargets());

        Assert.Equal(1, native.Preparations); Assert.Equal(0, readerCreations); Assert.Empty(native.Mutations);
    }

    [Theory]
    [InlineData("zero-input")]
    [InlineData("zero-display")]
    [InlineData("same-window")]
    [InlineData("stale-targets")]
    [InlineData("foreign-input")]
    [InlineData("foreign-display")]
    [InlineData("input-parent")]
    [InlineData("display-parent")]
    public void InvalidSourcesAndParentsAreRejectedBeforeAnyMutation(string invalid)
    {
        var native = new Native(); var readerCreations = 0;
        nint input = Input, display = Display;
        switch (invalid)
        {
            case "zero-input": input = 0; break;
            case "zero-display": display = 0; break;
            case "same-window": display = input; break;
            case "stale-targets": native.TargetsAvailable = false; break;
            case "foreign-input": native.Owned.Remove(Input); break;
            case "foreign-display": native.Owned.Remove(Display); break;
            case "input-parent": native.Parents[Input] = Targets.DisplayParent; break;
            case "display-parent": native.Parents[Display] = Targets.InputParent; break;
        }
        var platform = new WindowsWidgetDesktopPlatform(native, _ => { readerCreations++; return new Reader(); }, action => action());

        Assert.Throws<InvalidOperationException>(() => platform.Attach(input, display, Targets));

        Assert.Empty(native.Mutations); Assert.Equal(0, readerCreations);
    }

    [Theory]
    [InlineData(Input)]
    [InlineData(Display)]
    public void EachSourceMustMatchItsOwnParentsDpiBeforeMutation(int mismatched)
    {
        var native = new Native(); native.DpiMismatches.Add(mismatched);
        var platform = new WindowsWidgetDesktopPlatform(native, _ => throw new InvalidOperationException("reader must not be created"), action => action());

        Assert.Throws<InvalidOperationException>(() => platform.Attach(Input, Display, Targets));

        Assert.Empty(native.Mutations);
        Assert.Contains((new nint(mismatched), mismatched == Input ? Targets.InputParent : Targets.DisplayParent), native.DpiChecks);
    }

    [Fact]
    public void AttachmentInitiallyClosesInputAndHidesBorrowedSourcesBeforeCreatingItsCompanion()
    {
        using var fixture = new Fixture();

        Assert.Equal(new[] { "region:201:empty", "show:201:False", "show:202:False", "create:100", "compose:203:202" }, fixture.Native.Mutations);
        AssertInputClosed(fixture);
        Assert.False(fixture.Native.Visible.GetValueOrDefault(Display));
        Assert.Empty(fixture.Reader.Reads);
        Assert.Equal(Targets, fixture.ReaderTargets);
        Assert.True(fixture.Attachment.IsAlive);
    }

    [Fact]
    public void ScreenBoundsAreMirroredToBothSourceParentsAndTheirCompositionCompanion()
    {
        using var fixture = new Fixture();
        fixture.Attachment.SetBounds(Bounds);
        var resized = new WidgetDesktopBounds(-1700, 90, 480, 310, 24);
        fixture.Attachment.SetBounds(resized);

        Assert.Equal(new[]
        {
            new Move(Input, Targets.InputParent, Bounds, 0),
            new Move(Display, Targets.DisplayParent, Bounds, Targets.IconView),
            new Move(Companion, Targets.DisplayParent, Bounds, Targets.IconView),
            new Move(Input, Targets.InputParent, resized, 0),
            new Move(Display, Targets.DisplayParent, resized, Targets.IconView),
            new Move(Companion, Targets.DisplayParent, resized, Targets.IconView)
        }, fixture.Native.Moves);
        Assert.Empty(fixture.Reader.Reads);
        AssertInputClosed(fixture);
    }

    [Theory]
    [InlineData(0, 240, 18)]
    [InlineData(360, 0, 18)]
    [InlineData(-1, 240, 18)]
    [InlineData(360, -1, 18)]
    [InlineData(360, 240, -1)]
    public void InvalidBoundsDoNotChangeExistingWindowsOrStartReads(int width, int height, int cut)
    {
        using var fixture = new Fixture(); var mutations = fixture.Native.Mutations.Count;

        Assert.Throws<ArgumentOutOfRangeException>(() => fixture.Attachment.SetBounds(new(0, 0, width, height, cut)));

        Assert.Equal(mutations, fixture.Native.Mutations.Count);
        Assert.Empty(fixture.Reader.Reads);
    }

    [Fact]
    public void DisplayCanShowWhileInputStaysClosedUntilBoundsAndAnIconSnapshotAreReady()
    {
        using var fixture = new Fixture();
        fixture.Attachment.SetVisible(true);
        Assert.True(fixture.Native.Visible[Display]); Assert.True(fixture.Native.Visible[Companion]);
        Assert.Empty(fixture.Reader.Reads); AssertInputClosed(fixture);

        fixture.Attachment.SetBounds(Bounds);
        Assert.Single(fixture.Reader.Reads); AssertInputClosed(fixture);
        fixture.Complete(0, []);

        Assert.True(fixture.Native.Visible[Input]);
        Assert.Equal(Bounds, fixture.Native.Regions.Last().Bounds);
        Assert.Empty(fixture.Native.Regions.Last().Icons);
    }

    [Fact]
    public void OnlyOwnedInputReceivesTheCutOutlineAndScreenIconExclusions()
    {
        using var fixture = new Fixture(); fixture.Show();
        var icons = new List<DesktopIconBounds> { new(-1280, -170, -1200, -80), new(20, 30, 100, 130) };
        fixture.Complete(0, icons);

        var region = fixture.Native.Regions.Last();
        Assert.Equal(Input, region.Window); Assert.Equal(Bounds, region.Bounds);
        Assert.Equal(icons, region.Icons); Assert.True(fixture.Native.Visible[Input]);
        Assert.All(fixture.Native.Regions, entry => Assert.Equal(Input, entry.Window));
        Assert.All(fixture.Native.Moves, move => Assert.Contains(move.Window, new nint[] { Input, Display, Companion }));

        icons.Clear();
        var moved = Bounds with { X = -900, Y = -240, CutSize = 22 };
        fixture.Attachment.SetBounds(moved);
        Assert.Equal(moved, fixture.Native.Regions.Last().Bounds);
        Assert.Equal(region.Icons, fixture.Native.Regions.Last().Icons);
        Assert.Single(fixture.Reader.Reads);
    }

    [Fact]
    public void ChangeBurstsInvalidateInputAndCoalesceBehindOneAsynchronousRead()
    {
        using var fixture = new Fixture(); fixture.Show();
        fixture.Reader.RaiseChanged(); fixture.Reader.RaiseChanged(); fixture.Attachment.RefreshDesktop();
        Assert.Single(fixture.Reader.Reads); AssertInputClosed(fixture);

        fixture.Complete(0, [new(1, 2, 3, 4)]);
        Assert.Equal(2, fixture.Reader.Reads.Count); AssertInputClosed(fixture);
        Assert.DoesNotContain(fixture.Native.Regions, region => region.Bounds is not null);

        var current = new DesktopIconBounds(-1290, -170, -1200, -100);
        fixture.Complete(1, [current]);
        Assert.Equal(new[] { current }, fixture.Native.Regions.Last().Icons);
        Assert.True(fixture.Native.Visible[Input]); Assert.Equal(1, fixture.Reader.MaximumConcurrentReads);
    }

    [Fact]
    public void MovingDesktopIconsImmediatelyClosesPreviouslyUsableInputUntilTheNewSnapshot()
    {
        using var fixture = new Fixture(); fixture.Show(); fixture.Complete(0, []);
        Assert.True(fixture.Native.Visible[Input]);

        fixture.Reader.RaiseChanged();

        AssertInputClosed(fixture); Assert.Equal(2, fixture.Reader.Reads.Count);
        fixture.Complete(1, [new(-1300, -180, -1250, -120)]);
        Assert.True(fixture.Native.Visible[Input]);
    }

    [Fact]
    public void HidingAndReopeningCannotReuseThePreviousSessionsInFlightSnapshot()
    {
        using var fixture = new Fixture(); fixture.Show();
        fixture.Attachment.SetVisible(false); fixture.Reader.RaiseChanged();
        Assert.Single(fixture.Reader.Reads); AssertInputClosed(fixture);
        Assert.False(fixture.Native.Visible[Display]); Assert.False(fixture.Native.Visible[Companion]);
        fixture.Attachment.SetVisible(true);
        Assert.Single(fixture.Reader.Reads);

        fixture.Complete(0, [new(-1300, -180, -1200, -80)]);

        Assert.Equal(2, fixture.Reader.Reads.Count); AssertInputClosed(fixture);
        fixture.Complete(1, []);
        Assert.True(fixture.Native.Visible[Input]); Assert.Equal(1, fixture.Reader.MaximumConcurrentReads);
    }

    [Fact]
    public void HiddenCompletionDoesNotShowAnyWindowOrStartAnotherRead()
    {
        using var fixture = new Fixture(); fixture.Show(); fixture.Attachment.SetVisible(false);
        var mutations = fixture.Native.Mutations.Count;

        fixture.Complete(0, []);

        Assert.Equal(mutations, fixture.Native.Mutations.Count); Assert.Single(fixture.Reader.Reads);
        AssertInputClosed(fixture);
        fixture.Attachment.SetVisible(true);
        Assert.Equal(2, fixture.Reader.Reads.Count); AssertInputClosed(fixture);
    }

    [Theory]
    [InlineData("read-failure")]
    [InlineData("reversed-horizontal")]
    [InlineData("reversed-vertical")]
    public void SnapshotFailureKeepsInputClosedAndRetriesOnlyAfterTheMonotonicBackoff(string failure)
    {
        using var fixture = new Fixture(); var failures = new List<string>();
        fixture.Attachment.Failed += failures.Add; fixture.Show();
        switch (failure)
        {
            case "read-failure": fixture.Fail(0, new InvalidOperationException("fixture")); break;
            case "reversed-horizontal": fixture.Complete(0, [new(20, 10, 19, 30)]); break;
            default: fixture.Complete(0, [new(10, 20, 30, 19)]); break;
        }
        AssertInputClosed(fixture); Assert.Single(failures); Assert.True(fixture.Attachment.IsAlive);
        Assert.True(fixture.Native.Visible[Display]); Assert.True(fixture.Native.Visible[Companion]);

        fixture.Attachment.RefreshDesktop(); fixture.Reader.RaiseChanged();
        fixture.Clock.Advance(4999); fixture.Attachment.RefreshDesktop();
        Assert.Single(fixture.Reader.Reads); AssertInputClosed(fixture);
        fixture.Clock.Advance(1); fixture.Attachment.RefreshDesktop();
        Assert.Equal(2, fixture.Reader.Reads.Count);
        fixture.Complete(1, []);
        Assert.True(fixture.Native.Visible[Input]); Assert.Single(failures);
    }

    [Fact]
    public void RepeatedReadFailureIsReportedOnceUntilASuccessfulSnapshotResetsIt()
    {
        using var fixture = new Fixture(); var failures = new List<string>();
        fixture.Attachment.Failed += failures.Add; fixture.Show();
        fixture.Fail(0, new InvalidOperationException("first"));
        fixture.Clock.Advance(5000); fixture.Attachment.RefreshDesktop();
        fixture.Fail(1, new InvalidOperationException("second"));
        Assert.Single(failures);

        fixture.Clock.Advance(5000); fixture.Attachment.RefreshDesktop(); fixture.Complete(2, []);
        fixture.Attachment.RefreshDesktop(); fixture.Fail(3, new InvalidOperationException("third"));
        Assert.Equal(2, failures.Count); AssertInputClosed(fixture);
    }

    [Fact]
    public void PendingInputRetriesAfterBackoffWithoutAnIconEventAndLeavesHealthyInputUntouched()
    {
        using var fixture = new Fixture(); fixture.Show(); fixture.Fail(0, new InvalidOperationException("provider unavailable"));
        fixture.Attachment.RetryPendingInput(); fixture.Clock.Advance(4999); fixture.Attachment.RetryPendingInput();
        Assert.Single(fixture.Reader.Reads); AssertInputClosed(fixture);
        fixture.Clock.Advance(1); fixture.Attachment.RetryPendingInput(); fixture.Attachment.RetryPendingInput();
        Assert.Equal(2, fixture.Reader.Reads.Count);

        fixture.Complete(1, []);
        var mutations = fixture.Native.Mutations.Count;
        fixture.Clock.Advance(10000); fixture.Attachment.RetryPendingInput();

        Assert.True(fixture.Native.Visible[Input]); Assert.Equal(mutations, fixture.Native.Mutations.Count);
        Assert.Equal(2, fixture.Reader.Reads.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingInputRetryDoesNotReopenHiddenOrDisposedSurfaces(bool dispose)
    {
        using var fixture = new Fixture(); fixture.Show(); fixture.Fail(0, new InvalidOperationException("provider unavailable"));
        if (dispose) fixture.Attachment.Dispose(); else fixture.Attachment.SetVisible(false);
        var mutations = fixture.Native.Mutations.Count;

        fixture.Clock.Advance(5000); fixture.Attachment.RetryPendingInput();

        Assert.Single(fixture.Reader.Reads); Assert.Equal(mutations, fixture.Native.Mutations.Count); AssertInputClosed(fixture);
    }

    [Fact]
    public void WorkerCompletionWaitsForTheOwnerDispatcherBeforeChangingInput()
    {
        using var fixture = new Fixture(); fixture.Show();
        CompleteOnWorker(() => fixture.Reader.Reads[0].Complete([]));

        AssertInputClosed(fixture);
        fixture.Dispatch.RunNext();

        Assert.True(fixture.Native.Visible[Input]);
        Assert.All(fixture.Native.MutationThreads, thread => Assert.Equal(Environment.CurrentManagedThreadId, thread));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuedWorkerCompletionCannotReenableHiddenOrDisposedInput(bool dispose)
    {
        using var fixture = new Fixture(); fixture.Show();
        CompleteOnWorker(() => fixture.Reader.Reads[0].Complete([]));
        if (dispose) fixture.Attachment.Dispose(); else fixture.Attachment.SetVisible(false);
        var mutations = fixture.Native.Mutations.Count;

        fixture.Dispatch.RunNext();

        Assert.Equal(mutations, fixture.Native.Mutations.Count); AssertInputClosed(fixture);
    }

    [Fact]
    public void DisposeCancelsPendingReadsAndDestroysOnlyItsOwnedCompanionOnce()
    {
        using var fixture = new Fixture(); fixture.Show(); var request = fixture.Reader.Reads[0];

        fixture.Attachment.Dispose(); fixture.Attachment.Dispose();

        Assert.True(request.Token.IsCancellationRequested); Assert.False(fixture.Attachment.IsAlive);
        Assert.Equal(0, fixture.Reader.Subscribers); Assert.Equal(1, fixture.Reader.Disposals);
        Assert.Equal(1, fixture.Native.Composition.Disposals);
        Assert.Equal(new nint[] { Companion }, fixture.Native.Destroyed);
        Assert.Contains(Input, fixture.Native.Owned); Assert.Contains(Display, fixture.Native.Owned);
        AssertInputClosed(fixture); Assert.False(fixture.Native.Visible[Display]); Assert.False(fixture.Native.Visible[Companion]);
        var mutations = fixture.Native.Mutations.Count;
        request.Complete([]); fixture.Reader.RaiseChanged(); fixture.Attachment.RefreshDesktop();
        Assert.Equal(mutations, fixture.Native.Mutations.Count);
        Assert.Throws<ObjectDisposedException>(() => fixture.Attachment.SetVisible(true));
        Assert.Throws<ObjectDisposedException>(() => fixture.Attachment.SetBounds(Bounds));
    }

    [Theory]
    [InlineData("targets")]
    [InlineData("input")]
    [InlineData("display")]
    [InlineData("companion")]
    [InlineData("composition")]
    public void LostTargetsSourcesOrCompositionRejectChangesAndPermitOnlyOwnedResourceHiding(string lost)
    {
        using var fixture = new Fixture(); fixture.Show(); fixture.Complete(0, []);
        switch (lost)
        {
            case "targets": fixture.Native.TargetsAvailable = false; break;
            case "input": fixture.Native.Owned.Remove(Input); break;
            case "display": fixture.Native.Parents[Display] = 999; break;
            case "companion": fixture.Native.CompanionAvailable = false; break;
            default: fixture.Native.Composition.Alive = false; break;
        }
        var mutations = fixture.Native.Mutations.Count; var moves = fixture.Native.Moves.Count;
        var shows = fixture.Native.Shows.Count; var regions = fixture.Native.Regions.Count;

        Assert.False(fixture.Attachment.IsAlive);
        Assert.Equal(mutations, fixture.Native.Mutations.Count);
        Assert.Throws<InvalidOperationException>(() => fixture.Attachment.SetBounds(Bounds));
        Assert.Throws<InvalidOperationException>(() => fixture.Attachment.RefreshDesktop());
        fixture.Attachment.SetVisible(false);

        Assert.Equal(moves, fixture.Native.Moves.Count);
        Assert.All(fixture.Native.Shows.Skip(shows), show => Assert.False(show.Visible));
        Assert.All(fixture.Native.Regions.Skip(regions), region => { Assert.Equal(Input, region.Window); Assert.Null(region.Bounds); });
        Assert.Empty(fixture.Native.Destroyed);
        if (lost == "input")
        {
            Assert.Equal(regions, fixture.Native.Regions.Count);
            Assert.DoesNotContain(fixture.Native.Shows.Skip(shows), show => show.Window == Input);
        }
        else AssertInputClosed(fixture);
        if (lost == "display") Assert.DoesNotContain(fixture.Native.Shows.Skip(shows), show => show.Window == Display);
        if (lost == "companion") Assert.DoesNotContain(fixture.Native.Shows.Skip(shows), show => show.Window == Companion);
    }

    [Fact]
    public void TargetLossWhileReadingCannotApplyAFormerlyValidSnapshot()
    {
        using var fixture = new Fixture(); var failures = new List<string>(); fixture.Attachment.Failed += failures.Add;
        fixture.Show(); fixture.Native.TargetsAvailable = false;

        fixture.Complete(0, []);

        Assert.False(fixture.Attachment.IsAlive); AssertInputClosed(fixture); Assert.Single(failures);
        Assert.DoesNotContain(fixture.Native.Shows, show => show.Window == Input && show.Visible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedConstructionReleasesCreatedCompanionAndCompositionWithoutDestroyingSources(bool readerFails)
    {
        var native = new Native { FailComposition = !readerFails };
        var platform = new WindowsWidgetDesktopPlatform(native, _ => throw new InvalidOperationException("reader fixture"), action => action());

        Assert.Throws<InvalidOperationException>(() => platform.Attach(Input, Display, Targets));

        Assert.Equal(new nint[] { Companion }, native.Destroyed);
        Assert.Equal(readerFails ? 1 : 0, native.Composition.Disposals);
        Assert.Contains(Input, native.Owned); Assert.Contains(Display, native.Owned);
        Assert.All(native.Regions, region => Assert.Equal(Input, region.Window));
    }

    [Theory]
    [InlineData("reader")]
    [InlineData("composition")]
    [InlineData("destroy")]
    [InlineData("cancel")]
    public void DisposalFailuresDoNotPreventRemainingOwnedCleanupOrEscapeToTheWindowHost(string failure)
    {
        using var fixture = new Fixture(); fixture.Show();
        fixture.Reader.FailDisposal = failure == "reader";
        fixture.Native.Composition.FailDisposal = failure == "composition";
        fixture.Native.FailDestroy = failure == "destroy";
        using var callback = fixture.Reader.Reads[0].Token.Register(() =>
        { if (failure == "cancel") throw new InvalidOperationException("cancellation fixture"); });

        var error = Record.Exception(fixture.Attachment.Dispose);
        fixture.Attachment.Dispose();

        Assert.Null(error); Assert.False(fixture.Attachment.IsAlive);
        Assert.Equal(0, fixture.Reader.Subscribers); Assert.Equal(1, fixture.Reader.Disposals);
        Assert.Equal(1, fixture.Native.Composition.Disposals);
        Assert.Equal(new nint[] { Companion }, fixture.Native.Destroyed);
        Assert.True(fixture.Reader.Reads[0].Token.IsCancellationRequested);
        AssertInputClosed(fixture);
        Assert.False(fixture.Native.Visible[Display]); Assert.False(fixture.Native.Visible[Companion]);
        Assert.Contains(Input, fixture.Native.Owned); Assert.Contains(Display, fixture.Native.Owned);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConstructionRollbackPreservesTheOriginalFailureEvenWhenCleanupThrows(bool compositionCleanupFails)
    {
        var native = new Native { FailDestroy = true };
        native.Composition.FailDisposal = compositionCleanupFails;
        var platform = new WindowsWidgetDesktopPlatform(native,
            _ => throw new InvalidOperationException("original reader failure"), action => action());

        var error = Assert.Throws<InvalidOperationException>(() => platform.Attach(Input, Display, Targets));

        Assert.Equal("original reader failure", error.Message);
        Assert.Equal(1, native.Composition.Disposals);
        Assert.Equal(new nint[] { Companion }, native.Destroyed);
    }

    private static void AssertInputClosed(Fixture fixture)
    {
        Assert.Null(fixture.Native.Regions.Last().Bounds);
        Assert.False(fixture.Native.Visible.GetValueOrDefault(Input));
    }

    private static void CompleteOnWorker(Action complete)
    {
        Exception? failure = null;
        var worker = new Thread(() => { try { complete(); } catch (Exception error) { failure = error; } }) { IsBackground = true };
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)), "The fixture completion worker must finish without waiting for the owner dispatcher.");
        Assert.Null(failure);
    }

    private sealed class Fixture : IDisposable
    {
        public Native Native { get; } = new();
        public Reader Reader { get; } = new();
        public Clock Clock { get; } = new();
        public OwnerDispatch Dispatch { get; } = new();
        public WidgetDesktopTargets ReaderTargets { get; private set; }
        public IWidgetDesktopAttachment Attachment { get; }
        public Fixture()
        {
            var platform = new WindowsWidgetDesktopPlatform(Native, targets => { ReaderTargets = targets; return Reader; }, Dispatch.Post, Clock);
            Attachment = platform.Attach(Input, Display, Targets);
        }
        public void Show() { Attachment.SetBounds(Bounds); Attachment.SetVisible(true); }
        public void Complete(int index, IReadOnlyList<DesktopIconBounds> icons)
        { CompleteOnWorker(() => Reader.Reads[index].Complete(icons)); Dispatch.RunNext(); }
        public void Fail(int index, Exception error)
        { CompleteOnWorker(() => Reader.Reads[index].Fail(error)); Dispatch.RunNext(); }
        public void Dispose() { Attachment.Dispose(); Dispatch.Dispose(); }
    }

    private sealed record Move(nint Window, nint Parent, WidgetDesktopBounds Bounds, nint InsertAfter);
    private sealed record Region(nint Window, WidgetDesktopBounds? Bounds, DesktopIconBounds[] Icons);

    private sealed class Native : IWidgetDesktopNative
    {
        public bool TargetsAvailable = true, CompanionAvailable = true, FailComposition, FailDestroy, PreparationFails;
        public int Preparations;
        public HashSet<nint> Owned { get; } = [Input, Display];
        public Dictionary<nint, nint> Parents { get; } = new() { [Input] = Targets.InputParent, [Display] = Targets.DisplayParent };
        public HashSet<nint> DpiMismatches { get; } = [];
        public List<(nint Window, nint Parent)> DpiChecks { get; } = [];
        public List<string> Mutations { get; } = [];
        public List<int> MutationThreads { get; } = [];
        public List<Move> Moves { get; } = [];
        public List<Region> Regions { get; } = [];
        public List<(nint Window, bool Visible)> Shows { get; } = [];
        public Dictionary<nint, bool> Visible { get; } = [];
        public List<nint> Destroyed { get; } = [];
        public Composition Composition { get; } = new();
        public WidgetDesktopTargets GetTargets() => Targets;
        public WidgetDesktopTargets PrepareTargets()
        {
            Preparations++;
            return PreparationFails ? throw new InvalidOperationException("wallpaper preparation fixture") : GetTargets();
        }
        public bool TargetsCurrent(WidgetDesktopTargets targets) => TargetsAvailable && targets == Targets;
        public bool IsOwnedChild(nint window, nint parent) => Owned.Contains(window) && Parents.GetValueOrDefault(window) == parent;
        public bool SameDpiContext(nint window, nint parent) { DpiChecks.Add((window, parent)); return !DpiMismatches.Contains(window); }
        public bool IsCompanion(nint window) => window == Companion && CompanionAvailable;
        public nint CreateCompanion(nint parent) { Assert.Equal(Targets.DisplayParent, parent); Mutate($"create:{parent}"); return Companion; }
        public IWidgetDesktopComposition Compose(nint companion, nint displayWindow)
        {
            Assert.Equal(Companion, companion); Assert.Equal(Display, displayWindow); Mutate($"compose:{companion}:{displayWindow}");
            return FailComposition ? throw new InvalidOperationException("composition fixture") : Composition;
        }
        public void Move(nint window, nint parent, WidgetDesktopBounds bounds, nint insertAfter)
        { Mutate($"move:{window}"); Moves.Add(new(window, parent, bounds, insertAfter)); }
        public void Show(nint window, bool visible)
        { Mutate($"show:{window}:{visible}"); Shows.Add((window, visible)); Visible[window] = visible; }
        public void SetInputRegion(nint inputWindow, WidgetDesktopBounds? bounds, IReadOnlyList<DesktopIconBounds> icons)
        {
            Assert.Equal(Input, inputWindow); Mutate($"region:{inputWindow}:{(bounds is null ? "empty" : "icons")}");
            Regions.Add(new(inputWindow, bounds, icons.ToArray()));
        }
        public void DestroyCompanion(nint window)
        {
            Assert.Equal(Companion, window); Mutate($"destroy:{window}"); Destroyed.Add(window); CompanionAvailable = false;
            if (FailDestroy) throw new InvalidOperationException("destroy fixture");
        }
        private void Mutate(string value) { Mutations.Add(value); MutationThreads.Add(Environment.CurrentManagedThreadId); }
    }

    private sealed class Composition : IWidgetDesktopComposition
    {
        public bool Alive = true, FailDisposal;
        public int Disposals;
        public bool IsAlive => Alive;
        public void Dispose() { Disposals++; Alive = false; if (FailDisposal) throw new InvalidOperationException("composition cleanup fixture"); }
    }

    private sealed class Reader : IDesktopIconBoundsSource
    {
        private Action? _changed;
        private int _activeReads;
        public int Disposals, Subscribers, MaximumConcurrentReads;
        public bool FailDisposal;
        public List<ReadRequest> Reads { get; } = [];
        public event Action? Changed { add { _changed += value; Subscribers++; } remove { _changed -= value; Subscribers--; } }
        public Task<IReadOnlyList<DesktopIconBounds>> ReadAsync(CancellationToken cancellationToken)
        {
            MaximumConcurrentReads = Math.Max(MaximumConcurrentReads, ++_activeReads);
            var request = new ReadRequest(cancellationToken, () => _activeReads--); Reads.Add(request); return request.Completion.Task;
        }
        public void RaiseChanged() => _changed?.Invoke();
        public void Dispose() { Disposals++; if (FailDisposal) throw new InvalidOperationException("reader cleanup fixture"); }
    }

    private sealed class ReadRequest(CancellationToken token, Action complete)
    {
        public CancellationToken Token { get; } = token;
        public TaskCompletionSource<IReadOnlyList<DesktopIconBounds>> Completion { get; } = new();
        public void Complete(IReadOnlyList<DesktopIconBounds> icons) { complete(); Completion.SetResult(icons); }
        public void Fail(Exception error) { complete(); Completion.SetException(error); }
    }

    private sealed class Clock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _timestamp;
        public void Advance(long milliseconds) => _timestamp += milliseconds;
    }

    private sealed class OwnerDispatch : IDisposable
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        private readonly AutoResetEvent _ready = new(false);
        public void Post(Action action) { _pending.Enqueue(action); _ready.Set(); }
        public void RunNext()
        {
            Assert.True(_ready.WaitOne(TimeSpan.FromSeconds(5)), "A worker completion must be dispatched to the attachment owner.");
            Assert.True(_pending.TryDequeue(out var action)); Assert.NotNull(action); action();
        }
        public void Dispose() => _ready.Dispose();
    }
}
