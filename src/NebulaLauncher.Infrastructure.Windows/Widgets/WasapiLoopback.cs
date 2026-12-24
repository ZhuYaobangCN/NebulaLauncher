using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

internal sealed class WasapiLoopbackFactory : IAudioLoopbackFactory
{
    public IDisposable EnterWorker() => new ComApartment();
    public IAudioLoopbackSession Open() => new WasapiLoopbackSession();

    private sealed class ComApartment : IDisposable
    {
        private bool _disposed;
        internal ComApartment() => Marshal.ThrowExceptionForHR(CoInitializeEx(0, 0));
        public void Dispose() { if (!_disposed) { _disposed = true; CoUninitialize(); } }
        [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint mode);
        [DllImport("ole32.dll")] private static extern void CoUninitialize();
    }
}

/// <summary>All calls and releases stay on the capture worker. eRender plus LOOPBACK never opens a microphone.</summary>
internal sealed class WasapiLoopbackSession : IAudioLoopbackSession
{
    private static readonly Guid EnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid EnumeratorId = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid AudioClientId = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    private static readonly Guid CaptureClientId = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    private nint _enumerator, _device, _client, _capture;
    private readonly string _deviceId = "";
    private readonly AudioPcmFormat _format;
    private byte[] _bytes = [];
    private bool _started;

    internal WasapiLoopbackSession()
    {
        nint format = 0;
        try
        {
            var cls = EnumeratorClass; var id = EnumeratorId;
            Marshal.ThrowExceptionForHR(CoCreateInstance(ref cls, 0, 1, ref id, out _enumerator));
            Marshal.ThrowExceptionForHR(Call<GetDefault>(_enumerator, 4)(_enumerator, 0, 0, out _device));
            _deviceId = DeviceId(_device);
            id = AudioClientId;
            Marshal.ThrowExceptionForHR(Call<Activate>(_device, 3)(_device, ref id, 23, 0, out _client));
            Marshal.ThrowExceptionForHR(Call<GetFormat>(_client, 8)(_client, out format));
            _format = AudioPcmFormat.Read(format);
            // Shared, default-output loopback; NOPERSIST avoids persisting a new session's settings.
            Marshal.ThrowExceptionForHR(Call<Initialize>(_client, 3)(_client, 0, 0x000A0000, 1_000_000, 0, format, 0));
            id = CaptureClientId;
            Marshal.ThrowExceptionForHR(Call<GetService>(_client, 14)(_client, ref id, out _capture));
            Marshal.ThrowExceptionForHR(Call<Invoke>(_client, 10)(_client)); _started = true;
        }
        catch { Dispose(); throw; }
        finally { if (format != 0) Marshal.FreeCoTaskMem(format); }
    }

    public int SampleRate => _format.SampleRate;
    public bool IsCurrentDefault
    {
        get
        {
            nint current = 0;
            try
            {
                Marshal.ThrowExceptionForHR(Call<GetDefault>(_enumerator, 4)(_enumerator, 0, 0, out current));
                return string.Equals(DeviceId(current), _deviceId, StringComparison.Ordinal);
            }
            finally { Release(ref current); }
        }
    }

    public AudioLoopbackPacket Read(float[] destination)
    {
        Marshal.ThrowExceptionForHR(Call<GetPacketSize>(_capture, 5)(_capture, out var available));
        if (available == 0) return default;
        Marshal.ThrowExceptionForHR(Call<GetBuffer>(_capture, 3)(_capture, out var data, out var frames, out var flags, out _, out _));
        if (frames == 0) return default;
        try
        {
            if (frames > _format.SampleRate * 2L) throw new InvalidOperationException("音频数据包超出限制。");
            var count = (int)Math.Min(frames, (uint)destination.Length);
            if ((flags & 2) != 0) Array.Clear(destination, 0, count);
            else
            {
                if (data == 0) throw new InvalidOperationException("音频数据包为空。");
                var length = checked(count * _format.BlockAlign);
                if (_bytes.Length < length) _bytes = new byte[length];
                var offset = checked(((int)frames - count) * _format.BlockAlign);
                Marshal.Copy(nint.Add(data, offset), _bytes, 0, length);
                _format.Decode(_bytes.AsSpan(0, length), destination.AsSpan(0, count));
            }
            return new(count, (flags & 1) != 0);
        }
        finally { Marshal.ThrowExceptionForHR(Call<ReleaseBuffer>(_capture, 4)(_capture, frames)); }
    }

    public void Dispose()
    {
        if (_client != 0 && _started) { _ = Call<Invoke>(_client, 11)(_client); _started = false; }
        Release(ref _capture); Release(ref _client); Release(ref _device); Release(ref _enumerator);
        Array.Clear(_bytes); _bytes = [];
    }
    private static string DeviceId(nint device)
    {
        nint value = 0;
        try { Marshal.ThrowExceptionForHR(Call<GetFormat>(device, 5)(device, out value)); return Marshal.PtrToStringUni(value) ?? throw new InvalidOperationException("音频设备标识不可用。"); }
        finally { if (value != 0) Marshal.FreeCoTaskMem(value); }
    }
    private static T Call<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
    private static void Release(ref nint value)
    { if (value != 0) { _ = Call<ReleaseObject>(value, 2)(value); value = 0; } }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDefault(nint self, int flow, int role, out nint endpoint);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Activate(nint self, ref Guid iid, uint context, nint parameters, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetFormat(nint self, out nint format);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Initialize(nint self, int mode, uint flags, long duration, long periodicity, nint format, nint session);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetService(nint self, ref Guid iid, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetPacketSize(nint self, out uint frames);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetBuffer(nint self, out nint data, out uint frames, out uint flags, out ulong position, out ulong timestamp);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReleaseBuffer(nint self, uint frames);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Invoke(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseObject(nint self);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid, out nint result);
}

internal readonly record struct AudioPcmFormat(int Channels, int SampleRate, int Bits, int BlockAlign, bool Floating)
{
    private static readonly Guid PcmSubformat = new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid FloatSubformat = new("00000003-0000-0010-8000-00AA00389B71");
    internal static AudioPcmFormat Read(nint value)
    {
        if (value == 0) throw new InvalidOperationException("音频格式为空。");
        var format = (ushort)Marshal.ReadInt16(value, 0);
        var channels = (ushort)Marshal.ReadInt16(value, 2); var sampleRate = Marshal.ReadInt32(value, 4);
        var alignment = (ushort)Marshal.ReadInt16(value, 12); var bits = (ushort)Marshal.ReadInt16(value, 14);
        if (format == 0xFFFE)
        {
            var extra = (ushort)Marshal.ReadInt16(value, 16); var valid = (ushort)Marshal.ReadInt16(value, 18);
            if (extra < 22 || extra > 256 || valid > bits) throw new InvalidOperationException("不支持的扩展音频格式。");
            var subtype = Marshal.PtrToStructure<Guid>(nint.Add(value, 24));
            format = subtype == PcmSubformat ? (ushort)1 : subtype == FloatSubformat ? (ushort)3 : (ushort)0;
        }
        var floating = format == 3;
        if (channels is < 1 or > 32 || sampleRate is < 8000 or > 384000 ||
            (!floating && format != 1) || (floating ? bits is not (32 or 64) : bits is not (8 or 16 or 24 or 32)) ||
            alignment != channels * (bits / 8)) throw new InvalidOperationException("不支持的系统音频格式。");
        return new(channels, sampleRate, bits, alignment, floating);
    }

    internal void Decode(ReadOnlySpan<byte> bytes, Span<float> mono)
    {
        if (bytes.Length < checked(mono.Length * BlockAlign)) throw new ArgumentException("音频缓冲区不足。", nameof(bytes));
        var width = Bits / 8;
        for (var frame = 0; frame < mono.Length; frame++)
        {
            double sum = 0;
            for (var channel = 0; channel < Channels; channel++)
            {
                var sample = bytes.Slice(frame * BlockAlign + channel * width, width);
                var value = Floating
                    ? Bits == 32 ? BinaryPrimitives.ReadSingleLittleEndian(sample) : BinaryPrimitives.ReadDoubleLittleEndian(sample)
                    : Bits switch
                    {
                        8 => (sample[0] - 128) / 128d,
                        16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768d,
                        24 => ((sample[0] | sample[1] << 8 | sample[2] << 16) << 8 >> 8) / 8388608d,
                        32 => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648d,
                        _ => 0d
                    };
                if (double.IsFinite(value)) sum += Math.Clamp(value, -1, 1);
            }
            mono[frame] = (float)(sum / Channels);
        }
    }
}
