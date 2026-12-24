using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NebulaLauncher.Maintenance;

/// <summary>Fixed, bounded installer messages; no files are written beside Setup's protected extracted executable.</summary>
internal sealed class InstallGuardChannel : IDisposable
{
    internal const int PacketLength = 40;
    internal const uint ReadyOriginalUser = 1, ReadyElevated = 2, Failed = 3;
    private readonly NamedPipeServerStream _pipe;
    private readonly int _parentId;
    private readonly string _nonce;

    internal InstallGuardChannel(string nonce, int parentId)
    {
        _nonce = nonce;
        _parentId = parentId;
        _pipe = CreateServer(nonce);
    }

    internal static string PipeName(string nonce) => "NebulaLauncher-Install-" + nonce;

    internal static PipeSecurity CreateSecurity(string ownerSid)
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(ownerSid), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        // The elevated Setup account may differ from the original interactive user.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return security;
    }

    private static NamedPipeServerStream CreateServer(string nonce)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("无法确定维护用户。");
        return NamedPipeServerStreamAcl.Create(PipeName(nonce), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            PacketLength, PacketLength, CreateSecurity(sid));
    }

    internal async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (!GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out var client) || client != _parentId)
            throw new InvalidOperationException("安装器管道身份校验失败。");
    }

    internal Task WriteAsync(uint status, CancellationToken cancellationToken) =>
        _pipe.WriteAsync(CreatePacket(status, Environment.ProcessId, _nonce), cancellationToken).AsTask();

    internal async Task WaitForReleaseAsync(CancellationToken cancellationToken)
    {
        // A disconnected or terminated Setup ends the guard too; no cross-token process handle is needed.
        // The verified Setup owns the only client handle. EOF is its sole release command.
        var packet = new byte[1];
        if (await _pipe.ReadAsync(packet, cancellationToken).ConfigureAwait(false) != 0)
            throw new InvalidOperationException("安装器释放请求无效。");
    }

    internal static byte[] CreatePacket(uint status, int processId, string nonce)
    {
        if (processId <= 0 || nonce.Length != 32 || nonce.Any(c => !Uri.IsHexDigit(c)))
            throw new ArgumentException("安装器消息身份无效。");
        var packet = new byte[PacketLength];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, status);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), processId);
        Encoding.ASCII.GetBytes(nonce, packet.AsSpan(8));
        return packet;
    }

    internal static bool Matches(ReadOnlySpan<byte> packet, uint status, int processId, string nonce) =>
        packet.Length == PacketLength && packet.SequenceEqual(CreatePacket(status, processId, nonce));

    public void Dispose() => _pipe.Dispose();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
}
