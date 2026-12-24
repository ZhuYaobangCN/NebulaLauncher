using System.ComponentModel;
using System.Runtime.InteropServices;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class WidgetWindowPresentationTests
{
    [Theory]
    [InlineData(DesktopWidgetKind.Timer, WidgetWindowLayer.Topmost)]
    [InlineData(DesktopWidgetKind.Date, WidgetWindowLayer.Topmost)]
    [InlineData(DesktopWidgetKind.SystemStatus, WidgetWindowLayer.Desktop)]
    [InlineData(DesktopWidgetKind.AudioSpectrum, WidgetWindowLayer.Desktop)]
    public void DefaultPolicyChoosesLayerAndInteractionByUse(DesktopWidgetKind kind, WidgetWindowLayer layer)
    {
        Assert.Equal(new(layer, layer == WidgetWindowLayer.Topmost, false), WidgetWindowPolicy.ForKind(kind));
    }

    [Fact]
    public void NewKindsRequireAnExplicitPresentationDecision() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => WidgetWindowPolicy.ForKind((DesktopWidgetKind)999));

    [Theory]
    [InlineData(DesktopWidgetKind.Timer)]
    [InlineData(DesktopWidgetKind.Date)]
    public void TopmostCountdownPassThroughPreservesLayeredAndForeignStyleBits(DesktopWidgetKind kind)
    {
        var native = new Native(); native.Styles[42] = 0x00080000 | 0x00000200;
        new WindowsWidgetWindowPresentation(native).Apply(42, WidgetWindowPolicy.ForKind(kind));
        Assert.Equal(0x080802A0, native.Styles[42]);
        Assert.Equal((42, -1, 0x33U), Assert.Single(native.Positions));
        Assert.All(native.Positions, position => Assert.Equal(42, position.Window));
        Assert.Empty(native.ParentChanges);
    }

    [Fact]
    public void AdjustmentRemovesOnlyClickThroughAndNoActivateFlags()
    {
        var native = new Native(); native.Styles[42] = 0x080800A0;
        new WindowsWidgetWindowPresentation(native).Apply(42, new(WidgetWindowLayer.Topmost, false, true));
        Assert.Equal(0x00080080, native.Styles[42]);
        Assert.Equal((42, -1, 0x33U), Assert.Single(native.Positions));
    }

    [Fact]
    public void DesktopPlacementParentsOnlyOwnedWidgetBelowIconsAndClearsTopmost()
    {
        var native = new Native(); native.Styles[42] = 0x8; native.WindowStyles[42] = 0x96080000;
        new WindowsWidgetWindowPresentation(native).Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        Assert.Equal((42, 101, 0x33U), Assert.Single(native.Positions));
        Assert.Equal((42, 100), Assert.Single(native.ParentChanges));
        Assert.Equal(0x52080000, native.WindowStyles[42]);
        Assert.Equal(0, native.Styles[42] & 0x28);
        Assert.Equal(42, Assert.Single(native.Writes));
    }

    [Fact]
    public void DesktopMoveConvertsPhysicalScreenCoordinatesIncludingNegativeOrigins()
    {
        var native = new Native { DesktopOrigin = new(-1920, -200) };
        var presenter = new WindowsWidgetWindowPresentation(native);
        presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus)); native.Moves.Clear();
        presenter.MoveWindowScreen(42, -1200, 300);
        Assert.Equal((42, 720, 500), Assert.Single(native.Moves));
        Assert.Equal((-1200, 300), (native.Bounds(42).Left, native.Bounds(42).Top));
    }

    [Theory]
    [InlineData(0x96080000L)]
    [InlineData(0x92080000L)]
    public void InitialAttachAndReattachClearSiblingClippingReintroducedDuringParentChange(long originalStyle)
    {
        var native = new Native(); native.WindowStyles[42] = originalStyle;
        native.OnParentChanged = (window, parent) =>
        {
            if (parent == 100) native.WindowStyles[window] |= 0x04800000; // WPF refreshes clipping and another style during SetParent.
        };
        var presenter = new WindowsWidgetWindowPresentation(native);
        var desktop = WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus);
        presenter.Apply(42, desktop);
        Assert.Equal(0x52880000, native.WindowStyles[42]);
        Assert.Equal(new nint[] { 42, 42 }, native.StyleWrites);
        presenter.Apply(42, new(WidgetWindowLayer.Topmost, false, true));
        Assert.Equal(originalStyle | 0x00800000, native.WindowStyles[42]);
        presenter.Apply(42, desktop);
        Assert.Equal(0x52880000, native.WindowStyles[42]);
        presenter.Release(42);
        Assert.Equal(originalStyle | 0x00800000, native.WindowStyles[42]);
        Assert.All(native.StyleWrites, window => Assert.Equal(42, window));
    }

    [Fact]
    public void MissingDesktopDoesNotSilentlyOverlayIconsOrMutateTheWidget()
    {
        var native = new Native { HostAvailable = false };
        Assert.Throws<InvalidOperationException>(() => new WindowsWidgetWindowPresentation(native).Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus)));
        Assert.Empty(native.Positions); Assert.Empty(native.ParentChanges); Assert.Empty(native.Writes); Assert.Empty(native.StyleWrites);
    }

    [Fact]
    public void DifferentDpiContextsAreRejectedBeforeReparentingCanResetTheProcess()
    {
        var native = new Native { DpiMatches = false };
        Assert.Throws<InvalidOperationException>(() => new WindowsWidgetWindowPresentation(native).Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus)));
        Assert.Empty(native.ParentChanges); Assert.Empty(native.StyleWrites); Assert.Empty(native.Positions);
    }

    [Fact]
    public void ZeroWindowDoesNotReadOrMutateNativeState()
    {
        var native = new Native { Failure = new Win32Exception(5) };
        new WindowsWidgetWindowPresentation(native).Apply(0, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        Assert.Empty(native.Writes); Assert.Empty(native.Positions);
    }

    [Fact]
    public void NativeFailureIsReportedInsteadOfSilentlyClaimingPassThrough()
    {
        var native = new Native { Failure = new Win32Exception(5) };
        Assert.Throws<Win32Exception>(() => new WindowsWidgetWindowPresentation(native).Apply(42, new(WidgetWindowLayer.Topmost, true, false)));
    }

    [Fact]
    public void ModifierReadRequiresControlAndAltAndExcludesWindowsChords()
    {
        var native = new Native(); var presentation = new WindowsWidgetWindowPresentation(native);
        Assert.False(presentation.IsDragModifierDown());
        native.Keys.Add(0x11); Assert.False(presentation.IsDragModifierDown());
        native.Keys.Add(0x12); Assert.True(presentation.IsDragModifierDown());
        native.Keys.Add(0x5B); Assert.False(presentation.IsDragModifierDown());
        native.Keys.Remove(0x5B); native.Keys.Add(0x5C); Assert.False(presentation.IsDragModifierDown());
        Assert.Empty(native.Positions); Assert.Empty(native.Writes);
    }

    [Fact]
    public void PrimaryButtonPollingReadsOnlyButtonStateWithoutChangingWindowsOrCapture()
    {
        var native = new Native(); var presenter = new WindowsWidgetWindowPresentation(native);
        Assert.False(presenter.IsPrimaryButtonDown());
        native.Keys.Add(0x01); Assert.True(presenter.IsPrimaryButtonDown());
        native.Keys.Clear(); Assert.False(presenter.IsPrimaryButtonDown());
        Assert.Empty(native.Positions); Assert.Empty(native.Writes); Assert.Empty(native.ParentChanges);
        Assert.Empty(native.FocusRestores); Assert.Equal(0, native.FocusClears);
    }

    [Fact]
    public void IdleMouseActivationAndHitTestsDoNotStealFocusOrCaptureClicks()
    {
        var presentation = new WindowsWidgetWindowPresentation(new Native());
        var state = WidgetWindowPolicy.ForKind(DesktopWidgetKind.Timer); var handled = false;
        Assert.Equal(3, presentation.ProcessMessage(42, 0x21, 0, state, ref handled)); Assert.True(handled);
        handled = false;
        Assert.Equal(-1, presentation.ProcessMessage(42, 0x84, 0, state, ref handled)); Assert.True(handled);
        handled = false;
        Assert.Equal(0, presentation.ProcessMessage(42, 0x21, 0, state with { AllowActivation = true }, ref handled)); Assert.False(handled);
        Assert.Equal(0, presentation.ProcessMessage(42, 0x84, 0, state with { ClickThrough = false }, ref handled)); Assert.False(handled);
    }

    [Fact]
    public void DesktopStyleHookRejectsSiblingClipResetAndPreservesOtherBitsAndHandling()
    {
        var native = new Native(); var presenter = new WindowsWidgetWindowPresentation(native);
        var desktop = WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus);
        presenter.Apply(42, desktop); native.Positions.Clear(); native.StyleWrites.Clear(); native.ParentChanges.Clear();
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<WidgetWindowStyleChange>());
        try
        {
            foreach (var initialHandled in new[] { false, true })
            {
                Marshal.StructureToPtr(new WidgetWindowStyleChange { OldStyle = 0x52080000, NewStyle = 0x56880000 }, pointer, false);
                var handled = initialHandled;
                Assert.Equal(0, presenter.ProcessMessage(42, 0x7C, -16, pointer, desktop, ref handled));
                var styles = Marshal.PtrToStructure<WidgetWindowStyleChange>(pointer);
                Assert.Equal(0x52080000U, styles.OldStyle); Assert.Equal(0x52880000U, styles.NewStyle);
                Assert.Equal(initialHandled, handled);
            }
            Assert.Empty(native.Positions); Assert.Empty(native.StyleWrites); Assert.Empty(native.ParentChanges);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    [Fact]
    public void DesktopStyleHookDoesNotInterpretExtendedStylesAsOrdinaryStyles()
    {
        var native = new Native(); var presenter = new WindowsWidgetWindowPresentation(native);
        var desktop = WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus);
        presenter.Apply(42, desktop);
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<WidgetWindowStyleChange>());
        try
        {
            Marshal.StructureToPtr(new WidgetWindowStyleChange { OldStyle = 0x8080080, NewStyle = 0xC080080 }, pointer, false);
            var handled = false;
            presenter.ProcessMessage(42, 0x7C, -20, pointer, desktop, ref handled);
            var styles = Marshal.PtrToStructure<WidgetWindowStyleChange>(pointer);
            Assert.Equal(0x8080080U, styles.OldStyle); Assert.Equal(0xC080080U, styles.NewStyle); Assert.False(handled);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    [Theory]
    [InlineData(WidgetWindowLayer.Topmost, true, true)]
    [InlineData(WidgetWindowLayer.Desktop, false, true)]
    [InlineData(WidgetWindowLayer.Desktop, true, false)]
    public void StyleHookAllowsSiblingClippingOutsideAnAttachedDesktopWindow(WidgetWindowLayer layer, bool attached, bool stillParented)
    {
        var native = new Native(); var presenter = new WindowsWidgetWindowPresentation(native);
        if (attached) presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        if (!stillParented) native.Parents[42] = 0;
        var state = new WidgetWindowPresentation(layer, false, layer == WidgetWindowLayer.Topmost);
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<WidgetWindowStyleChange>());
        try
        {
            Marshal.StructureToPtr(new WidgetWindowStyleChange { OldStyle = 0x52080000, NewStyle = 0x96880000 }, pointer, false);
            var handled = false;
            presenter.ProcessMessage(42, 0x7C, -16, pointer, state, ref handled);
            var styles = Marshal.PtrToStructure<WidgetWindowStyleChange>(pointer);
            Assert.Equal(0x52080000U, styles.OldStyle); Assert.Equal(0x96880000U, styles.NewStyle); Assert.False(handled);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    [Fact]
    public void NewMessageOverloadPreservesImplementationsOfTheOriginalMessageContract()
    {
        var legacy = new LegacyPresentation(); IWidgetWindowPresentation presenter = legacy;
        var handled = false;
        Assert.Equal(123, presenter.ProcessMessage(42, 0x21, 55, 66, WidgetWindowPolicy.ForKind(DesktopWidgetKind.Timer), ref handled));
        Assert.Equal(1, legacy.Calls); Assert.False(handled);
    }

    [Theory]
    [InlineData(0U, 200, 0x10U)]
    [InlineData(0x4U, -1, 0x14U)]
    public void DesktopReorderHookPreservesGeometryAndNoZOrderMoves(uint flags, int after, uint expectedFlags)
    {
        var native = new Native();
        var service = new WindowsWidgetWindowPresentation(native);
        service.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus)); native.Positions.Clear(); native.Writes.Clear();
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<WidgetWindowPosition>());
        try
        {
            Marshal.StructureToPtr(new WidgetWindowPosition { Window = 42, InsertAfter = -1, X = 18, Y = 27, Width = 360, Height = 190, Flags = flags }, pointer, false);
            var handled = false;
            service.ProcessMessage(42, 0x46, pointer, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus), ref handled);
            var actual = Marshal.PtrToStructure<WidgetWindowPosition>(pointer);
            Assert.False(handled); Assert.Equal(flags == 0 ? 101 : after, actual.InsertAfter); Assert.Equal(expectedFlags, actual.Flags);
            Assert.Equal((18, 27, 360, 190), (actual.X, actual.Y, actual.Width, actual.Height));
            Assert.Empty(native.Positions); Assert.Empty(native.Writes);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    [Fact]
    public void UnattachedDesktopReorderDoesNotUseAForeignTopLevelAnchor()
    {
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<WidgetWindowPosition>());
        try
        {
            Marshal.StructureToPtr(new WidgetWindowPosition { InsertAfter = -2 }, pointer, false);
            var handled = false;
            new WindowsWidgetWindowPresentation(new Native()).ProcessMessage(42, 0x46, pointer, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus), ref handled);
            Assert.Equal(-2, Marshal.PtrToStructure<WidgetWindowPosition>(pointer).InsertAfter);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    [Theory]
    [InlineData(1, 25U, true, "Progman", true, true)]
    [InlineData(2, 25U, true, "WorkerW", true, true)]
    [InlineData(2, 26U, true, "WorkerW", true, false)]
    [InlineData(2, 25U, false, "WorkerW", true, false)]
    [InlineData(2, 25U, true, "WorkerW", false, false)]
    [InlineData(2, 25U, true, "OtherWindow", true, false)]
    [InlineData(0, 25U, true, "Progman", true, false)]
    public void DesktopSurfaceProbeAcceptsOnlyVisibleIconHostsFromTheShellProcess(int handle, uint process, bool visible, string className, bool hasIconView, bool expected)
    {
        Assert.Equal(expected, new DesktopShellSurface(handle, process, visible, className, hasIconView).IsDesktopSurface(25));
    }

    [Fact]
    public void CapturingForegroundDoesNotActivateOrMoveAnything()
    {
        var native = new Native { Foreground = 77 };
        Assert.Equal(77, new WindowsWidgetWindowPresentation(native).CaptureForegroundWindow());
        Assert.Empty(native.FocusRestores); Assert.Equal(0, native.FocusClears); Assert.Empty(native.Positions);
    }

    [Fact]
    public void AdjustmentCompletionRestoresTheVisiblePreviousWindowOnlyWhileWidgetOwnsFocus()
    {
        var native = new Native { Foreground = 42 }; native.VisibleWindows.Add(77);
        new WindowsWidgetWindowPresentation(native).RestoreForegroundWindow(42, 77);
        Assert.Equal(77, Assert.Single(native.FocusRestores)); Assert.Equal(0, native.FocusClears);
    }

    [Theory]
    [InlineData(0, 77)]
    [InlineData(42, 77)]
    public void ANewForegroundWindowIsNeverReplacedOrDeactivated(int owned, int previous)
    {
        var native = new Native { Foreground = 88 }; native.VisibleWindows.Add(previous);
        new WindowsWidgetWindowPresentation(native).RestoreForegroundWindow(owned, previous);
        Assert.Empty(native.FocusRestores); Assert.Equal(0, native.FocusClears);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(42)]
    [InlineData(77)]
    public void MissingSameOrHiddenPreviousWindowReleasesOnlyTheStillActiveWidget(int previous)
    {
        var native = new Native { Foreground = 42 };
        new WindowsWidgetWindowPresentation(native).RestoreForegroundWindow(42, previous);
        Assert.Empty(native.FocusRestores); Assert.Equal(1, native.FocusClears);
    }

    [Fact]
    public void RejectedForegroundRestorationStillReleasesWidgetKeyboardFocus()
    {
        var native = new Native { Foreground = 42, RestoreAccepted = false }; native.VisibleWindows.Add(77);
        new WindowsWidgetWindowPresentation(native).RestoreForegroundWindow(42, 77);
        Assert.Equal(77, Assert.Single(native.FocusRestores)); Assert.Equal(1, native.FocusClears);
    }

    [Fact]
    public void RejectedRestorationCannotClearAWindowTheUserSwitchedToDuringTheCall()
    {
        var native = new Native { Foreground = 42, RestoreAccepted = false }; native.VisibleWindows.Add(77);
        native.OnRestore = () => native.Foreground = 88;
        new WindowsWidgetWindowPresentation(native).RestoreForegroundWindow(42, 77);
        Assert.Equal(77, Assert.Single(native.FocusRestores)); Assert.Equal(0, native.FocusClears);
    }

    [Fact]
    public void FocusIsRecheckedAfterPreviousWindowVisibilityValidation()
    {
        var native = new Native { Foreground = 42 }; native.VisibleWindows.Add(77);
        native.OnVisibilityRead = () => native.Foreground = 88;
        new WindowsWidgetWindowPresentation(native).RestoreForegroundWindow(42, 77);
        Assert.Empty(native.FocusRestores); Assert.Equal(0, native.FocusClears);
    }

    [Fact]
    public void SettingsDetachRestoresPopupBitsAndPreservesPhysicalBounds()
    {
        var native = new Native { DesktopOrigin = new(-1920, -200) };
        native.WindowStyles[42] = 0x90000000;
        native.ScreenBounds[42] = new() { Left = -1200, Top = 300, Right = -840, Bottom = 570 };
        var presenter = new WindowsWidgetWindowPresentation(native);
        presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        presenter.Apply(42, new(WidgetWindowLayer.Topmost, false, true));
        Assert.Equal(new[] { ((nint)42, (nint)100), ((nint)42, (nint)0) }, native.ParentChanges);
        Assert.Equal(0x90000000, native.WindowStyles[42]);
        Assert.Equal((-1200, 300), (native.Bounds(42).Left, native.Bounds(42).Top));
        Assert.Equal((42, -1, 0x33U), native.Positions.Last());
    }

    [Fact]
    public void RepeatedDesktopApplyDoesNotReparentOrMoveAgain()
    {
        var native = new Native(); var presenter = new WindowsWidgetWindowPresentation(native);
        presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        native.ParentChanges.Clear(); native.Moves.Clear();
        presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        Assert.Empty(native.ParentChanges); Assert.Empty(native.Moves);
        Assert.All(native.Positions, call => Assert.Equal(42, call.Window));
    }

    [Theory]
    [InlineData(0x96080000L)]
    [InlineData(0x92080000L)]
    public void SettingsDetachRestoresTheOriginalSiblingClippingChoiceAndPreservesOtherChanges(long originalStyle)
    {
        var native = new Native(); native.WindowStyles[42] = originalStyle;
        var presenter = new WindowsWidgetWindowPresentation(native);
        presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        Assert.Equal(0, native.WindowStyles[42] & 0x04000000);
        native.WindowStyles[42] |= 0x00800000; // A separate style change must survive the attachment's restoration.
        presenter.Apply(42, new(WidgetWindowLayer.Topmost, false, true));
        Assert.Equal(originalStyle | 0x00800000, native.WindowStyles[42]);
        Assert.Equal(0, native.Parent(42));
        Assert.All(native.StyleWrites, window => Assert.Equal(42, window));
    }

    [Theory]
    [InlineData(0x96080000L)]
    [InlineData(0x92080000L)]
    public void RepeatedDesktopApplyRepairsSiblingClippingWithoutRecapturingTheOriginalChoice(long originalStyle)
    {
        var native = new Native(); native.WindowStyles[42] = originalStyle;
        var presenter = new WindowsWidgetWindowPresentation(native);
        presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        native.WindowStyles[42] |= 0x04000000;
        native.ParentChanges.Clear(); native.Moves.Clear(); native.StyleWrites.Clear();
        presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        Assert.Equal(0, native.WindowStyles[42] & 0x04000000);
        Assert.Equal(42, Assert.Single(native.StyleWrites));
        Assert.Empty(native.ParentChanges); Assert.Empty(native.Moves);
        presenter.Release(42);
        Assert.Equal(originalStyle, native.WindowStyles[42]);
    }

    [Theory]
    [InlineData(0x96080000L)]
    [InlineData(0x92080000L)]
    public void ParentFailureRestoresTheOriginalStyleAndReportsTheFailure(long originalStyle)
    {
        var native = new Native { RejectDesktopParent = true }; native.WindowStyles[42] = originalStyle;
        Assert.Throws<Win32Exception>(() => new WindowsWidgetWindowPresentation(native).Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus)));
        Assert.Equal(originalStyle, native.WindowStyles[42]); Assert.Equal(0, native.Parent(42));
        Assert.Empty(native.Positions);
        Assert.All(native.StyleWrites, window => Assert.Equal(42, window));
    }

    [Theory]
    [InlineData(0x96080000L)]
    [InlineData(0x92080000L)]
    public void MoveFailureAfterParentingRollsBackTheOriginalSiblingClippingAndScreenBounds(long originalStyle)
    {
        var native = new Native { MovesToReject = 1 }; native.WindowStyles[42] = originalStyle;
        native.ScreenBounds[42] = new() { Left = -1200, Top = 230, Right = -840, Bottom = 500 };
        Assert.Throws<Win32Exception>(() => new WindowsWidgetWindowPresentation(native).Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus)));
        Assert.Equal(originalStyle, native.WindowStyles[42]); Assert.Equal(0, native.Parent(42));
        Assert.Equal((-1200, 230), (native.Bounds(42).Left, native.Bounds(42).Top));
        Assert.Equal(new[] { ((nint)42, (nint)100), ((nint)42, (nint)0) }, native.ParentChanges);
        Assert.Empty(native.Positions);
        Assert.All(native.StyleWrites, window => Assert.Equal(42, window));
    }

    [Fact]
    public void ReleaseDetachesTheOwnedWindowAndClearsAttachmentState()
    {
        var native = new Native(); var presenter = new WindowsWidgetWindowPresentation(native);
        presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        presenter.Release(42); native.ParentChanges.Clear();
        presenter.Release(42);
        Assert.Equal(0, native.Parent(42)); Assert.Empty(native.ParentChanges);
        presenter.MoveWindowScreen(42, -700, 200);
        Assert.Equal((42, -700, 200), native.Moves.Last());
    }

    [Fact]
    public void ReleaseOfDestroyedWidgetDoesNotTouchAnUnrelatedWindow()
    {
        var native = new Native(); var presenter = new WindowsWidgetWindowPresentation(native);
        presenter.Apply(42, WidgetWindowPolicy.ForKind(DesktopWidgetKind.SystemStatus));
        native.Closed.Add(42); native.ParentChanges.Clear();
        presenter.Release(42);
        Assert.Empty(native.ParentChanges);
    }

    private sealed class LegacyPresentation : IWidgetWindowPresentation
    {
        public int Calls { get; private set; }
        public void Apply(nint window, WidgetWindowPresentation presentation) { }
        public bool IsDragModifierDown() => false;
        public nint ProcessMessage(nint window, int message, nint lParam, WidgetWindowPresentation presentation, ref bool handled)
        { Calls++; return 123; }
    }

    private sealed class Native : IWidgetWindowNative
    {
        public Dictionary<nint, long> Styles { get; } = [];
        public Dictionary<nint, long> WindowStyles { get; } = [];
        public Dictionary<nint, nint> Parents { get; } = [];
        public Dictionary<nint, WidgetWindowBounds> ScreenBounds { get; } = [];
        public List<(nint Window, nint Parent)> ParentChanges { get; } = [];
        public List<(nint Window, int X, int Y)> Moves { get; } = [];
        public List<nint> StyleWrites { get; } = [];
        public bool HostAvailable { get; init; } = true;
        public bool DpiMatches { get; init; } = true;
        public bool RejectDesktopParent { get; init; }
        public int MovesToReject { get; set; }
        public Action<nint, nint>? OnParentChanged { get; set; }
        public WidgetWindowPoint DesktopOrigin { get; init; } = new(0, 0);
        public HashSet<int> Keys { get; } = [];
        public HashSet<nint> Closed { get; } = [];
        public HashSet<nint> VisibleWindows { get; } = [];
        public List<nint> FocusRestores { get; } = [];
        public int FocusClears { get; private set; }
        public nint Foreground { get; set; }
        public bool RestoreAccepted { get; init; } = true;
        public Action? OnRestore { get; set; }
        public Action? OnVisibilityRead { get; set; }
        public List<(nint Window, nint After, uint Flags)> Positions { get; } = [];
        public List<nint> Writes { get; } = [];
        public Exception? Failure { get; init; }
        public long ReadStyle(nint window) => WindowStyles.GetValueOrDefault(window);
        public void WriteStyle(nint window, long style) { WindowStyles[window] = style; StyleWrites.Add(window); }
        public DesktopWidgetHost? DesktopHost() => HostAvailable ? new(100, 101) : null;
        public bool SameDpiContext(nint window, nint parent) => DpiMatches;
        public nint Parent(nint window) => Parents.GetValueOrDefault(window);
        public void ChangeParent(nint window, nint parent)
        {
            if (RejectDesktopParent && parent == 100) throw new Win32Exception(5);
            Parents[window] = parent; ParentChanges.Add((window, parent));
            OnParentChanged?.Invoke(window, parent);
        }
        public WidgetWindowBounds Bounds(nint window) => ScreenBounds.GetValueOrDefault(window, new() { Left = 50, Top = 100, Right = 410, Bottom = 370 });
        public WidgetWindowPoint ScreenToClient(nint parent, int x, int y) => new(x - DesktopOrigin.X, y - DesktopOrigin.Y);
        public void Move(nint window, int x, int y)
        {
            if (MovesToReject > 0) { MovesToReject--; throw new Win32Exception(5); }
            Moves.Add((window, x, y)); var bounds = Bounds(window);
            var sx = x + (Parent(window) == 100 ? DesktopOrigin.X : 0);
            var sy = y + (Parent(window) == 100 ? DesktopOrigin.Y : 0);
            ScreenBounds[window] = new() { Left = sx, Top = sy, Right = sx + bounds.Right - bounds.Left, Bottom = sy + bounds.Bottom - bounds.Top };
        }
        public bool Exists(nint window) => !Closed.Contains(window);
        public long ReadExtendedStyle(nint window) { if (Failure is not null) throw Failure; if (Closed.Contains(window)) throw new Win32Exception(1400); return Styles.GetValueOrDefault(window); }
        public void WriteExtendedStyle(nint window, long style) { Styles[window] = style; Writes.Add(window); }
        public void Position(nint window, nint insertAfter, uint flags) => Positions.Add((window, insertAfter, flags));
        public bool IsKeyDown(int virtualKey) => Keys.Contains(virtualKey);
        public nint ForegroundWindow() => Foreground;
        public bool IsVisibleWindow(nint window) { OnVisibilityRead?.Invoke(); return VisibleWindows.Contains(window); }
        public bool RestoreForeground(nint window) { FocusRestores.Add(window); OnRestore?.Invoke(); return RestoreAccepted; }
        public void ClearActiveWindow() => FocusClears++;
    }
}
