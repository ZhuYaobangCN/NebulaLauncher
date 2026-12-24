using System.Text.Json;
using NebulaLauncher.Infrastructure.Windows.Maintenance;

namespace NebulaLauncher.Tests;

public sealed class InstallationOwnershipTests
{
    private static readonly InstallationUserContext User = new("S-1-5-21-100-200-300-1001", false);

    [Fact]
    public void RegistrationBindsCurrentUserCanonicalExecutableAndRootWithoutChangingUnknownFields()
    {
        var (store, registry, root, exe) = Fixture();
        Assert.True(store.RegisterUsage(exe, root).Success);
        var marker = Path.Combine(root, InstallationOwnershipStore.ReceiptFileName);
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(marker));
        Assert.Equal(1, receipt.RootElement.GetProperty("format").GetInt32());
        Assert.Equal(User.OwnerSid, receipt.RootElement.GetProperty("ownerSid").GetString());
        var content = File.ReadAllText(marker).TrimEnd();
        File.WriteAllText(marker, content[..^1] + ",\"futureField\":{\"enabled\":true}}");
        Assert.True(store.RegisterUsage(exe, root + Path.DirectorySeparatorChar).Success);
        using var updated = JsonDocument.Parse(File.ReadAllBytes(marker));
        Assert.True(updated.RootElement.GetProperty("futureField").GetProperty("enabled").GetBoolean());
        Assert.Equal(root, Assert.Single(registry.Read(InstallationOwnershipStore.CreateInstallationId(exe))));
        Assert.Equal(exe, Assert.Single(Assert.Single(store.GetOwnedDataRoots(exe).Roots).Receipt.Owners));
    }

    [Fact]
    public void SharedDirectoryKeepsBothInstallationOwners()
    {
        var (store, _, root, exe) = Fixture(); var second = Path.Combine(Path.GetDirectoryName(root)!, "portable", "NebulaLauncher.App.exe");
        Assert.True(store.RegisterUsage(exe, root).Success);
        Assert.True(store.RegisterUsage(second, root).Success);
        Assert.Equal(2, Assert.Single(store.GetOwnedDataRoots(exe).Roots).Receipt.Owners.Count);
        Assert.Single(store.GetOwnedDataRoots(second).Roots);
    }

    [Fact]
    public void UnregisteredLegacyDataIsNeverDiscoveredByScanning()
    {
        var (store, _, root, exe) = Fixture(); File.WriteAllText(Path.Combine(root, "launcher.db"), "legacy");
        var result = store.GetOwnedDataRoots(exe);
        Assert.Empty(result.Roots); Assert.NotEmpty(result.Warnings);
        Assert.Equal("legacy", File.ReadAllText(Path.Combine(root, "launcher.db")));
        Assert.False(File.Exists(Path.Combine(root, InstallationOwnershipStore.ReceiptFileName)));
    }

    [Theory]
    [InlineData("ownerSid", "S-1-5-21-100-200-300-9999")]
    [InlineData("format", "2")]
    public void ForeignOrFutureReceiptsArePreserved(string field, string value)
    {
        var (store, _, root, exe) = Fixture(); Assert.True(store.RegisterUsage(exe, root).Success);
        var marker = Path.Combine(root, InstallationOwnershipStore.ReceiptFileName); var text = File.ReadAllText(marker);
        text = field == "ownerSid" ? text.Replace(User.OwnerSid, value, StringComparison.Ordinal) : text.Replace("\"format\": 1", "\"format\": " + value, StringComparison.Ordinal);
        File.WriteAllText(marker, text);
        Assert.False(store.RegisterUsage(exe, root).Success);
        Assert.Empty(store.GetOwnedDataRoots(exe).Roots);
        Assert.Equal(text, File.ReadAllText(marker));
    }

    [Fact]
    public void ElevatedIdentityDoesNotWriteRegistryOrReceipt()
    {
        var (_, registry, root, exe) = Fixture(); var store = new InstallationOwnershipStore(registry, User with { IsElevated = true });
        Assert.False(store.RegisterUsage(exe, root).Success);
        Assert.Empty(store.GetOwnedDataRoots(exe).Roots); Assert.Equal(0, registry.WriteCount);
        Assert.False(File.Exists(Path.Combine(root, InstallationOwnershipStore.ReceiptFileName)));
    }

    [Fact]
    public void OversizedRegistryRootListIsRejectedWithoutReadingArbitraryPaths()
    {
        var (store, registry, root, exe) = Fixture();
        registry.Write(InstallationOwnershipStore.CreateInstallationId(exe), Enumerable.Range(0, 129).Select(i => root + i).ToArray());
        var result = store.GetOwnedDataRoots(exe);
        Assert.Empty(result.Roots); Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void FailedRegistryWriteDoesNotClaimSuccessfulRegistration()
    {
        var (store, registry, root, exe) = Fixture(); registry.FailWrite = true;
        var result = store.RegisterUsage(exe, root);
        Assert.False(result.Success); Assert.NotEmpty(result.Warnings);
        Assert.Empty(store.GetOwnedDataRoots(exe).Roots);
    }

    [Fact]
    public void MissingMalformedAndOversizedMarkersArePreservedAndReported()
    {
        var (store, registry, root, exe) = Fixture(); registry.Write(InstallationOwnershipStore.CreateInstallationId(exe), [root]);
        var marker = Path.Combine(root, InstallationOwnershipStore.ReceiptFileName);
        foreach (var payload in new[] { "{broken", new string('x', 65537) })
        {
            File.WriteAllText(marker, payload);
            Assert.Empty(store.GetOwnedDataRoots(exe).Roots);
            Assert.False(store.RegisterUsage(exe, root).Success);
            Assert.Equal(payload, File.ReadAllText(marker));
        }
    }

    internal static (InstallationOwnershipStore Store, RegistryFixture Registry, string Root, string Executable) Fixture()
    {
        var directory = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(Environment.CurrentDirectory, "work", "test-data");
        var scope = Path.Combine(Path.GetFullPath(directory), "installation-ownership-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(scope, "profile"); Directory.CreateDirectory(root);
        var exe = Path.Combine(scope, "installation", "NebulaLauncher.App.exe");
        var registry = new RegistryFixture(); return (new(registry, User), registry, root, exe);
    }

    internal sealed class RegistryFixture : IInstallationUsageRegistry
    {
        private readonly Dictionary<string, string[]> _values = [];
        public int WriteCount { get; private set; }
        public bool FailWrite { get; set; }
        public IReadOnlyList<string> Read(string installationId) => _values.TryGetValue(installationId, out var values) ? values.ToArray() : [];
        public void Write(string installationId, IReadOnlyList<string> dataRoots)
        { if (FailWrite) throw new IOException("fixture registration unavailable"); WriteCount++; _values[installationId] = dataRoots.ToArray(); }
        public void Remove(string installationId) => _values.Remove(installationId);
    }
}
