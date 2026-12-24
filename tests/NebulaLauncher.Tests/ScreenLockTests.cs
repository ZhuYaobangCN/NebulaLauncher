using System.Text.Json;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Interop;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class ScreenLockTests
{
    [Fact]
    public void ActivityOnlyWarnsTheCurrentLockAndDoesNotStartAnIdleWarning()
    {
        var input = new FixtureInput(); var overlay = new FixturePresentation();
        var service = new ScreenLockService(input, overlay, new ShortcutUnlockVerifier());
        var notifications = new List<long>(); service.ActivityDetected += notifications.Add;
        input.ReportActivity(); Assert.Empty(notifications);
        service.Lock(); Assert.Equal(0, overlay.Warnings);
        input.ReportActivity(); var generation = Assert.Single(notifications);
        Assert.Equal(0, overlay.Warnings); // A hook notification must not render on its thread.
        service.NotifyActivity(generation); Assert.Equal(1, overlay.Warnings);
        service.Release(); service.NotifyActivity(generation); Assert.Equal(1, overlay.Warnings);
        service.Lock(); service.NotifyActivity(generation); Assert.Equal(1, overlay.Warnings);
        input.ReportActivity(); service.NotifyActivity(notifications[^1]); Assert.Equal(2, overlay.Warnings);
        service.Dispose(); input.ReportActivity(); service.NotifyActivity(notifications[^1]);
        Assert.Equal(2, notifications.Count); Assert.Equal(2, overlay.Warnings);
    }

    [Fact]
    public void WarningPresentationFailureReleasesProtection()
    {
        var input = new FixtureInput(); var overlay = new FixturePresentation { FailWarning = true };
        using var service = new ScreenLockService(input, overlay, new ShortcutUnlockVerifier());
        var faults = new List<string>(); service.Faulted += faults.Add;
        service.Lock(); service.NotifyActivity(service.Generation);
        Assert.False(service.IsLocked); Assert.False(input.Active); Assert.False(overlay.Visible); Assert.Single(faults);
    }

    [Fact]
    public void InputActivityIgnoresPointerMotionAndInitialChordRelease()
    {
        var filter = new ScreenLockInputFilter([0xA2, 0xA0, 0x4C, 1u]);
        Assert.False(filter.Keyboard(0x4C, true).ReportActivity);
        foreach (var key in new uint[] { 0x4C, 0xA0, 0xA2 }) Assert.False(filter.Keyboard(key, false).ReportActivity);
        Assert.False(filter.Mouse(0x0202).ReportActivity);
        for (var i = 0; i < 1000; i++)
        { var movement = filter.Mouse(0x0200); Assert.False(movement.ReportActivity); Assert.False(movement.Suppress); }
        foreach (var message in new uint[] { 0x0201, 0x0202, 0x020A, 0x020B, 0x020E })
        { var mouse = filter.Mouse(message); Assert.True(mouse.ReportActivity); Assert.True(mouse.Suppress); }
        Assert.True(filter.Keyboard(0x41, true).ReportActivity); Assert.True(filter.Keyboard(0x41, true).ReportActivity);
        Assert.True(filter.Keyboard(0x41, false).ReportActivity);
        filter.Keyboard(0xA2, true); filter.Keyboard(0xA0, true);
        var unlock = filter.Keyboard(0x4C, true); Assert.True(unlock.RequestUnlock); Assert.False(unlock.ReportActivity);
    }

    [Fact]
    public void ActivityGateSamplesFloodsAndResetsForANewLock()
    {
        var gate = new ScreenLockActivityGate(); var reports = 0;
        Parallel.For(0, 64, _ => { if (gate.TryReport(1000)) Interlocked.Increment(ref reports); });
        Assert.Equal(1, reports); Assert.False(gate.TryReport(1079)); Assert.True(gate.TryReport(1080));
        gate.Reset(); Assert.True(gate.TryReport(1081)); Assert.False(gate.TryReport(1082));
    }

    [Fact]
    public async Task ToggleLifecycleProtectsInputShowsOverlayAndReleasesBoth()
    {
        var input = new FixtureInput(); var overlay = new FixturePresentation();
        using var service = new ScreenLockService(input, overlay, new ShortcutUnlockVerifier());
        Assert.True(service.Lock().Success); Assert.True(service.IsLocked);
        service.Lock(); Assert.Equal(1, input.Starts); Assert.Equal(1, overlay.Shows);
        var result = await service.UnlockAsync();
        Assert.True(result.Success); Assert.False(service.IsLocked); Assert.False(input.Active); Assert.False(overlay.Visible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedActivationRollsBackInputAndEveryOverlay(bool failInput)
    {
        var input = new FixtureInput { Fail = failInput }; var overlay = new FixturePresentation { Fail = !failInput };
        using var service = new ScreenLockService(input, overlay, new ShortcutUnlockVerifier());
        Assert.False(service.Lock().Success); Assert.False(service.IsLocked);
        Assert.False(input.Active); Assert.False(overlay.Visible);
    }

    [Fact]
    public async Task CredentialVerifierCanRejectWithoutReleasingLock()
    {
        var input = new FixtureInput(); var overlay = new FixturePresentation();
        var verifier = new FixtureVerifier { Verify = request => Task.FromResult(new UnlockDecision(request.Credential == "fixture-credential")) };
        using var service = new ScreenLockService(input, overlay, verifier);
        service.Lock();
        Assert.False((await service.UnlockAsync()).Success); Assert.True(input.Active); Assert.True(overlay.Visible);
        Assert.True((await service.UnlockAsync(new("fixture-credential"))).Success); Assert.False(input.Active);
    }

    [Fact]
    public async Task DuplicateAndLateVerificationNeverReleaseANewLock()
    {
        var pending = new TaskCompletionSource<UnlockDecision>();
        var verifier = new FixtureVerifier { Verify = _ => pending.Task };
        using var service = new ScreenLockService(new FixtureInput(), new FixturePresentation(), verifier);
        service.Lock(); var oldGeneration = service.Generation;
        var first = service.UnlockAsync();
        Assert.False((await service.UnlockAsync()).Success); Assert.Equal(1, verifier.Requests);
        service.Release(); service.Lock(); Assert.NotEqual(oldGeneration, service.Generation);
        pending.SetResult(new(true)); await first;
        Assert.True(service.IsLocked); Assert.False(service.IsUnlocking);
    }

    [Fact]
    public async Task VerifierFailureKeepsLockAndDisposalAlwaysReleases()
    {
        var input = new FixtureInput(); var overlay = new FixturePresentation();
        var service = new ScreenLockService(input, overlay, new FixtureVerifier { Verify = _ => throw new IOException("fixture") });
        service.Lock(); Assert.False((await service.UnlockAsync()).Success); Assert.True(service.IsLocked);
        service.Dispose(); service.Dispose();
        Assert.False(input.Active); Assert.False(overlay.Visible); Assert.True(input.Disposed); Assert.True(overlay.Disposed);
        Assert.False(service.Lock().Success);
    }

    [Theory]
    [InlineData(0xA2u, 0xA0u)]
    [InlineData(0xA3u, 0xA1u)]
    public void OnlyFreshControlShiftLRequestsUnlock(uint control, uint shift)
    {
        var filter = new ScreenLockInputFilter();
        Assert.True(filter.Keyboard(control, true).Suppress); filter.Keyboard(shift, true);
        var action = filter.Keyboard(0x4C, true);
        Assert.True(action.Suppress); Assert.True(action.RequestUnlock);
        Assert.False(filter.Keyboard(0x4C, true).RequestUnlock); // Auto-repeat.
        filter.Keyboard(0x4C, false); filter.Keyboard(0xA4, true);
        Assert.False(filter.Keyboard(0x4C, true).RequestUnlock); // Extra Alt modifier.
    }

    [Fact]
    public void InitialChordDoesNotImmediatelyUnlockAndReleasesCannotStick()
    {
        var filter = new ScreenLockInputFilter([0xA2, 0xA0, 0x4C]);
        Assert.False(filter.Keyboard(0x4C, true).RequestUnlock);
        Assert.False(filter.Keyboard(0x4C, false).Suppress);
        Assert.False(filter.Keyboard(0xA2, false).Suppress); Assert.False(filter.Keyboard(0xA0, false).Suppress);
        Assert.False(filter.Keyboard(0x4C, true).RequestUnlock);
        filter.Keyboard(0x4C, false); filter.Keyboard(0xA2, true); filter.Keyboard(0xA0, true);
        Assert.True(filter.Keyboard(0x4C, true).RequestUnlock);
    }

    [Fact]
    public void BothModifierSidesAreTrackedIndependentlyAndOtherKeysStayBlocked()
    {
        var filter = new ScreenLockInputFilter();
        filter.Keyboard(0xA2, true); filter.Keyboard(0xA3, true); filter.Keyboard(0xA2, false); filter.Keyboard(0xA0, true);
        Assert.True(filter.Keyboard(0x4C, true).RequestUnlock);
        Assert.True(filter.Keyboard(0x5B, true).Suppress); Assert.True(filter.Keyboard(0x09, true).Suppress);
        Assert.True(filter.Keyboard(0x41, true).Suppress); Assert.True(filter.Keyboard(0x41, false).Suppress);
    }

    [Fact]
    public void MouseAllowsMovementAndInitialReleasesButBlocksButtonsAndWheels()
    {
        var filter = new ScreenLockInputFilter([1u]);
        Assert.False(filter.SuppressMouse(0x0200)); Assert.False(filter.SuppressMouse(0x0202));
        foreach (var message in new uint[] { 0x0201, 0x0202, 0x0203, 0x0204, 0x0205, 0x0207, 0x0208, 0x020A, 0x020B, 0x020C, 0x020E })
            Assert.True(filter.SuppressMouse(message));
    }

    [Fact]
    public void UnlockChordCannotRepeatOrLeakAfterTheOverlayCloses()
    {
        var filter = new ScreenLockInputFilter();
        filter.Keyboard(0xA2, true); filter.Keyboard(0xA0, true); filter.Keyboard(0x4C, true);
        Assert.True(filter.SuppressDuringRelease(0x4C, true));
        Assert.False(filter.SuppressDuringRelease(0x41, true)); // New ordinary typing is already allowed.
        Assert.True(filter.SuppressDuringRelease(0x4C, false));
        Assert.True(filter.SuppressDuringRelease(0x4C, true)); // Repress L while still holding modifiers.
        Assert.True(filter.SuppressDuringRelease(0x4C, false));
        Assert.True(filter.SuppressDuringRelease(0xA2, false)); Assert.True(filter.SuppressDuringRelease(0xA0, false));
        Assert.False(filter.HasBlockedKeys); Assert.False(filter.SuppressDuringRelease(0x4C, true));
    }

    [Fact]
    public async Task SchemaOneRoundTripRestoresNetworkAndKeepsUnknownFields()
    {
        var folder = Path.GetFullPath(Path.Combine("work", "test-fixtures", "lock-data-" + Guid.NewGuid().ToString("N")));
        var store = new SqliteLauncherStore(Path.Combine(folder, "launcher.db")); await store.InitializeAsync();
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""{"ProxyConnection":{"Endpoint":"http://localhost:9097","ProtectedSecret":"encrypted-fixture","FutureConnection":{"Enabled":true}},"TransparencyPercent":20,"FutureSettings":{"Enabled":true}}""")!;
        var customization = JsonSerializer.Deserialize<UserCustomization>("""{"ItemId":"fixture","DisplayName":"原名称","Hidden":true,"NetworkRule":{"Kind":2,"Group":"工作","Selection":"节点 B","FutureRule":{"Enabled":true}},"FutureItem":{"Enabled":true}}""")!;
        await store.SaveSettingsAsync(settings with { TransparencyPercent = 35 });
        await store.SaveCustomizationAsync(customization with { CategoryId = "other", Hidden = false });
        var loadedSettings = (await store.LoadSettingsAsync())!;
        var loadedItem = Assert.Single(await store.LoadCustomizationsAsync());
        Assert.Equal("encrypted-fixture", loadedSettings.ProxyConnection.ProtectedSecret);
        Assert.Equal("节点 B", loadedItem.NetworkRule!.Selection);
        Assert.True(loadedSettings.AdditionalData!["FutureSettings"].GetProperty("Enabled").GetBoolean());
        Assert.True(loadedSettings.ProxyConnection.AdditionalData!["FutureConnection"].GetProperty("Enabled").GetBoolean());
        Assert.True(loadedItem.AdditionalData!["FutureItem"].GetProperty("Enabled").GetBoolean());
        Assert.True(loadedItem.NetworkRule.AdditionalData!["FutureRule"].GetProperty("Enabled").GetBoolean());
        Assert.Equal("原名称", loadedItem.DisplayName); Assert.Equal("other", loadedItem.CategoryId); Assert.False(loadedItem.Hidden);
        Assert.DoesNotContain("AdditionalData", JsonSerializer.Serialize(loadedItem));
        Assert.Null(JsonSerializer.Deserialize<LauncherSettings>("{}")!.AdditionalData);
    }

    private sealed class FixtureVerifier : IUnlockVerifier
    {
        public int Requests { get; private set; }
        public required Func<UnlockAttempt, Task<UnlockDecision>> Verify { get; init; }
        public Task<UnlockDecision> VerifyAsync(UnlockAttempt request, CancellationToken cancellationToken = default)
        { Requests++; return Verify(request); }
    }
    private sealed class FixtureInput : IScreenInputGuard
    {
        public bool Active { get; private set; } public bool Fail { get; init; } public bool Disposed { get; private set; }
        public int Starts { get; private set; }
        public event Action? UnlockRequested { add { } remove { } }
        public event Action? ActivityDetected;
        public event Action<string>? Faulted { add { } remove { } }
        public void Engage() { Active = true; Starts++; if (Fail) throw new IOException("fixture input failure"); }
        public void Release() => Active = false;
        public void Dispose() { Release(); Disposed = true; }
        public void ReportActivity() => ActivityDetected?.Invoke();
    }
    private sealed class FixturePresentation : IScreenLockPresentation
    {
        public bool Visible { get; private set; } public bool Fail { get; init; } public bool FailWarning { get; init; } public bool Disposed { get; private set; }
        public int Shows { get; private set; }
        public int Warnings { get; private set; }
        public event Action<string>? Faulted { add { } remove { } }
        public void Show() { Visible = true; Shows++; if (Fail) throw new IOException("fixture window failure"); }
        public void NotifyActivity() { Warnings++; if (FailWarning) throw new IOException("fixture warning failure"); }
        public void Hide() => Visible = false;
        public void Dispose() { Hide(); Disposed = true; }
    }
}
