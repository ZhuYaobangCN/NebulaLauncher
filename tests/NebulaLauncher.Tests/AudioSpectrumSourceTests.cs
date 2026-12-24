using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class AudioSpectrumSourceTests
{
    [Fact]
    public void ConstructionAndInactiveReadsNeverOpenCapture()
    {
        var factory = new Factory(); using var source = new WindowsAudioSpectrumSource(factory);
        Assert.False(source.Read().IsAvailable); Assert.Empty(source.Read().Samples);
        source.SetActive(false);
        Assert.Equal(0, factory.Opens); Assert.Equal(0, factory.Enters);
    }

    [Fact]
    public void ActiveWorkerPublishesBoundedImmutableMonoSamplesAndInactiveStateClearsThem()
    {
        var session = new Session(); session.Packets.Enqueue(([.25f, -.5f, .75f], false));
        var factory = new Factory(session); using var source = new WindowsAudioSpectrumSource(factory);
        source.SetActive(true);
        Wait(() => source.Read().IsAvailable && source.Read().Samples[^1] == .75f);
        var first = source.Read();
        Assert.Equal(4096, first.Samples.Count); Assert.Equal(48000, first.SampleRate);
        Assert.Equal(new[] { .25f, -.5f, .75f }, first.Samples.TakeLast(3));
        session.Packets.Enqueue(([1f], false));
        Wait(() => source.Read().Samples[^1] == 1);
        Assert.Equal(.75f, first.Samples[^1]);
        source.SetActive(false);
        Assert.False(source.Read().IsAvailable); Assert.Empty(source.Read().Samples);
        Wait(() => session.Disposals == 1);
        var reads = session.Reads; Thread.Sleep(60); Assert.Equal(reads, session.Reads);
        Assert.Equal(factory.WorkerThread, session.OpenThread); Assert.Equal(session.OpenThread, session.DisposeThread);
        Assert.NotEqual(Environment.CurrentManagedThreadId, factory.WorkerThread);
    }

    [Fact]
    public void AStalledOutputClearsPreviousSoundAfterTheSilenceDeadline()
    {
        var clock = new Clock(); var session = new Session(); session.Packets.Enqueue(([.5f], false));
        using var source = new WindowsAudioSpectrumSource(new Factory(session), clock);
        source.SetActive(true); Wait(() => source.Read().IsAvailable && source.Read().Samples[^1] == .5f);
        clock.Advance(200);
        Wait(() => source.Read().IsAvailable && source.Read().Samples.All(value => value == 0));
        Assert.Equal(48000, source.Read().SampleRate); Assert.Null(source.Read().Error);
    }

    [Fact]
    public void ADeviceChangeClosesOldSessionAndReopensTheNewDefaultWithoutOldSamples()
    {
        var clock = new Clock(); var first = new Session(); var second = new Session { SampleRate = 44100 };
        first.Packets.Enqueue(([.5f], false)); second.Packets.Enqueue(([.25f], false));
        var factory = new Factory(first, second); using var source = new WindowsAudioSpectrumSource(factory, clock);
        source.SetActive(true); Wait(() => source.Read().IsAvailable && source.Read().Samples[^1] == .5f);
        first.CurrentDefault = false; clock.Advance(1100);
        Wait(() => source.Read().SampleRate == 44100 && source.Read().Samples[^1] == .25f);
        Assert.Equal(1, first.Disposals); Assert.Equal(2, factory.Opens);
        Assert.DoesNotContain(.5f, source.Read().Samples);
    }

    [Fact]
    public void DiscontinuityDropsOldSamplesBeforePublishingTheNewPacket()
    {
        var session = new Session(); session.Packets.Enqueue(([.5f, .5f], false));
        using var source = new WindowsAudioSpectrumSource(new Factory(session)); source.SetActive(true);
        Wait(() => source.Read().IsAvailable && source.Read().Samples[^1] == .5f);
        session.Packets.Enqueue(([.25f], true));
        Wait(() => source.Read().Samples[^1] == .25f);
        Assert.DoesNotContain(.5f, source.Read().Samples);
    }

    [Fact]
    public void DeactivationRejectsAReadThatFinishesAfterTheComponentWasHidden()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var session = new Session { BlockRead = () => { entered.Set(); release.Wait(TimeSpan.FromSeconds(3)); } };
        session.Packets.Enqueue(([.8f], false));
        using var source = new WindowsAudioSpectrumSource(new Factory(session)); source.SetActive(true);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(3)));
        source.SetActive(false); Assert.False(source.Read().IsAvailable);
        release.Set(); Wait(() => session.Disposals == 1);
        Assert.False(source.Read().IsAvailable); Assert.Empty(source.Read().Samples);
    }

    [Fact]
    public void RapidReenableUsesANewGenerationAndPreservesWorkerOwnership()
    {
        var first = new Session(); var second = new Session(); first.Packets.Enqueue(([.7f], false)); second.Packets.Enqueue(([.2f], false));
        var factory = new Factory(first, second); using var source = new WindowsAudioSpectrumSource(factory);
        source.SetActive(true); Wait(() => source.Read().IsAvailable && source.Read().Samples[^1] == .7f);
        source.SetActive(false); source.SetActive(true);
        Wait(() => source.Read().IsAvailable && source.Read().Samples[^1] == .2f);
        Assert.Equal(2, factory.Opens); Assert.Equal(1, factory.Enters); Assert.Equal(1, first.Disposals);
    }

    [Fact]
    public void FailedCaptureShowsUnavailableAndCanRecoverAfterReenable()
    {
        var session = new Session(); var factory = new Factory(session) { FailNextOpen = true };
        using var source = new WindowsAudioSpectrumSource(factory); source.SetActive(true);
        Wait(() => source.Read().Error is not null);
        Assert.False(source.Read().IsAvailable); Assert.Empty(source.Read().Samples);
        source.SetActive(false); source.SetActive(true);
        Wait(() => source.Read().IsAvailable);
        Assert.Null(source.Read().Error);
    }

    [Fact]
    public void DisposeClearsDataAndReleasesTheSessionAndApartmentOnTheWorker()
    {
        var session = new Session(); var factory = new Factory(session); var source = new WindowsAudioSpectrumSource(factory);
        source.SetActive(true); Wait(() => source.Read().IsAvailable);
        source.Dispose(); source.Dispose(); source.SetActive(true);
        Wait(() => session.Disposals == 1 && factory.ApartmentDisposals == 1);
        Assert.False(source.Read().IsAvailable); Assert.Empty(source.Read().Samples); Assert.Equal(1, factory.Opens);
        Assert.Equal(factory.WorkerThread, factory.ApartmentDisposeThread);
    }

    [Fact]
    public void InvalidProducerCountsAreUnavailableAndReleased()
    {
        var session = new Session { InvalidCount = true }; using var source = new WindowsAudioSpectrumSource(new Factory(session));
        source.SetActive(true); Wait(() => source.Read().Error is not null);
        Assert.False(source.Read().IsAvailable); Assert.Equal(1, session.Disposals);
    }

    [Fact]
    public void MemoryWindowPadsWrapsSanitizesAndDoesNotExposeMutableStorage()
    {
        var ring = new AudioSampleWindow(4); ring.Append([.5f]); var first = ring.Snapshot(48000);
        Assert.Equal(new[] { 0, 0, 0, .5f }, first.Samples);
        ring.Append([float.NaN, 2f, -2f, float.PositiveInfinity, .75f]);
        Assert.Equal(new[] { 1f, -1f, 0, .75f }, ring.Snapshot(48000).Samples);
        Assert.Equal(.5f, first.Samples[^1]); Assert.IsAssignableFrom<IReadOnlyList<float>>(first.Samples);
        Assert.Throws<NotSupportedException>(() => ((IList<float>)first.Samples)[0] = 1);
        ring.Clear(); Assert.All(ring.Snapshot(44100).Samples, sample => Assert.Equal(0, sample));
    }

    [Theory]
    [InlineData(8)] [InlineData(16)] [InlineData(24)] [InlineData(32)]
    public void PcmIntegerFormatsDecodeSignedExtremes(int bits)
    {
        using var memory = FormatMemory.Pcm(bits);
        var format = AudioPcmFormat.Read(memory.Pointer); var width = bits / 8;
        var bytes = new byte[width * 3];
        if (bits == 8) { bytes[0] = 0; bytes[1] = 128; bytes[2] = 255; }
        else
        {
            bytes[width - 1] = 0x80;
            Array.Fill(bytes, (byte)0xFF, width * 2, width); bytes[^1] = 0x7F;
        }
        var samples = new float[3]; format.Decode(bytes, samples);
        Assert.Equal(-1, samples[0]); Assert.Equal(0, samples[1]); Assert.InRange(samples[2], .99f, 1f);
    }

    [Theory]
    [InlineData(32)] [InlineData(64)]
    public void FloatingFormatsDownmixAndSanitize(int bits)
    {
        using var memory = FormatMemory.Pcm(bits, channels: 2, floating: true);
        var format = AudioPcmFormat.Read(memory.Pointer); var width = bits / 8;
        var bytes = new byte[width * 6];
        var values = new[] { .5, -.25, double.NaN, double.PositiveInfinity, 2d, -2d };
        for (var index = 0; index < values.Length; index++)
            if (bits == 32) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * width), (float)values[index]);
            else BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(index * width), values[index]);
        var samples = new float[3]; format.Decode(bytes, samples);
        Assert.Equal(new[] { .125f, 0, 0 }, samples);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void ExtensiblePcmAndFloatUseTheSubformatRatherThanTheTag(bool floating)
    {
        using var memory = FormatMemory.Pcm(32, floating: floating, extensible: true);
        var format = AudioPcmFormat.Read(memory.Pointer);
        Assert.Equal(floating, format.Floating); Assert.Equal(32, format.Bits); Assert.Equal(48000, format.SampleRate);
    }

    [Theory]
    [InlineData(0, 16, 2)] [InlineData(33, 16, 66)] [InlineData(2, 20, 5)] [InlineData(2, 16, 2)]
    public void InvalidChannelWidthAndAlignmentAreRejected(int channels, int bits, int alignment)
    {
        using var memory = FormatMemory.Pcm(bits, channels);
        Marshal.WriteInt16(memory.Pointer, 12, (short)alignment);
        Assert.Throws<InvalidOperationException>(() => AudioPcmFormat.Read(memory.Pointer));
    }

    [Fact]
    public void UnknownExtensibleSubformatsAndTruncatedBuffersAreRejected()
    {
        using var memory = FormatMemory.Pcm(32, extensible: true);
        Marshal.StructureToPtr(Guid.Empty, nint.Add(memory.Pointer, 24), false);
        Assert.Throws<InvalidOperationException>(() => AudioPcmFormat.Read(memory.Pointer));
        Assert.Throws<ArgumentException>(() => new AudioPcmFormat(2, 48000, 16, 4, false).Decode(new byte[3], new float[1]));
    }

    private static void Wait(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(4)), "Audio fixture timed out.");
    private sealed class Factory(params Session[] sessions) : IAudioLoopbackFactory
    {
        private readonly ConcurrentQueue<Session> _sessions = new(sessions);
        public int Opens, Enters, WorkerThread, ApartmentDisposals, ApartmentDisposeThread;
        public bool FailNextOpen;
        public IDisposable EnterWorker()
        {
            Interlocked.Increment(ref Enters); WorkerThread = Environment.CurrentManagedThreadId;
            Assert.Equal(ApartmentState.MTA, Thread.CurrentThread.GetApartmentState());
            return new ReleaseAction(() => { ApartmentDisposeThread = Environment.CurrentManagedThreadId; Interlocked.Increment(ref ApartmentDisposals); });
        }
        public IAudioLoopbackSession Open()
        {
            Interlocked.Increment(ref Opens);
            if (FailNextOpen) { FailNextOpen = false; throw new InvalidOperationException("fixture unavailable"); }
            var session = _sessions.TryDequeue(out var queued) ? queued : new Session();
            session.OpenThread = Environment.CurrentManagedThreadId; return session;
        }
    }
    private sealed class Session : IAudioLoopbackSession
    {
        public ConcurrentQueue<(float[] Samples, bool Discontinuous)> Packets { get; } = new();
        public int Reads, Disposals, OpenThread, DisposeThread;
        public bool CurrentDefault = true, InvalidCount;
        public Action? BlockRead;
        public int SampleRate { get; init; } = 48000;
        public bool IsCurrentDefault => CurrentDefault;
        public AudioLoopbackPacket Read(float[] destination)
        {
            Interlocked.Increment(ref Reads); var block = Interlocked.Exchange(ref BlockRead, null); block?.Invoke();
            if (InvalidCount) return new(destination.Length + 1);
            if (!Packets.TryDequeue(out var value)) return default;
            value.Samples.CopyTo(destination, 0); return new(value.Samples.Length, value.Discontinuous);
        }
        public void Dispose() { DisposeThread = Environment.CurrentManagedThreadId; Interlocked.Increment(ref Disposals); }
    }
    private sealed class ReleaseAction(Action release) : IDisposable { public void Dispose() => release(); }
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(long milliseconds) => Interlocked.Add(ref _ticks, milliseconds);
    }
    private sealed class FormatMemory : IDisposable
    {
        public nint Pointer { get; } = Marshal.AllocCoTaskMem(40);
        private FormatMemory() => Marshal.Copy(new byte[40], 0, Pointer, 40);
        public static FormatMemory Pcm(int bits, int channels = 1, bool floating = false, bool extensible = false)
        {
            var value = new FormatMemory();
            Marshal.WriteInt16(value.Pointer, 0, unchecked((short)(extensible ? 0xFFFE : floating ? 3 : 1)));
            Marshal.WriteInt16(value.Pointer, 2, (short)channels); Marshal.WriteInt32(value.Pointer, 4, 48000);
            Marshal.WriteInt16(value.Pointer, 12, (short)(channels * (bits / 8))); Marshal.WriteInt16(value.Pointer, 14, (short)bits);
            if (extensible)
            {
                Marshal.WriteInt16(value.Pointer, 16, 22); Marshal.WriteInt16(value.Pointer, 18, (short)bits);
                Marshal.StructureToPtr(new Guid(floating ? "00000003-0000-0010-8000-00AA00389B71" : "00000001-0000-0010-8000-00AA00389B71"), nint.Add(value.Pointer, 24), false);
            }
            return value;
        }
        public void Dispose() => Marshal.FreeCoTaskMem(Pointer);
    }
}
