using System.Diagnostics;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class WindowsMediaFolderOpenerTests
{
    [Theory]
    [InlineData(@"D:\Media\Pictures\", @"D:\Media\Pictures")]
    [InlineData(@"D:/Media/../Pictures", @"D:\Pictures")]
    [InlineData(@"\\fixture-server\media\Pictures\", @"\\fixture-server\media\Pictures")]
    [InlineData(@"//fixture-server/media/Pictures", @"\\fixture-server\media\Pictures")]
    [InlineData(@"D:\", @"D:\")]
    public void DirectoryNormalizationIsReadOnlyAndSupportsLocalAndUncFolders(string path, string expected)
    {
        var checkedPaths = new List<string>();
        var opener = new WindowsMediaFolderOpener(
            directory => { checkedPaths.Add(directory); return true; },
            _ => throw new Xunit.Sdk.XunitException("Validation must not start Explorer."));
        Assert.Equal(expected, opener.NormalizeDirectory(path));
        Assert.Equal(expected, Assert.Single(checkedPaths));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative-folder")]
    [InlineData(@"D:relative-folder")]
    [InlineData("https://fixture.invalid")]
    [InlineData("file:///D:/Media")]
    [InlineData("shell:Downloads")]
    [InlineData(@"\\?\D:\Media")]
    [InlineData(@"\\.\PIPE\fixture")]
    [InlineData(@"\\fixture-server")]
    [InlineData(@"D:\Media:alternate-stream")]
    [InlineData("D:\\Media\nFolder")]
    public void NonFolderNamespacesNeverReachProcessLaunch(string path)
    {
        var opener = new WindowsMediaFolderOpener(_ => true,
            _ => throw new Xunit.Sdk.XunitException("Invalid paths must not reach Explorer."));
        Assert.ThrowsAny<ArgumentException>(() => opener.Open(path));
    }

    [Fact]
    public void ExplicitOpenRechecksAndOnlySubmitsTheDirectoryWithShellOpen()
    {
        var reads = 0;
        ProcessStartInfo? submitted = null;
        var opener = new WindowsMediaFolderOpener(_ => { reads++; return true; }, info => submitted = info);
        Assert.Equal(@"D:\Media", opener.NormalizeDirectory(@"D:\Media"));
        Assert.Null(submitted);
        opener.Open(@"D:\Media\");
        Assert.Equal(2, reads);
        Assert.NotNull(submitted);
        Assert.Equal(@"D:\Media", submitted.FileName);
        Assert.True(submitted.UseShellExecute);
        Assert.Equal("open", submitted.Verb);
        Assert.Equal("", submitted.Arguments);
        Assert.Empty(submitted.ArgumentList);
    }

    [Fact]
    public void UnavailableSavedFolderOnlyFailsAtOpeningAndCannotLaunchAnything()
    {
        var opener = new WindowsMediaFolderOpener(_ => false,
            _ => throw new Xunit.Sdk.XunitException("Unavailable folders must not start Explorer."));
        Assert.Equal(@"\\offline-fixture\media\Pictures", opener.NormalizeDirectory(@"\\offline-fixture\media\Pictures", false));
        var error = Assert.Throws<DirectoryNotFoundException>(() => opener.Open(@"\\offline-fixture\media\Pictures"));
        Assert.Contains("稍后重试", error.Message);
    }

    [Fact]
    public void FolderThatDisappearedAfterConfigurationIsCheckedAgainOnActivation()
    {
        var exists = true;
        var opener = new WindowsMediaFolderOpener(_ => exists,
            _ => throw new Xunit.Sdk.XunitException("Disappeared folders must not start Explorer."));
        Assert.Equal(@"D:\Fixture", opener.NormalizeDirectory(@"D:\Fixture"));
        exists = false;
        Assert.Throws<DirectoryNotFoundException>(() => opener.Open(@"D:\Fixture"));
    }
}
