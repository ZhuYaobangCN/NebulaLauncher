using System.Diagnostics;
using NebulaLauncher.Infrastructure.Windows.Maintenance;

namespace NebulaLauncher.Tests;

public sealed class OwnedDataCleanupTests
{
    private static readonly MaintenanceCleanupProof Success = new(true, true, true);
    private static readonly string Hash = new('A', 64);
    private static readonly string GuidName = new('b', 32);

    [Fact]
    public void DefaultCleanupDeletesGeneratedDataButPreservesProgramsOriginalLinksMediaAndUserBackups()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var generated = new[] { "launcher.db", "launcher.db-wal", "launcher.db-shm", "launcher.db-journal", "icons/" + Hash + ".png",
            "shortcuts/App-" + Hash[..32] + ".lnk", "shortcuts/icons/" + Hash + ".ico", "shortcuts/icons/custom/" + GuidName + ".png",
            "launches/" + GuidName + ".lnk", "shortcuts/backup-" + GuidName + "/" + Hash + ".url", "shortcuts/icons/backup-" + GuidName + "-" + Hash + ".ico",
            "shortcuts/icons/custom/backup-" + GuidName + "-" + Hash + ".png", "backup-staging/" + GuidName + "/" + Hash + ".lnk",
            "wallpapers/custom/" + GuidName + ".png",
            "logs/screen-lock-v1-20261009T123456123Z-100-" + GuidName + "-01.jsonl" };
        var originals = new[] { "original.exe", "original.lnk", "backup.zip", "shortcuts/user-entry.lnk", "shortcuts/icons/family.png",
            "icons/photo.png", "logs/user-notes.jsonl", "media/report.txt", "backup-staging/custom-folder/keep.txt",
            "wallpapers/custom/photo.png", "wallpapers/custom/" + GuidName + ".jpg", "wallpapers/" + GuidName + ".png",
            "wallpapers/custom/unknown/" + GuidName + ".png" };
        foreach (var file in generated.Concat(originals)) Write(root, file);
        var cleanup = new OwnedDataCleanup(store); var plan = cleanup.CreatePlan(exe, false);
        Assert.Equal(generated.Length, Assert.Single(plan.Roots).Files.Count);
        var result = cleanup.Execute(plan, Success);
        Assert.Equal(generated.Length, result.DeletedFiles.Count);
        foreach (var file in generated) Assert.False(File.Exists(Path.Combine(root, file)));
        foreach (var file in originals) Assert.Equal("fixture", File.ReadAllText(Path.Combine(root, file)));
        Assert.False(File.Exists(Path.Combine(root, InstallationOwnershipStore.ReceiptFileName)));
        Assert.Contains(root, result.PreservedDataRoots);
        Assert.Empty(store.GetOwnedDataRoots(exe).Roots);
    }

    [Fact]
    public void KeepDataRemovesOnlyThisInstallationsAssociation()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success); Write(root, "launcher.db");
        var wallpaper = "wallpapers/custom/" + GuidName + ".png"; Write(root, wallpaper);
        var cleanup = new OwnedDataCleanup(store); var result = cleanup.Execute(cleanup.CreatePlan(exe, true), Success);
        Assert.Empty(result.DeletedFiles); Assert.Contains(root, result.PreservedDataRoots);
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(root, "launcher.db")));
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(root, wallpaper)));
        Assert.Empty(store.GetOwnedDataRoots(exe).Roots);
        Assert.True(store.RegisterUsage(exe, root).Success); Assert.Single(store.GetOwnedDataRoots(exe).Roots);
    }

    [Fact]
    public void WallpaperCleanupRemovesOnlyGeneratedPngAndItsEmptyContainers()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var wallpaper = "wallpapers/custom/" + GuidName + ".png"; Write(root, wallpaper);
        var cleanup = new OwnedDataCleanup(store); var plan = cleanup.CreatePlan(exe, false);
        Assert.Equal(wallpaper, Assert.Single(Assert.Single(plan.Roots).Files).RelativePath);
        var result = cleanup.Execute(plan, Success);
        Assert.Equal(Path.GetFullPath(Path.Combine(root, wallpaper)), Assert.Single(result.DeletedFiles)); Assert.Empty(result.Warnings);
        Assert.False(Directory.Exists(Path.Combine(root, "wallpapers"))); Assert.True(Directory.Exists(root));
        Assert.Empty(store.GetOwnedDataRoots(exe).Roots);
    }

    [Fact]
    public void OtherInstallationOwnerPreventsDataDeletionAndRetainsUnknownReceiptFields()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); var other = Path.Combine(Path.GetDirectoryName(root)!, "portable", "NebulaLauncher.App.exe");
        Assert.True(store.RegisterUsage(exe, root).Success); Assert.True(store.RegisterUsage(other, root).Success); Write(root, "launcher.db");
        var wallpaper = "wallpapers/custom/" + GuidName + ".png"; Write(root, wallpaper);
        var marker = Path.Combine(root, InstallationOwnershipStore.ReceiptFileName); var text = File.ReadAllText(marker).TrimEnd();
        File.WriteAllText(marker, text[..^1] + ",\"futureSetting\":true}");
        var cleanup = new OwnedDataCleanup(store); var result = cleanup.Execute(cleanup.CreatePlan(exe, false), Success);
        Assert.Empty(result.DeletedFiles); Assert.Contains(root, result.PreservedDataRoots);
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(root, "launcher.db")));
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(root, wallpaper)));
        Assert.Equal(other, Assert.Single(Assert.Single(store.GetOwnedDataRoots(other).Roots).Receipt.Owners));
        Assert.Contains("futureSetting", File.ReadAllText(marker)); Assert.Empty(store.GetOwnedDataRoots(exe).Roots);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void UnconfirmedUserExitOrUninstallNeverMutatesData(bool userConfirmed, bool exited, bool uninstalled)
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success); Write(root, "launcher.db");
        var cleanup = new OwnedDataCleanup(store); var marker = File.ReadAllText(Path.Combine(root, InstallationOwnershipStore.ReceiptFileName));
        Assert.Throws<InvalidOperationException>(() => cleanup.Execute(cleanup.CreatePlan(exe, false), new(userConfirmed, exited, uninstalled)));
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(root, "launcher.db")));
        Assert.Equal(marker, File.ReadAllText(Path.Combine(root, InstallationOwnershipStore.ReceiptFileName)));
        Assert.Single(store.GetOwnedDataRoots(exe).Roots);
    }

    [Fact]
    public void OwnershipChangesAfterPreviewPreserveAllData()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success); Write(root, "launcher.db");
        var cleanup = new OwnedDataCleanup(store); var plan = cleanup.CreatePlan(exe, false);
        var other = Path.Combine(Path.GetDirectoryName(root)!, "new-install", "NebulaLauncher.App.exe"); Assert.True(store.RegisterUsage(other, root).Success);
        var result = cleanup.Execute(plan, Success);
        Assert.Empty(result.DeletedFiles); Assert.Contains(root, result.PreservedDataRoots);
        Assert.True(File.Exists(Path.Combine(root, "launcher.db"))); Assert.Single(store.GetOwnedDataRoots(exe).Roots);
    }

    [Theory]
    [InlineData("launcher.db")]
    [InlineData("wallpapers/custom/bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb.png")]
    public void ChangedFilesRetainTheirContentAndOwnershipForRecovery(string relative)
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success); Write(root, relative);
        var cleanup = new OwnedDataCleanup(store); var plan = cleanup.CreatePlan(exe, false);
        File.WriteAllText(Path.Combine(root, relative), "changed after preview");
        var result = cleanup.Execute(plan, Success);
        Assert.Empty(result.DeletedFiles); Assert.Contains(root, result.PreservedDataRoots);
        Assert.Equal("changed after preview", File.ReadAllText(Path.Combine(root, relative)));
        Assert.Single(store.GetOwnedDataRoots(exe).Roots);
    }

    [Fact]
    public void FabricatedCleanupPlanCannotDeleteUnknownOrExternalFiles()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success); Write(root, "personal.txt");
        var cleanup = new OwnedDataCleanup(store); var plan = cleanup.CreatePlan(exe, false); var entry = Assert.Single(plan.Roots);
        plan = plan with { Roots = [entry with { Files = [new("personal.txt", 7, File.GetLastWriteTimeUtc(Path.Combine(root, "personal.txt"))), new("../outside.exe", 7, DateTime.UtcNow)] }] };
        var result = cleanup.Execute(plan, Success);
        Assert.Empty(result.DeletedFiles); Assert.True(File.Exists(Path.Combine(root, "personal.txt"))); Assert.Single(store.GetOwnedDataRoots(exe).Roots);
    }

    [Fact]
    public void NewlyGeneratedFilesAfterPreviewArePreservedWithoutDroppingTheReceipt()
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var cleanup = new OwnedDataCleanup(store); var plan = cleanup.CreatePlan(exe, false); Write(root, "launcher.db");
        var result = cleanup.Execute(plan, Success);
        Assert.Empty(result.DeletedFiles); Assert.True(File.Exists(Path.Combine(root, "launcher.db"))); Assert.Single(store.GetOwnedDataRoots(exe).Roots);
    }

    [Theory]
    [InlineData("root")]
    [InlineData("icons")]
    [InlineData("wallpapers")]
    [InlineData("wallpapers/custom")]
    public void JunctionsNeverExposeExternalFilesToCleanup(string location)
    {
        var (store, _, root, exe) = InstallationOwnershipTests.Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var scope = Path.GetDirectoryName(root)!; var external = Path.Combine(scope, "external"); Directory.CreateDirectory(external);
        Write(external, "launcher.db"); Write(external, Hash + ".png"); Write(external, GuidName + ".png");
        var junction = location == "root" ? root : Path.Combine(root, location.Replace('/', Path.DirectorySeparatorChar));
        if (location == "root") Directory.Move(root, Path.Combine(scope, "saved-profile"));
        else { Write(root, "launcher.db"); Directory.CreateDirectory(Path.GetDirectoryName(junction)!); }
        using var process = Process.Start(new ProcessStartInfo("cmd.exe")
        { Arguments = $"/d /c mklink /J \"{junction}\" \"{external}\"", CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
        process.WaitForExit(); Assert.Equal(0, process.ExitCode);
        try
        {
            var cleanup = new OwnedDataCleanup(store); var result = cleanup.Execute(cleanup.CreatePlan(exe, false), Success);
            Assert.Empty(result.DeletedFiles);
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(external, "launcher.db")));
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(external, Hash + ".png")));
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(external, GuidName + ".png")));
            Assert.NotEmpty(result.Warnings);
            if (location != "root")
            {
                Assert.Equal("fixture", File.ReadAllText(Path.Combine(root, "launcher.db")));
                Assert.Single(store.GetOwnedDataRoots(exe).Roots);
            }
        }
        finally
        {
            Assert.StartsWith(scope + Path.DirectorySeparatorChar, Path.GetFullPath(junction));
            if ((File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0) Directory.Delete(junction, recursive: false);
        }
    }

    private static void Write(string root, string relative)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "fixture");
    }
}
