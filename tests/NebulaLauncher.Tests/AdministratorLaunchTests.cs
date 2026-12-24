using System.ComponentModel;
using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class AdministratorLaunchTests
{
    [Fact]
    public async Task OneTimeElevationUsesSavedOptionsWithoutPersistingOrSwitchingAnExistingWindow()
    {
        var customization = new UserCustomization("word", "Word 自定义", InputRule: new("english", "English") { ExecutablePath = @"C:\Fixture\word.exe" })
        {
            LaunchOptions = new()
            {
                Arguments = "--saved-profile work", WorkingDirectory = @"C:\Fixture", PreferExistingWindow = true,
                AdditionalData = new() { ["futureLaunch"] = JsonSerializer.SerializeToElement(42) }
            },
            AdditionalData = new() { ["futureItem"] = JsonSerializer.SerializeToElement("preserved") }
        };
        var original = JsonSerializer.Serialize(customization);
        var fixture = new Fixture(customization);
        await fixture.OpenEditorAsync();
        var inputBindings = JsonSerializer.Serialize(fixture.Model.InputBindings);
        fixture.Model.LaunchElevated = false;
        fixture.Model.OverrideLaunchArguments = true;
        fixture.Model.LaunchArguments = "--unsaved-draft";
        fixture.Model.LaunchWorkingDirectory = @"C:\Unsaved";
        Assert.True(fixture.Model.CanRunApplicationAsAdministrator);

        await fixture.Model.RunApplicationAsAdministratorAsync();

        var options = Assert.Single(fixture.Runtime.Preparations).Options;
        Assert.Equal(customization.LaunchOptions with { RunAsAdministrator = true, PreferExistingWindow = false }, options);
        var launched = Assert.Single(fixture.Launcher.Items);
        Assert.True(launched.Target.RunAsAdministrator);
        Assert.Equal("--saved-profile work", launched.Target.Arguments);
        Assert.Equal(@"C:\Fixture", launched.Target.WorkingDirectory);
        Assert.Equal(0, fixture.Runtime.WindowReads);
        Assert.Equal(0, fixture.Runtime.Activations);
        Assert.Equal(0, fixture.CustomizationWrites);
        Assert.Equal(original, JsonSerializer.Serialize(customization));
        Assert.Equal(inputBindings, JsonSerializer.Serialize(fixture.Model.InputBindings));
        Assert.Equal(LauncherStage.Hidden, fixture.Model.Session.Stage);
        Assert.False(fixture.Model.IsApplicationSettingsOpen);
        Assert.Equal(new[] { "word" }, fixture.Model.Settings.RecentApplicationIds);

        fixture.Model.Open();
        Assert.True(fixture.Model.SearchInitial('W'));
        await fixture.Model.ActivateKeyboardSelectionAsync();
        Assert.Equal(customization.LaunchOptions, fixture.Runtime.Preparations.Last().Options);
        Assert.Equal(1, fixture.Runtime.WindowReads);
        Assert.Equal(1, fixture.Runtime.Activations);
        Assert.Single(fixture.Launcher.Items);
        await fixture.OpenEditorAsync();
        Assert.False(fixture.Model.LaunchElevated);
        Assert.True(fixture.Model.PreferExistingWindow);
        Assert.Equal("--saved-profile work", fixture.Model.LaunchArguments);
        Assert.Equal(@"C:\Fixture", fixture.Model.LaunchWorkingDirectory);
        Assert.Equal(0, fixture.CustomizationWrites);
    }

    [Fact]
    public async Task NetworkMismatchRetainsElevationUntilExplicitRecheckSucceeds()
    {
        var fixture = new Fixture(new("word", NetworkRule: new(NetworkConditionKind.ProxyOff)));
        await fixture.OpenEditorAsync();
        await fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.True(fixture.Model.IsLaunchPromptOpen);
        Assert.False(fixture.Model.IsApplicationSettingsOpen);
        Assert.False(fixture.Model.CanRunApplicationAsAdministrator);
        Assert.Empty(fixture.Launcher.Items);
        Assert.Empty(fixture.Model.Settings.RecentApplicationIds);
        await fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.Single(fixture.Runtime.Preparations);
        Assert.Equal(1, fixture.Environment.Reads);

        fixture.Environment.State = fixture.Environment.State with { SystemProxyEnabled = false };
        await fixture.Model.RecheckNetworkAsync();
        Assert.True(Assert.Single(fixture.Launcher.Items).Target.RunAsAdministrator);
        Assert.Equal(2, fixture.Environment.Reads);
        Assert.Equal(0, fixture.Environment.Switches);
        Assert.Equal(0, fixture.Runtime.WindowReads);
        Assert.Equal(0, fixture.CustomizationWrites);
        Assert.Equal(LauncherStage.Hidden, fixture.Model.Session.Stage);
        Assert.Equal(new[] { "word" }, fixture.Model.Settings.RecentApplicationIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledOrHiddenPreparationCannotLaunchOrCloseAReplacementEditor(bool hide)
    {
        var fixture = new Fixture();
        await fixture.OpenEditorAsync();
        fixture.Runtime.PendingPreparation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var activation = fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.True(fixture.Model.IsActivationPanelOpen);
        Assert.False(fixture.Model.IsApplicationSettingsOpen);
        await fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.Single(fixture.Runtime.Preparations);
        if (hide) fixture.Model.Hide();
        else
        {
            fixture.Model.CancelPendingLaunch();
            Assert.True(await fixture.Model.OpenApplicationSettingsAsync(fixture.Model.KeyboardTile!));
        }
        fixture.Runtime.PendingPreparation.SetResult(fixture.Runtime.Prepared(fixture.Runtime.Preparations.Single().Item,
            fixture.Runtime.Preparations.Single().Options));
        await activation;
        Assert.Empty(fixture.Launcher.Items);
        Assert.Empty(fixture.Model.Settings.RecentApplicationIds);
        Assert.Equal(0, fixture.Runtime.WindowReads);
        Assert.Equal(0, fixture.Runtime.Activations);
        Assert.False(fixture.Model.IsActivationPanelOpen);
        Assert.Equal(!hide, fixture.Model.IsApplicationSettingsOpen);
        Assert.Equal(hide ? LauncherStage.Hidden : LauncherStage.Search, fixture.Model.Session.Stage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledOrHiddenNetworkReadCannotLaunchAfterLateSuccess(bool hide)
    {
        var fixture = new Fixture(new("word", NetworkRule: new(NetworkConditionKind.ProxyOff)));
        await fixture.OpenEditorAsync();
        fixture.Environment.PendingRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var activation = fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.True(fixture.Model.IsCheckingNetwork);
        if (hide) fixture.Model.Hide(); else fixture.Model.CancelPendingLaunch();
        fixture.Environment.PendingRead.SetResult(fixture.Environment.State with { SystemProxyEnabled = false });
        await activation;
        Assert.Empty(fixture.Launcher.Items);
        Assert.Empty(fixture.Model.Settings.RecentApplicationIds);
        Assert.False(fixture.Model.IsCheckingNetwork);
        Assert.False(fixture.Model.IsLaunchPromptOpen);
        Assert.False(fixture.Model.IsActivationPanelOpen);
        Assert.Equal(0, fixture.CustomizationWrites);
    }

    [Theory]
    [InlineData("registered")]
    [InlineData("demo")]
    [InlineData("no-runtime")]
    public async Task UnsupportedEntrancesExposeNoElevationAction(string kind)
    {
        var item = Item();
        if (kind == "registered") item = item with { Target = RegisteredApplicationIdentity.CreateTarget("Fixture.Package_123!App") };
        if (kind == "demo") item = item with { IsDemo = true };
        var fixture = new Fixture(item: item, useRuntime: kind != "no-runtime");
        await fixture.OpenEditorAsync();
        Assert.False(fixture.Model.CanRunApplicationAsAdministrator);
        await fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.True(fixture.Model.IsApplicationSettingsOpen);
        Assert.Empty(fixture.Runtime.Preparations);
        Assert.Empty(fixture.Launcher.Items);
        Assert.Empty(fixture.Model.Settings.RecentApplicationIds);
    }

    [Fact]
    public async Task AvailabilityFollowsEditorSavingAndHiddenStateAndRejectedActionsDoNotPrepare()
    {
        var fixture = new Fixture();
        Assert.False(fixture.Model.CanRunApplicationAsAdministrator);
        await fixture.Model.RunApplicationAsAdministratorAsync();
        await fixture.OpenEditorAsync();
        var availability = new List<bool>();
        fixture.Model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.CanRunApplicationAsAdministrator))
                availability.Add(fixture.Model.CanRunApplicationAsAdministrator);
        };
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Model.SaveLayoutAsync = _ => saving.Task;
        var save = fixture.Model.SaveLaunchOptionsAsync();
        Assert.True(fixture.Model.IsSavingLayout);
        Assert.False(fixture.Model.CanRunApplicationAsAdministrator);
        await fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.True(fixture.Model.IsApplicationSettingsOpen);
        Assert.Empty(fixture.Runtime.Preparations);
        saving.SetResult();
        Assert.True(await save);
        Assert.True(fixture.Model.CanRunApplicationAsAdministrator);
        Assert.Contains(false, availability);
        Assert.True(availability.Last());
        fixture.Model.CloseApplicationSettings();
        Assert.False(fixture.Model.CanRunApplicationAsAdministrator);
        Assert.False(availability.Last());
        Assert.True(fixture.Model.OpenSettings());
        await fixture.Model.RunApplicationAsAdministratorAsync();
        fixture.Model.CloseSettings();
        Assert.True(fixture.Model.OpenWidgetLibrary());
        await fixture.Model.RunApplicationAsAdministratorAsync();
        fixture.Model.Hide();
        await fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.False(fixture.Model.CanRunApplicationAsAdministrator);
        Assert.Empty(fixture.Runtime.Preparations);
        Assert.Empty(fixture.Launcher.Items);
    }

    [Fact]
    public async Task UacCancellationDoesNotRecordSuccessAndAllowsRetryInTheSameSearch()
    {
        var fixture = new Fixture();
        fixture.Launcher.Failure = new Win32Exception(1223);
        await fixture.OpenEditorAsync();
        await fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.Equal(1, fixture.Launcher.Attempts);
        Assert.Empty(fixture.Launcher.Items);
        Assert.Empty(fixture.Model.Settings.RecentApplicationIds);
        Assert.Equal(0, fixture.RecentWrites);
        Assert.Equal(LauncherStage.Search, fixture.Model.Session.Stage);
        Assert.Equal('W', fixture.Model.Session.SearchInitial);
        Assert.False(fixture.Model.IsActivationPanelOpen);
        Assert.False(fixture.Model.IsLaunchPromptOpen);
        Assert.False(string.IsNullOrWhiteSpace(fixture.Model.Status));

        fixture.Launcher.Failure = null;
        Assert.True(await fixture.Model.OpenApplicationSettingsAsync(fixture.Model.KeyboardTile!));
        Assert.True(fixture.Model.CanRunApplicationAsAdministrator);
        await fixture.Model.RunApplicationAsAdministratorAsync();
        Assert.True(Assert.Single(fixture.Launcher.Items).Target.RunAsAdministrator);
        Assert.Equal(2, fixture.Launcher.Attempts);
        Assert.Equal(new[] { "word" }, fixture.Model.Settings.RecentApplicationIds);
        Assert.Equal(0, fixture.Runtime.Activations);
        Assert.Equal(0, fixture.CustomizationWrites);
    }

    private static LauncherItem Item() => new("word", "Word", "work", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\word.exe"));

    private sealed class Fixture
    {
        public readonly RecordingRuntime Runtime = new();
        public readonly RecordingLauncher Launcher = new();
        public readonly FixtureNetwork Environment = new();
        public MainViewModel Model { get; }
        public int CustomizationWrites;
        public int RecentWrites;

        public Fixture(UserCustomization? customization = null, LauncherItem? item = null, bool useRuntime = true)
        {
            Model = new(new([new("work", "办公", "#73A6BB")], [item ?? Item()]), new(), new HoneycombLayoutEngine(), Launcher, true,
                customization is null ? [] : [customization], Environment, runtime: useRuntime ? Runtime : null);
            Model.SaveLayoutAsync = _ => { CustomizationWrites++; return Task.CompletedTask; };
            Model.SaveRecentApplications = _ => { RecentWrites++; return Task.CompletedTask; };
        }

        public async Task OpenEditorAsync()
        {
            Model.Open();
            Assert.True(Model.SearchInitial('W'));
            Assert.True(await Model.OpenApplicationSettingsAsync(Model.KeyboardTile!));
        }
    }

    private sealed class RecordingLauncher : IApplicationLauncher
    {
        public readonly List<LauncherItem> Items = [];
        public Exception? Failure;
        public int Attempts;
        public void Launch(LauncherItem item)
        {
            Attempts++;
            if (Failure is { } exception) throw exception;
            Items.Add(item);
        }
    }

    private sealed class RecordingRuntime : IApplicationRuntime
    {
        public readonly List<(LauncherItem Item, AppLaunchOptions Options)> Preparations = [];
        public TaskCompletionSource<PreparedApplication>? PendingPreparation;
        public int WindowReads;
        public int Activations;
        public PreparedApplication Prepared(LauncherItem item, AppLaunchOptions options) => new(item with
        {
            Target = item.Target with
            {
                RunAsAdministrator = options.RunAsAdministrator, Arguments = options.Arguments ?? item.Target.Arguments,
                WorkingDirectory = options.WorkingDirectory ?? item.Target.WorkingDirectory
            }
        }, @"C:\Fixture\word.exe");
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token)
        {
            Preparations.Add((item, options));
            return PendingPreparation?.Task ?? Task.FromResult(Prepared(item, options));
        }
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token)
        {
            WindowReads++;
            return Task.FromResult<IReadOnlyList<ApplicationWindow>>([new("window", "Word fixture window", path, 1)]);
        }
        public bool TryActivate(ApplicationWindow window) { Activations++; return true; }
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class FixtureNetwork : INetworkEnvironment
    {
        public NetworkEnvironmentState State = new(true, false, "rule", []);
        public TaskCompletionSource<NetworkEnvironmentState>? PendingRead;
        public int Reads;
        public int Switches;
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default)
        {
            Reads++;
            return PendingRead?.Task ?? Task.FromResult(State);
        }
        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default)
        {
            Switches++;
            throw new InvalidOperationException("Administrator launch fixtures must not request a proxy change.");
        }
    }
}
