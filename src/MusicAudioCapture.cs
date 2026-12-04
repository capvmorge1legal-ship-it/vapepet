using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

internal readonly record struct MusicAudioFrame(long Time, float Energy, float Bass, float Mid, float Treble,
    float Activity, long BeatTime, float BeatStrength, float Bpm = 0, float TempoConfidence = 0);

internal sealed class MusicAudioCapture
{
    const uint Loopback = 0x00020000, EventCallback = 0x00040000;
    const uint Discontinuity = 1, Silent = 2;
    readonly object frameLock = new();
    MusicAudioFrame latest;
    CancellationTokenSource cancellation;
    Task worker;
    int generation;
    int captureErrors;

    public int CaptureErrors => Volatile.Read(ref captureErrors);
    public void ResetAnalysis()
    {
        lock (frameLock)
        {
            Interlocked.Increment(ref generation);
            latest = default;
        }
    }

    public MusicAudioFrame Read()
    {
        lock (frameLock) return latest;
    }

    // Called on the UI thread. A stopped worker releases its endpoint before a new one starts.
    public void SetEnabled(bool enabled)
    {
        if (worker?.IsCompleted == true)
        {
            cancellation.Dispose();
            cancellation = null;
            worker = null;
        }
        if (!enabled)
        {
            cancellation?.Cancel();
            lock (frameLock) latest = default;
        }
        else if (worker == null)
        {
            cancellation = new CancellationTokenSource();
            CancellationToken stop = cancellation.Token;
            worker = Task.Run(() => CaptureLoop(stop));
        }
    }

    public void Shutdown()
    {
        SetEnabled(false);
        if (worker != null)
        {
            CancellationTokenSource source = cancellation;
            _ = worker.ContinueWith(_ => source.Dispose(), TaskScheduler.Default);
        }
    }

    void Publish(CancellationToken stop, MusicAudioFrame frame, int? captureGeneration = null)
    {
        lock (frameLock)
            if (!stop.IsCancellationRequested && (captureGeneration == null || captureGeneration == generation)) latest = frame;
    }

    void CaptureLoop(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { CaptureEndpoint(stop); }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException or
                NotSupportedException or InvalidCastException) { Interlocked.Increment(ref captureErrors); }
            finally { Publish(stop, default); }
            if (stop.WaitHandle.WaitOne(1250)) return;
        }
    }

    void CaptureEndpoint(CancellationToken stop)
    {
        DeviceEnumerator enumerator = null;
        Device device = null;
        AudioClient client = null;
        CaptureClient capture = null;
        IntPtr format = IntPtr.Zero;
        bool started = false;
        using var audioReady = new AutoResetEvent(false);
        WaitHandle[] events = { stop.WaitHandle, audioReady };
        try
        {
            enumerator = (DeviceEnumerator)new MMDeviceEnumerator();
            // eRender, eMultimedia. Activate only the playback endpoint.
            Check(enumerator.GetDefaultAudioEndpoint(0, 1, out device));
            Check(device.GetId(out string endpointId));
            Guid iid = typeof(AudioClient).GUID;
            Check(device.Activate(ref iid, 23, IntPtr.Zero, out object audioClient));
            client = (AudioClient)audioClient;
            Check(client.GetMixFormat(out format));
            var analyzer = new Analyzer(format);
            Check(client.Initialize(0, Loopback | EventCallback, 0, 0, format, IntPtr.Zero));
            iid = typeof(CaptureClient).GUID;
            Check(client.GetService(ref iid, out object captureClient));
            capture = (CaptureClient)captureClient;
            Check(client.SetEventHandle(audioReady.SafeWaitHandle.DangerousGetHandle()));
            if (stop.IsCancellationRequested) return;
            Check(client.Start());
            started = true;

            long lastFrame = Environment.TickCount64;
            long nextEndpointCheck = lastFrame + 2000;
            int currentGeneration = Volatile.Read(ref generation);
            Publish(stop, new MusicAudioFrame(lastFrame, 0, 0, 0, 0, 0, 0, 0), currentGeneration);
            while (WaitHandle.WaitAny(events, 180) != 0 && !stop.IsCancellationRequested)
            {
                int requestedGeneration = Volatile.Read(ref generation);
                if (requestedGeneration != currentGeneration)
                {
                    analyzer.ResetWindow();
                    currentGeneration = requestedGeneration;
                }
                for (int packet = 0; packet < 32 && !stop.IsCancellationRequested; packet++)
                {
                    Check(capture.GetNextPacketSize(out uint frames));
                    if (frames == 0) break;
                    int result = capture.GetBuffer(out IntPtr data, out frames, out uint flags,
                        IntPtr.Zero, IntPtr.Zero);
                    Check(result);
                    if (result != 0) break; // AUDCLNT_S_BUFFER_EMPTY: nothing to release.
                    try
                    {
                        if ((flags & Discontinuity) != 0) analyzer.ResetWindow();
                        // Feed zeros for silent packets, whose data pointer is not valid.
                        analyzer.Add((flags & Silent) != 0 ? IntPtr.Zero : data, (int)frames);
                        if (analyzer.TryRead(out MusicAudioFrame analysis))
                        {
                            lastFrame = analysis.Time;
                            Publish(stop, analysis, currentGeneration);
                        }
                    }
                    finally { Check(capture.ReleaseBuffer(frames)); }
                }

                long now = Environment.TickCount64;
                if (now - lastFrame >= 180)
                {
                    analyzer.ResetWindow();
                    lastFrame = now;
                    Publish(stop, new MusicAudioFrame(now, 0, 0, 0, 0, 0, 0, 0), currentGeneration);
                }
                if (now >= nextEndpointCheck)
                {
                    if (!IsDefaultEndpoint(enumerator, endpointId)) return;
                    nextEndpointCheck = now + 2000;
                }
            }
        }
        finally
        {
            if (started) _ = client.Stop();
            Release(capture);
            Release(client);
            if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
            Release(device);
            Release(enumerator);
        }
    }

    static bool IsDefaultEndpoint(DeviceEnumerator enumerator, string endpointId)
    {
        Device current = null;
        try
        {
            Check(enumerator.GetDefaultAudioEndpoint(0, 1, out current));
            Check(current.GetId(out string id));
            return string.Equals(endpointId, id, StringComparison.Ordinal);
        }
        finally { Release(current); }
    }

    static void Check(int result)
    {
        if (result < 0) throw new COMException("WASAPI", result);
    }

    static void Release(object instance)
    {
        if (instance != null) Marshal.ReleaseComObject(instance);
    }

    internal sealed class Analyzer
    {
        const ushort Pcm = 1, Float = 3;
        const int Extensible = 0xfffe;
        const float SilenceFloor = .0025f;
        static readonly Guid PcmFormat = new("00000001-0000-0010-8000-00aa00389b71");
        static readonly Guid FloatFormat = new("00000003-0000-0010-8000-00aa00389b71");
        readonly int channels, block, sampleBytes, stride, window;
        readonly bool floating;
        readonly Func<long> clock;
        readonly MusicTempo tempo = new();
        readonly float bassAlpha, bodyAlpha;
        readonly float[] bassFilter, bodyFilter;
        int samples, skip;
        float fullPower, bassPower, midPower, highPower;
        float baseline, previous, activity;
        long lastBeat, publishedBeat, windowTime;
        float beatStrength;
        MusicAudioFrame pending;

        public Analyzer(IntPtr format, Func<long> clock = null)
        {
            this.clock = clock ?? (() => Environment.TickCount64);
            int kind = (ushort)Marshal.ReadInt16(format, 0);
            channels = (ushort)Marshal.ReadInt16(format, 2);
            int rate = Marshal.ReadInt32(format, 4);
            block = (ushort)Marshal.ReadInt16(format, 12);
            int bits = (ushort)Marshal.ReadInt16(format, 14);
            if (kind == Extensible && Marshal.ReadInt16(format, 16) >= 22)
            {
                Guid subformat = Marshal.PtrToStructure<Guid>(IntPtr.Add(format, 24));
                kind = subformat == FloatFormat ? Float : subformat == PcmFormat ? Pcm : 0;
            }
            floating = kind == Float;
            sampleBytes = bits / 8;
            if (channels is < 1 or > 32 || rate is < 8000 or > 384000 || block != channels * sampleBytes ||
                !(floating && bits == 32 || kind == Pcm && bits is 16 or 24 or 32))
                throw new NotSupportedException("Unsupported WASAPI playback format.");

            stride = Math.Max(1, rate / 48000);
            float analysisRate = (float)rate / stride;
            window = (int)(analysisRate / 40);
            bassAlpha = 1 - MathF.Exp(-2 * MathF.PI * 180 / analysisRate);
            bodyAlpha = 1 - MathF.Exp(-2 * MathF.PI * 2000 / analysisRate);
            bassFilter = new float[channels];
            bodyFilter = new float[channels];
        }

        public void ResetWindow()
        {
            Array.Clear(bassFilter);
            Array.Clear(bodyFilter);
            skip = samples = 0;
            fullPower = bassPower = midPower = highPower = 0;
            previous = baseline = activity = beatStrength = 0;
            lastBeat = publishedBeat = windowTime = 0;
            pending = default;
            tempo.Reset();
        }

        public unsafe void Add(IntPtr buffer, int frames)
        {
            for (; skip < frames; skip += stride)
            {
                byte* sample = buffer == IntPtr.Zero ? null : (byte*)buffer + skip * block;
                for (int channel = 0; channel < channels; channel++)
                {
                    float value = 0;
                    if (sample != null)
                    {
                        value = ReadSample(sample);
                        sample += sampleBytes;
                    }
                    float bass = bassFilter[channel] += bassAlpha * (value - bassFilter[channel]);
                    float body = bodyFilter[channel] += bodyAlpha * (value - bodyFilter[channel]);
                    float mid = body - bass, high = value - body;
                    fullPower += value * value;
                    bassPower += bass * bass;
                    midPower += mid * mid;
                    highPower += high * high;
                }
                if (++samples == window) CompleteWindow();
            }
            skip -= frames;
        }

        unsafe float ReadSample(byte* sample)
        {
            if (floating)
            {
                float value = Unsafe.ReadUnaligned<float>(sample);
                return float.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;
            }
            return sampleBytes switch
            {
                2 => Unsafe.ReadUnaligned<short>(sample) / 32768f,
                3 => ((sample[0] << 8) | (sample[1] << 16) | (sample[2] << 24)) / 2147483648f,
                _ => Unsafe.ReadUnaligned<int>(sample) / 2147483648f
            };
        }

        void CompleteWindow()
        {
            float count = window * channels;
            float energy = MathF.Sqrt(fullPower / count), bass = MathF.Sqrt(bassPower / count);
            float mid = MathF.Sqrt(midPower / count), treble = MathF.Sqrt(highPower / count);
            float signal = bass * .7f + energy * .3f;
            float rise = Math.Max(0, signal - previous);
            float floor = Math.Max(.004f, baseline);
            long now = clock();
            if (windowTime == 0 || now - windowTime > 250)
                windowTime = now;
            else
                windowTime += 25; // 40 analysis windows per second, including batched WASAPI packets.
            if (energy >= SilenceFloor && signal > floor * 1.22f && rise > Math.Max(.0025f, floor * .14f) &&
                (lastBeat == 0 || windowTime - lastBeat >= 175))
            {
                lastBeat = windowTime;
                publishedBeat = now;
                beatStrength = Math.Clamp(rise / floor, .20f, 1f);
                tempo.Observe(windowTime);
            }
            baseline += (signal - baseline) * .045f;
            previous = signal;
            float drive = Math.Clamp(rise / floor * 1.4f, 0, 1);
            activity += (drive - activity) * (drive > activity ? .14f : .03f);
            MusicTempoFrame estimate = tempo.Read(windowTime);
            pending = new MusicAudioFrame(now, energy >= SilenceFloor ? energy : 0,
                bass, mid, treble, activity, publishedBeat, beatStrength, estimate.Bpm, estimate.Confidence);
            samples = 0;
            fullPower = bassPower = midPower = highPower = 0;
        }

        public bool TryRead(out MusicAudioFrame frame)
        {
            frame = pending;
            pending = default;
            return frame.Time != 0;
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface DeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out Device device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Device
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface AudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long duration, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, IntPtr format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface CaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr position, IntPtr time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
