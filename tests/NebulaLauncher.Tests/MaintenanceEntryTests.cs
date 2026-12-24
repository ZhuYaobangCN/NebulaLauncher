using NebulaLauncher.Maintenance;

namespace NebulaLauncher.Tests;

public sealed class MaintenanceEntryTests
{
    [Theory]
    [InlineData("--unexpected")]
    [InlineData("--uninstall", "--install-exe", "C:\\NebulaLauncher.App.exe")]
    [InlineData("--check-empty", "--install-exe", "relative.exe")]
    [InlineData("--check-empty", "--install-exe", "C:\\foreign.exe")]
    [InlineData("--check-empty", "--install-exe", "C:\\alias.\\NebulaLauncher.App.exe")]
    [InlineData("--check-empty", "--install-exe", "C:\\alias \\NebulaLauncher.App.exe")]
    [InlineData("--check-empty", "--install-exe", "C:\\alias:stream\\NebulaLauncher.App.exe")]
    [InlineData("--check-empty", "--install-exe", "C:\\NebulaLauncher.App.exe", "--install-exe", "C:\\NebulaLauncher.App.exe")]
    [InlineData("--guard-install", "--install-exe", "C:\\NebulaLauncher.App.exe", "--nonce", "bad")]
    [InlineData("--guard-install", "--install-exe", "C:\\NebulaLauncher.App.exe", "--parent-pid", "1", "--nonce", "ABCDEF0123456789ABCDEF0123456789", "--ready-file", "C:\\fixture.ready")]
    public void InvalidRequestsCannotEnterMaintenance(params string[] args) => Assert.Throws<ArgumentException>(() => MaintenanceArguments.Parse(args));

    [Fact]
    public void ReadOnlyProbeHasExplicitFixedTarget()
    {
        var request = MaintenanceArguments.Parse(["--check-empty", "--install-exe", "C:\\NebulaLauncher.App.exe", "--require-maintenance-gate"]);
        Assert.Equal("C:\\NebulaLauncher.App.exe", request.Executable);
        Assert.True(request.Values.ContainsKey("--require-maintenance-gate"));
    }

    [Fact]
    public void ReadinessNoncePreservesInstallerCase()
    {
        const string nonce = "ABCDEF0123456789ABCDEF0123456789";
        var request = MaintenanceArguments.Parse(["--guard-install", "--install-exe", "C:\\NebulaLauncher.App.exe",
            "--parent-pid", "1", "--nonce", nonce]);
        Assert.Equal(nonce, request.Nonce);
    }

    [Theory]
    [InlineData("../unins000.exe")]
    [InlineData("C:\\unins000.exe")]
    [InlineData("foreign.exe")]
    [InlineData("unins000.exe --unsafe")]
    public void MarkerCannotRedirectUninstall(string file) => Assert.Throws<InvalidDataException>(() => InstalledProduct.ParseMarker([
        "[NebulaLauncher]", "SchemaVersion=1", "ProductId=" + InstalledProduct.ProductId, "Uninstaller=" + file]));

    [Fact]
    public void DuplicateOrForeignMarkerIsRejected()
    {
        Assert.Throws<InvalidDataException>(() => InstalledProduct.ParseMarker(["[NebulaLauncher]", "SchemaVersion=1", "SchemaVersion=1"]));
        Assert.Throws<InvalidDataException>(() => InstalledProduct.ParseMarker(["[NebulaLauncher]", "SchemaVersion=1", "ProductId=foreign", "Uninstaller=unins000.exe"]));
    }

    [Theory]
    [InlineData(true, false, 0, true, true, true)]
    [InlineData(false, false, 0, true, true, false)]
    [InlineData(true, true, 0, true, true, false)]
    [InlineData(true, false, 1, true, true, false)]
    [InlineData(true, false, null, true, true, false)]
    [InlineData(true, false, 0, false, true, false)]
    [InlineData(true, false, 0, true, false, false)]
    public void CleanupRequiresConfirmedCompletion(bool original, bool elevated, int? exit, bool removed, bool empty, bool expected) =>
        Assert.Equal(expected, UninstallCompletion.MayCleanUserData(original, elevated, exit, removed, empty));
}
