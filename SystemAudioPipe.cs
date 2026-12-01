using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace EnigmaControl;

internal sealed class SystemAudioPipe : IDisposable
{
    internal const string Selector = "@enigma-system";
    private readonly string _name = "enigma-snap-" + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<RawFormat> _format = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _worker;
    internal RawFormat Format { get; private set; } = null!;
    internal string PipePath => @"\\.\pipe\" + _name;

    internal sealed record RawFormat(string EncoderFormat, int Rate, int Channels, int BytesPerFrame);

    private SystemAudioPipe() => _worker = Task.Run(Capture);

    internal static async Task<SystemAudioPipe> OpenAsync()
    {
        var pipe = new SystemAudioPipe();
        try
        {
            pipe.Format = await pipe._format.Task.WaitAsync(TimeSpan.FromSeconds(6));
            return pipe;
        }
        catch (Exception error)
        {
            pipe.Dispose();
            throw new InvalidOperationException("Could not open the default Windows audio output.", error);
        }
    }

    private void Capture()
    {
        WindowsVolume.IMMDeviceEnumerator? enumerator = null;
        WindowsVolume.IMMDevice? device = null;
        object? audio = null, packets = null;
        IntPtr mix = IntPtr.Zero;
        IAudioClient? client = null;
        var started = false;
        try
        {
            using var pipe = new NamedPipeServerStream(_name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 0, 32768);
            enumerator = (WindowsVolume.IMMDeviceEnumerator)new WindowsVolume.MMDeviceEnumerator();
            Check(enumerator.GetDefaultAudioEndpoint(WindowsVolume.DataFlow.Render, WindowsVolume.Role.Multimedia, out device));
            var iid = typeof(IAudioClient).GUID;
            Check(device.Activate(ref iid, 23, IntPtr.Zero, out audio));
            client = (IAudioClient)audio;
            Check(client.GetMixFormat(out mix));
            var format = ParseFormat(mix);
            Check(client.Initialize(0, 0x00020000, 1_000_000, 0, mix, IntPtr.Zero));
            iid = typeof(ICaptureClient).GUID;
            Check(client.GetService(ref iid, out packets));
            _format.TrySetResult(format);
            pipe.WaitForConnectionAsync(_stop.Token).GetAwaiter().GetResult();
            Check(client.Start());
            started = true;
            StreamPackets((ICaptureClient)packets, pipe, format);
        }
        catch (Exception error) when (error is COMException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            _format.TrySetException(error);
        }
        finally
        {
            if (started) client?.Stop();
            if (mix != IntPtr.Zero) Marshal.FreeCoTaskMem(mix);
            foreach (var item in new[] { packets, audio, device, enumerator })
                if (item is not null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
        }
    }

    private void StreamPackets(ICaptureClient packets, Stream pipe, RawFormat format)
    {
        var clock = Stopwatch.StartNew();
        var silence = new byte[format.Rate / 25 * format.BytesPerFrame];
        var samples = new byte[silence.Length];
        long written = 0;
        while (!_stop.IsCancellationRequested)
        {
            Check(packets.GetNextPacketSize(out var next));
            if (next == 0)
            {
                // Idle render endpoints can stop reporting packets. Preserve the timeline with silence.
                var due = (long)((clock.Elapsed.TotalSeconds - .025) * format.Rate) - written;
                var frames = (int)Math.Clamp(due, 0, silence.Length / format.BytesPerFrame);
                if (frames > 0)
                {
                    pipe.WriteAsync(silence.AsMemory(0, frames * format.BytesPerFrame), _stop.Token).AsTask().GetAwaiter().GetResult();
                    written += frames;
                }
                if (_stop.Token.WaitHandle.WaitOne(6)) return;
                continue;
            }

            Check(packets.GetBuffer(out var buffer, out var framesAvailable, out var flags, out _, out _));
            var count = checked((int)framesAvailable * format.BytesPerFrame);
            try
            {
                if (samples.Length < count) Array.Resize(ref samples, count);
                if ((flags & 2) != 0 || buffer == IntPtr.Zero) Array.Clear(samples, 0, count);
                else Marshal.Copy(buffer, samples, 0, count);
            }
            finally { Check(packets.ReleaseBuffer(framesAvailable)); }

            if (count > 0) pipe.WriteAsync(samples.AsMemory(0, count), _stop.Token).AsTask().GetAwaiter().GetResult();
            written += framesAvailable;
        }
    }

    private static RawFormat ParseFormat(IntPtr format)
    {
        var tag = Marshal.ReadInt16(format);
        if (tag == -2) tag = Marshal.ReadInt16(format, 24);
        var channels = Marshal.ReadInt16(format, 2);
        var rate = Marshal.ReadInt32(format, 4);
        var block = Marshal.ReadInt16(format, 12);
        var bits = Marshal.ReadInt16(format, 14);
        var raw = (tag, bits) switch { (3, 32) => "f32le", (1, 16) => "s16le", (1, 24) => "s24le", (1, 32) => "s32le", _ => null };
        if (raw is null || channels is < 1 or > 32 || rate is < 8000 or > 384000 || block != channels * bits / 8)
            throw new InvalidOperationException("Unsupported Windows audio mix format.");
        return new RawFormat(raw, rate, channels, block);
    }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    public void Dispose()
    {
        _stop.Cancel();
        _ = _worker.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long buffer, long periodicity, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint size);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int mode, IntPtr format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr buffer, out uint frames, out uint flags, out ulong position, out ulong timestamp);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
