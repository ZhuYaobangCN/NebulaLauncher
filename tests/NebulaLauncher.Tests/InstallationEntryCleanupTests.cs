using NebulaLauncher.Infrastructure.Windows.Maintenance;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class InstallationEntryCleanupTests
{
    private static readonly MaintenanceCleanupProof Success = new(true, true, true);

    [Fact]
    public async Task PreservingDataStillRemovesOnlyVerifiedStartupAndStartMenuEntries()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        File.WriteAllText(Path.Combine(root, "launcher.db"), "preserved database");
        var platform = CreatePlatform(root); platform.Startup = Startup(exe, root);
        var owned = platform.Add("owned.lnk", new(exe, Arguments(root), WindowsTaskbarIdentity.CreateApplicationId(root)));
        var other = platform.Add("another-tool.lnk", new(Path.Combine(root, "Other.exe"), "", "Another.Tool"));
        var plan = new OwnedDataCleanup(store).CreatePlan(exe, keepUserData: true);
        var entries = await new InstallationEntryCleanup(store, platform).ExecuteAsync(plan, Success);
        Assert.True(entries.RemovedStartupEntry); Assert.Equal(owned, Assert.Single(entries.RemovedShortcuts));
        Assert.Null(platform.Startup); Assert.False(File.Exists(owned)); Assert.True(File.Exists(other));
        new OwnedDataCleanup(store).Execute(plan, Success);
        Assert.Equal("preserved database", File.ReadAllText(Path.Combine(root, "launcher.db")));
    }

    [Theory]
    [InlineData("target")]
    [InlineData("data-root")]
    [InlineData("extra-argument")]
    public async Task ForeignStartupCommandsArePreserved(string variation)
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var platform = CreatePlatform(root);
        platform.Startup = variation switch
        {
            "target" => Startup(Path.Combine(root, "Other.exe"), root),
            "data-root" => Startup(exe, Path.Combine(root, "foreign-profile")),
            _ => Startup(exe, root) + " --unexpected"
        };
        var expected = platform.Startup;
        var result = await new InstallationEntryCleanup(store, platform).ExecuteAsync(new OwnedDataCleanup(store).CreatePlan(exe, false), Success);
        Assert.False(result.RemovedStartupEntry); Assert.Equal(expected, platform.Startup); Assert.Equal(0, platform.RemoveCalls);
    }

    [Fact]
    public async Task ForeignDataRootTargetOrApplicationIdentityKeepsEveryShortcut()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var platform = CreatePlatform(root); var foreignRoot = Path.Combine(root, "foreign-profile");
        var files = new[]
        {
            platform.Add("foreign-target.lnk", new(Path.Combine(root, "Other.exe"), Arguments(root), WindowsTaskbarIdentity.CreateApplicationId(root))),
            platform.Add("foreign-root.lnk", new(exe, Arguments(foreignRoot), WindowsTaskbarIdentity.CreateApplicationId(foreignRoot))),
            platform.Add("foreign-id.lnk", new(exe, Arguments(root), "Different.Application")),
            platform.Add("extra-arg.lnk", new(exe, Arguments(root) + " --demo", WindowsTaskbarIdentity.CreateApplicationId(root)))
        };
        var result = await new InstallationEntryCleanup(store, platform).ExecuteAsync(new OwnedDataCleanup(store).CreatePlan(exe, false), Success);
        Assert.Empty(result.RemovedShortcuts); foreach (var file in files) Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task ExternallyChangedStartupValueIsNotRemoved()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var platform = CreatePlatform(root); platform.Startup = Startup(exe, root); platform.ChangeBeforeRemove = true;
        var result = await new InstallationEntryCleanup(store, platform).ExecuteAsync(new OwnedDataCleanup(store).CreatePlan(exe, false), Success);
        Assert.False(result.RemovedStartupEntry); Assert.Equal("foreign replacement", platform.Startup); Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public async Task ShortcutChangedDuringInspectionIsRetained()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var platform = CreatePlatform(root); platform.ChangeLinkOnRead = true;
        var path = platform.Add("owned.lnk", new(exe, Arguments(root), WindowsTaskbarIdentity.CreateApplicationId(root)));
        var result = await new InstallationEntryCleanup(store, platform).ExecuteAsync(new OwnedDataCleanup(store).CreatePlan(exe, false), Success);
        Assert.Empty(result.RemovedShortcuts); Assert.Equal("externally changed shortcut", File.ReadAllText(path)); Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public async Task UnconfirmedExitDoesNotReadOrChangeUserEntries()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var platform = CreatePlatform(root); platform.Startup = Startup(exe, root);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new InstallationEntryCleanup(store, platform).ExecuteAsync(
            new OwnedDataCleanup(store).CreatePlan(exe, false), new(true, false, true)));
        Assert.Equal(0, platform.ReadCalls); Assert.Equal(0, platform.RemoveCalls);
    }

    [Fact]
    public async Task UnregisteredLegacyEntriesArePreserved()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); var platform = CreatePlatform(root); platform.Startup = Startup(exe, root);
        var result = await new InstallationEntryCleanup(store, platform).ExecuteAsync(new OwnedDataCleanup(store).CreatePlan(exe, false), Success);
        Assert.False(result.RemovedStartupEntry); Assert.Equal(0, platform.ReadCalls); Assert.NotNull(platform.Startup);
    }

    private static PlatformFixture CreatePlatform(string root) => new(Path.Combine(Path.GetDirectoryName(root)!, "programs"));
    private static string Arguments(string root) => "--data-dir \"" + root + "\"";
    private static string Startup(string exe, string root) => "\"" + exe + "\" --background " + Arguments(root);
    private sealed class PlatformFixture(string programsDirectory) : IInstallationEntryPlatform
    {
        private readonly Dictionary<string, InstallationShortcutMetadata> _links = [];
        public string ProgramsDirectory => programsDirectory;
        public string? Startup { get; set; }
        public bool ChangeBeforeRemove { get; set; }
        public bool ChangeLinkOnRead { get; set; }
        public int ReadCalls { get; private set; }
        public int RemoveCalls { get; private set; }
        public string? ReadStartupCommand() { ReadCalls++; return Startup; }
        public void RemoveStartupCommand(string expectedCommand)
        {
            RemoveCalls++;
            if (ChangeBeforeRemove) Startup = "foreign replacement";
            if (Startup != expectedCommand) throw new InvalidOperationException("fixture startup changed");
            Startup = null;
        }
        public Task<InstallationShortcutMetadata?> ReadShortcutAsync(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ChangeLinkOnRead) File.WriteAllText(path, "externally changed shortcut");
            return Task.FromResult(_links.TryGetValue(path, out var metadata) ? metadata : null);
        }
        public string Add(string name, InstallationShortcutMetadata metadata)
        {
            var directory = Path.Combine(programsDirectory, "Nebula Launcher"); Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, name); File.WriteAllText(path, "fixture shortcut"); _links.Add(path, metadata); return path;
        }
    }
}
