using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using NebulaLauncher.Infrastructure.Windows.Maintenance;

namespace NebulaLauncher.Tests;

public sealed class MaintenanceTemporaryCleanupTests
{
    [Fact]
    public void DeletesOnlyTheNonceWorkspaceAndItsOrdinaryBundleTreeWithoutRecursiveRemoval()
    {
        var (scope, root, nonce) = Fixture();
        Write(root, "NebulaLauncher.Maintenance.exe"); Write(root, "bundle/hash/coreclr.dll"); Write(root, "bundle/hash/hostpolicy.dll");
        Directory.CreateDirectory(Path.Combine(root, "bundle", "empty"));
        var outside = Path.Combine(scope, "unrelated.txt"); File.WriteAllText(outside, "keep");
        Assert.True(MaintenanceTemporaryCleanupNative.TryClean(root, nonce, scope, out var reason), reason);
        Assert.False(Directory.Exists(root)); Assert.Equal("keep", File.ReadAllText(outside));
    }

    [Theory]
    [InlineData("wrong-nonce")]
    [InlineData("outside-root")]
    public void UnrecognizedWorkspaceNeverDeletesFiles(string variation)
    {
        var (scope, root, nonce) = Fixture(); Write(root, "keep.txt");
        var suppliedNonce = variation == "wrong-nonce" ? new string('a', 32) : nonce;
        var suppliedRoot = variation == "outside-root" ? Path.GetDirectoryName(scope)! : scope;
        Assert.False(MaintenanceTemporaryCleanupNative.TryClean(root, suppliedNonce, suppliedRoot, out var reason));
        Assert.NotEmpty(reason); Assert.True(File.Exists(Path.Combine(root, "keep.txt")));
    }

    [Fact]
    public void AnyJunctionKeepsTheEntireTreeAndNeverReadsOrDeletesTheDestination()
    {
        var (scope, root, nonce) = Fixture(); Write(root, "ordinary.txt");
        var outside = Path.Combine(scope, "external"); Write(outside, "original.txt");
        var junction = Path.Combine(root, "bundle"); CreateJunction(junction, outside);
        try
        {
            Assert.False(MaintenanceTemporaryCleanupNative.TryClean(root, nonce, scope, out var reason)); Assert.NotEmpty(reason);
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(root, "ordinary.txt")));
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(outside, "original.txt")));
        }
        finally
        {
            Assert.StartsWith(scope + Path.DirectorySeparatorChar, Path.GetFullPath(junction));
            if ((File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0) Directory.Delete(junction, recursive: false);
        }
    }

    [Fact]
    public void ALinkedWorkspaceRootIsPreserved()
    {
        var (scope, root, nonce) = Fixture(); Directory.Delete(root, recursive: false);
        var outside = Path.Combine(scope, "external"); Write(outside, "original.txt"); CreateJunction(root, outside);
        try
        {
            Assert.False(MaintenanceTemporaryCleanupNative.TryClean(root, nonce, scope, out _));
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(outside, "original.txt")));
        }
        finally
        {
            Assert.StartsWith(scope + Path.DirectorySeparatorChar, Path.GetFullPath(root));
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) Directory.Delete(root, recursive: false);
        }
    }

    [Fact]
    public void AStillOpenBundleFileCausesSafeRetention()
    {
        var (scope, root, nonce) = Fixture(); Write(root, "still-loaded.dll");
        using var file = new FileStream(Path.Combine(root, "still-loaded.dll"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.False(MaintenanceTemporaryCleanupNative.TryClean(root, nonce, scope, out var reason)); Assert.NotEmpty(reason);
        Assert.True(File.Exists(Path.Combine(root, "still-loaded.dll")));
    }

    [Fact]
    public void GeneratedPowerShellUsesTheEmbeddedNativeSourceAndPinsWorkerStartTime()
    {
        var nonce = Guid.NewGuid().ToString("N"); var root = Path.Combine(Path.GetTempPath(), "NebulaLauncher-Uninstall-" + nonce);
        using var worker = Process.GetCurrentProcess();
        var script = MaintenanceTemporaryCleanup.GeneratePowerShellScript(root, nonce, worker.Id);
        Assert.Contains("Add-Type -TypeDefinition", script);
        Assert.Contains("MaintenanceTemporaryCleanupNative]::TryClean", script);
        Assert.Contains(worker.StartTime.ToUniversalTime().Ticks.ToString(), script);
        Assert.True(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)).Length < 30000);
        Assert.Contains("IO.Compression.GZipStream", script);
        Assert.DoesNotContain("Remove-Item", script); Assert.DoesNotContain("-Recurse", script);
    }

    [Fact]
    public void ScriptGenerationRejectsAPathOutsideTheOriginalUserTemporaryDirectory()
    {
        var (_, root, nonce) = Fixture();
        Assert.Throws<InvalidDataException>(() => MaintenanceTemporaryCleanup.GeneratePowerShellScript(root, nonce, Environment.ProcessId));
    }

    private static (string Scope, string Root, string Nonce) Fixture()
    {
        var basePath = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(Environment.CurrentDirectory, "work", "test-data");
        var scope = Path.Combine(Path.GetFullPath(basePath), "temporary-cleanup-" + Guid.NewGuid().ToString("N"));
        var nonce = Guid.NewGuid().ToString("N"); var root = Path.Combine(scope, "NebulaLauncher-Uninstall-" + nonce);
        Directory.CreateDirectory(root); return (scope, root, nonce);
    }
    private static void Write(string root, string relative)
    { var path = Path.Combine(root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "fixture"); }

    private static void CreateJunction(string path, string target)
    {
        Directory.CreateDirectory(path);
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var print = Encoding.Unicode.GetBytes(target);
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.Unicode, leaveOpen: true))
        {
            writer.Write(0xA0000003u); writer.Write(checked((ushort)(8 + substitute.Length + 2 + print.Length + 2))); writer.Write((ushort)0);
            writer.Write((ushort)0); writer.Write(checked((ushort)substitute.Length)); writer.Write(checked((ushort)(substitute.Length + 2))); writer.Write(checked((ushort)print.Length));
            writer.Write(substitute); writer.Write((ushort)0); writer.Write(print); writer.Write((ushort)0);
        }
        using var handle = CreateFile(path, 0x40000000, 3, 0, 3, 0x02200000, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var bytes = buffer.ToArray();
        if (!DeviceIoControl(handle, 0x000900A4, bytes, bytes.Length, 0, 0, out _, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputLength, nint output, int outputLength, out int returned, nint overlapped);
}
