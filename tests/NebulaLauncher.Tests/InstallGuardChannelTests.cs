using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using NebulaLauncher.Maintenance;

namespace NebulaLauncher.Tests;

public sealed class InstallGuardChannelTests
{
    [Fact]
    public async Task OriginalUserReadyUsesOnlyVerifiedPipeAndDisconnectReleases()
    {
        var nonce = Guid.NewGuid().ToString("N");
        using var server = new InstallGuardChannel(nonce, Environment.ProcessId);
        using var client = CreateClient(nonce);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var accepting = server.ConnectAsync(timeout.Token);
        await client.ConnectAsync(timeout.Token);
        await accepting;
        await server.WriteAsync(InstallGuardChannel.ReadyOriginalUser, timeout.Token);
        var packet = new byte[InstallGuardChannel.PacketLength];
        await client.ReadExactlyAsync(packet, timeout.Token);
        Assert.True(InstallGuardChannel.Matches(packet, InstallGuardChannel.ReadyOriginalUser, Environment.ProcessId, nonce));
        var releasing = server.WaitForReleaseAsync(timeout.Token);
        Assert.False(releasing.IsCompleted);
        client.Dispose();
        await releasing;
    }

    [Fact]
    public async Task UnrelatedClientPidCannotAuthorizeGuard()
    {
        var nonce = Guid.NewGuid().ToString("N");
        using var server = new InstallGuardChannel(nonce, Environment.ProcessId + 1);
        using var client = CreateClient(nonce);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var accepting = server.ConnectAsync(timeout.Token);
        await client.ConnectAsync(timeout.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => accepting);
    }

    [Fact]
    public async Task MissingConnectionAndUnreleasedClientRespectCancellation()
    {
        var nonce = Guid.NewGuid().ToString("N");
        using var server = new InstallGuardChannel(nonce, Environment.ProcessId);
        using (var expired = new CancellationTokenSource())
        {
            expired.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.ConnectAsync(expired.Token));
        }
        using var client = CreateClient(nonce);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var accepting = server.ConnectAsync(timeout.Token);
        await client.ConnectAsync(timeout.Token);
        await accepting;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.WriteAsync(InstallGuardChannel.ReadyOriginalUser, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.WaitForReleaseAsync(cancelled.Token));
    }

    [Fact]
    public async Task UnexpectedClientPayloadIsRejected()
    {
        var nonce = Guid.NewGuid().ToString("N");
        using var server = new InstallGuardChannel(nonce, Environment.ProcessId);
        using var client = CreateClient(nonce);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var accepting = server.ConnectAsync(timeout.Token);
        await client.ConnectAsync(timeout.Token);
        await accepting;
        await client.WriteAsync(new byte[] { 1 }, timeout.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => server.WaitForReleaseAsync(timeout.Token));
    }

    [Fact]
    public void SecondServerCannotImpersonateSameNonce()
    {
        var nonce = Guid.NewGuid().ToString("N");
        using var server = new InstallGuardChannel(nonce, Environment.ProcessId);
        var error = Record.Exception(() => new InstallGuardChannel(nonce, Environment.ProcessId));
        Assert.True(error is IOException or UnauthorizedAccessException);
    }

    [Fact]
    public void CrossAccountAdministratorHasOnlyDataAndSynchronizationAccess()
    {
        const string owner = "S-1-5-21-100-200-300-1001";
        var security = InstallGuardChannel.CreateSecurity(owner);
        Assert.True(security.AreAccessRulesProtected);
        var rules = security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var rule = Assert.Single(rules, x => x.IdentityReference.Equals(administrators));
        Assert.Equal(PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.Synchronize, rule.PipeAccessRights);
        Assert.DoesNotContain(rules, x => x.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.WorldSid, null)));
    }

    [Theory]
    [InlineData("ABCDEF0123456789ABCDEF0123456789")]
    [InlineData("abcdef0123456789abcdef0123456789")]
    public void FixedPacketRejectsForeignNoncePidStatusAndLength(string nonce)
    {
        var packet = InstallGuardChannel.CreatePacket(InstallGuardChannel.ReadyOriginalUser, 123, nonce);
        Assert.Equal(40, packet.Length);
        Assert.True(InstallGuardChannel.Matches(packet, InstallGuardChannel.ReadyOriginalUser, 123, nonce));
        Assert.False(InstallGuardChannel.Matches(packet, InstallGuardChannel.ReadyOriginalUser, 124, nonce));
        Assert.False(InstallGuardChannel.Matches(packet, InstallGuardChannel.ReadyElevated, 123, nonce));
        Assert.False(InstallGuardChannel.Matches(packet, InstallGuardChannel.ReadyOriginalUser, 123, new string('0', 32)));
        Assert.False(InstallGuardChannel.Matches(packet.AsSpan(0, 39), InstallGuardChannel.ReadyOriginalUser, 123, nonce));
    }

    private static NamedPipeClientStream CreateClient(string nonce) => new(".", InstallGuardChannel.PipeName(nonce),
        PipeDirection.InOut, PipeOptions.Asynchronous);
}
