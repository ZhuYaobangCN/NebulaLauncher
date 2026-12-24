using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Input;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Input;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class InputMethodTests
{
    [Fact]
    public void ForegroundPolicySwitchesOnlyMatchingProgramsOnEntryAndHonorsSuspension()
    {
        var input = new InputFixture(); var service = new ApplicationInputService(input);
        service.SetBindings([new("a", @"C:\Apps\a.exe", new("english", "英语"))]);
        service.Enter(new(1, @"c:\apps\A.exe")); service.Enter(new(1, @"C:\Apps\a.exe")); Assert.Equal(1, input.Applied);
        service.Enter(new(2, @"C:\Apps\b.exe")); Assert.Equal(1, input.Applied);
        service.Enter(new(1, @"C:\Apps\a.exe")); Assert.Equal(2, input.Applied);
        service.Suspend(true); service.Enter(new(3, @"C:\Apps\a.exe")); Assert.Equal(2, input.Applied);
        service.Suspend(false); service.Enter(new(3, @"C:\Apps\a.exe")); Assert.Equal(3, input.Applied);
        service.SetBindings([]); service.Enter(new(4, @"C:\Apps\a.exe")); Assert.Equal(3, input.Applied);
    }

    [Fact]
    public void ConflictingAliasesAndControllerFailureDoNotInventDefaults()
    {
        var input = new InputFixture { Fail = true }; var service = new ApplicationInputService(input); var errors = new List<string>(); service.Failed += errors.Add;
        service.SetBindings([new("a", "a.exe", new("english", "英语")), new("b", "a.exe", new("chinese", "中文"))]);
        service.Enter(new(1, "a.exe")); Assert.Equal(0, input.Applied); Assert.Single(errors);
        service.SetBindings([new("a", "a.exe", new("english", "英语"))]);
        service.Enter(new(1, "a.exe")); Assert.Equal(1, input.Applied); Assert.Equal(2, errors.Count);
    }

    [Fact]
    public async Task EditorSavesBothRulesWithoutErasingOverridesAndRejectsUnavailableProfiles()
    {
        var original = JsonSerializer.Deserialize<UserCustomization>("""{"ItemId":"a","DisplayName":"微信","CategoryId":"one","Hidden":false,"NetworkRule":{"Kind":1},"InputRule":{"ProfileId":"english","DisplayName":"英语","ExecutablePath":"C:\\Apps\\a.exe","FutureInput":true},"FutureItem":42}""")!;
        var input = new InputFixture(); var model = Create(input, [original]); UserCustomization? saved = null;
        model.SaveLayoutAsync = values => { saved = values.Single(); return Task.CompletedTask; };
        model.Open(); model.Expand("one"); var tile = model.Tiles.Single(t => t.Id == "a");
        Assert.True(await model.OpenApplicationSettingsAsync(tile)); Assert.False(model.IsSceneInteractive); Assert.False(model.SearchInitial('w'));
        Assert.True(await model.SaveInputRuleAsync()); Assert.Equal(original.NetworkRule, saved!.NetworkRule); Assert.Equal("微信", saved.DisplayName);
        Assert.True(saved.InputRule!.AdditionalData!["FutureInput"].GetBoolean()); Assert.Equal(42, saved.AdditionalData!["FutureItem"].GetInt32());
        model.Network.Condition = NetworkConditionKind.None; Assert.True(await model.Network.SaveRuleAsync()); Assert.NotNull(saved.InputRule); Assert.Null(saved.NetworkRule);
        model.SelectedInputProfile = new("missing", "未安装"); Assert.False(await model.SaveInputRuleAsync());
        model.SelectedInputProfile = model.InputProfiles[0]; Assert.True(await model.SaveInputRuleAsync()); Assert.Null(saved.InputRule);
        model.CloseApplicationSettings(); Assert.True(model.IsSceneInteractive);
    }

    [Fact]
    public async Task LateAutoResolutionKeepsAnExplicitProgramChoice()
    {
        var resolver = new ResolverFixture(); var model = Create(new InputFixture(), [], resolver);
        model.Open(); model.Expand("one"); var opening = model.OpenApplicationSettingsAsync(model.Tiles.Single(t => t.Id == "a"));
        model.InputExecutablePath = @"C:\Apps\chosen.exe";
        resolver.Pending.SetResult(@"C:\Apps\automatic.exe"); Assert.True(await opening);
        Assert.Equal(@"C:\Apps\chosen.exe", model.InputExecutablePath);
    }

    [Fact]
    public async Task FailedSaveAndLateTargetResolutionCannotOverwriteEditorOrLaunch()
    {
        var resolver = new ResolverFixture(); var model = Create(new InputFixture(), [], resolver);
        model.Open(); model.Expand("one"); var tile = model.Tiles.Single(t => t.Id == "a");
        var opening = model.OpenApplicationSettingsAsync(tile); Assert.True(model.IsApplicationSettingsOpen);
        model.Hide(); resolver.Pending.SetResult(@"C:\Apps\late.exe"); Assert.False(await opening); Assert.False(model.IsApplicationSettingsOpen);
        var model2 = Create(new InputFixture(), []); model2.Open(); model2.Expand("one"); await model2.OpenApplicationSettingsAsync(model2.Tiles.Single(t => t.Id == "a"));
        model2.SelectedInputProfile = model2.InputProfiles[1]; model2.InputExecutablePath = @"C:\Apps\a.exe";
        model2.SaveLayoutAsync = _ => throw new IOException("fixture failure"); Assert.False(await model2.SaveInputRuleAsync()); Assert.Empty(model2.InputBindings);
        model2.InputExecutablePath = "C:\\Apps\\bad\0.exe"; Assert.False(await model2.SaveInputRuleAsync()); Assert.Empty(model2.InputBindings);
        model2.InputExecutablePath = @"\relative.exe"; Assert.False(await model2.SaveInputRuleAsync()); Assert.Empty(model2.InputBindings);
    }

    [Fact]
    public async Task ExecutableIdentityResolvesLinksWithoutExecutingTargetsAndRejectsCycles()
    {
        var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "input-links-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var worker = new ShellStaWorker(); var resolver = new WindowsApplicationInputResolver(worker);
        var first = Path.Combine(root, "first.lnk"); var second = Path.Combine(root, "second.lnk");
        await worker.RunAsync(() => { WindowsShortcutInspector.CreateLink(first, new(program)); WindowsShortcutInspector.CreateLink(second, new(first)); return true; });
        var item = new LauncherItem("fixture", "程序", "one", "manual", new(LaunchTargetKind.Shortcut, second));
        Assert.Equal(program, await resolver.ResolveExecutableAsync(item), ignoreCase: true);
        Assert.Null(await resolver.ResolveExecutableAsync(item with { Target = new(LaunchTargetKind.Uri, "steam://rungameid/1") }));
        var cycleA = Path.Combine(root, "cycle-a.lnk"); var cycleB = Path.Combine(root, "cycle-b.lnk");
        // Shell rejects creating a self-referential link; use metadata fixtures for an existing corrupt chain.
        var cyclic = new WindowsApplicationInputResolver(worker, path => new(path == cycleA ? cycleB : cycleA));
        Assert.Null(await cyclic.ResolveExecutableAsync(item with { Target = new(LaunchTargetKind.Shortcut, cycleA) }));
    }

    [Fact]
    public async Task SchemaOneRoundTripPreservesInputRulesAndOtherCustomizations()
    {
        var root = Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "input-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var store = new SqliteLauncherStore(Path.Combine(root, "launcher.db")); await store.InitializeAsync();
        var original = new UserCustomization("a", DisplayName: "微信", CategoryId: "one", Hidden: true, NetworkRule: new(NetworkConditionKind.ProxyOff),
            InputRule: new("english", "英语") { ExecutablePath = @"C:\Apps\a.exe" });
        await store.SaveCustomizationAsync(original); var loaded = Assert.Single(await store.LoadCustomizationsAsync()); Assert.Equal(original, loaded);
    }

    private static MainViewModel Create(InputFixture input, IReadOnlyList<UserCustomization> customizations, IApplicationInputResolver? resolver = null) =>
        new(new([new("one", "分类", "#4488AA")], [new("a", "应用", "one", "manual", new(LaunchTargetKind.Executable, @"C:\Apps\a.exe"))]), new(), new HoneycombLayoutEngine(), new NoLaunch(), true,
            customizations, inputMethods: input, inputResolver: resolver);
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Must not launch"); }
    private sealed class ResolverFixture : IApplicationInputResolver
    { public TaskCompletionSource<string?> Pending = new(); public Task<string?> ResolveExecutableAsync(LauncherItem item, CancellationToken cancellationToken = default) => Pending.Task; }
    internal sealed class InputFixture : IInputMethodController
    {
        public int Applied; public bool Fail;
        public IReadOnlyList<InputMethodProfile> GetProfiles() => [new("english", "英语键盘"), new("chinese", "微软拼音")];
        public IDisposable? BeginLauncherEnglish() => null;
        public bool Apply(ForegroundApplication foreground, string profileId, out string? error) { Applied++; error = Fail ? "fixture rejected" : null; return !Fail; }
    }
}
