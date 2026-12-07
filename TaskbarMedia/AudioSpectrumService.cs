using System.Runtime.InteropServices;

namespace TaskbarMedia;

/// <summary>
/// Pure WASAPI Loopback COM audio analyzer: captures system render audio ONLY while Start() is active
/// (when the panel is open and playing) and stops/releases immediately on Stop() for 0% idle CPU.
/// </summary>
internal sealed class AudioSpectrumService : IDisposable
{
    private const int BandCount = 12;
    private static readonly double[] BandHz = { 60, 100, 160, 250, 400, 630, 1000, 1600, 2500, 4000, 6000, 8500 };

    private readonly object _lock = new();
    private readonly float[] _bands = new float[BandCount];
    private float _bass;
    private volatile bool _running;
    private Thread? _thread;

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(CaptureLoop) { IsBackground = true, Name = "TaskbarMedia.Spectrum" };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread = null;
        lock (_lock)
        {
            Array.Clear(_bands);
            _bass = 0f;
        }
    }

    public void CopySpectrum(float[] dest, out float bass)
    {
        lock (_lock)
        {
            int len = Math.Min(dest.Length, _bands.Length);
            Array.Copy(_bands, dest, len);
            bass = _bass;
        }
    }

    public void Dispose() => Stop();

    private void CaptureLoop()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        IntPtr mixFmtPtr = IntPtr.Zero;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device) != 0 || device == null)
                return;

            var iidClient = typeof(IAudioClient).GUID;
            if (device.Activate(ref iidClient, 23, IntPtr.Zero, out object clientObj) != 0 || clientObj is not IAudioClient ac)
                return;
            client = ac;

            if (client.GetMixFormat(out mixFmtPtr) != 0 || mixFmtPtr == IntPtr.Zero)
                return;

            ushort formatTag = (ushort)Marshal.ReadInt16(mixFmtPtr, 0);
            ushort channels = (ushort)Marshal.ReadInt16(mixFmtPtr, 2);
            int sampleRate = Marshal.ReadInt32(mixFmtPtr, 4);
            ushort bits = (ushort)Marshal.ReadInt16(mixFmtPtr, 14);
            bool isFloat = bits == 32 && (formatTag == 3 || formatTag == 0xFFFE);
            if (channels == 0 || sampleRate <= 0) return;

            const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
            if (client.Initialize(0 /* Shared */, AUDCLNT_STREAMFLAGS_LOOPBACK, 400_000 /* 40ms */, 0, mixFmtPtr, IntPtr.Zero) != 0)
                return;

            var iidCapture = typeof(IAudioCaptureClient).GUID;
            if (client.GetService(ref iidCapture, out object capObj) != 0 || capObj is not IAudioCaptureClient cc)
                return;
            capture = cc;

            if (client.Start() != 0) return;

            const int WindowSize = 256;
            var monoWindow = new float[WindowSize];
            var rawFloats = new float[4096];
            var rawShorts = new short[4096];
            var localBands = new float[BandCount];

            while (_running)
            {
                Thread.Sleep(28);
                if (!_running) break;

                bool gotAudio = false;
                while (_running && capture.GetNextPacketSize(out uint packetFrames) == 0 && packetFrames > 0)
                {
                    if (capture.GetBuffer(out IntPtr dataPtr, out uint frames, out uint flags, out _, out _) != 0)
                        break;

                    try
                    {
                        bool silent = (flags & 0x2 /* AUDCLNT_BUFFERFLAGS_SILENT */) != 0;
                        int n = (int)frames;
                        int totalSamples = n * channels;

                        if (!silent && n > 0 && dataPtr != IntPtr.Zero)
                        {
                            gotAudio = true;
                            if (isFloat)
                            {
                                if (rawFloats.Length < totalSamples) rawFloats = new float[totalSamples];
                                Marshal.Copy(dataPtr, rawFloats, 0, totalSamples);
                                int copyCount = Math.Min(n, WindowSize);
                                int startFrame = Math.Max(0, n - copyCount);
                                for (int i = 0; i < copyCount; i++)
                                {
                                    float sum = 0;
                                    int baseIdx = (startFrame + i) * channels;
                                    for (int c = 0; c < channels; c++) sum += rawFloats[baseIdx + c];
                                    monoWindow[i] = sum / channels;
                                }
                            }
                            else if (bits == 16)
                            {
                                if (rawShorts.Length < totalSamples) rawShorts = new short[totalSamples];
                                Marshal.Copy(dataPtr, rawShorts, 0, totalSamples);
                                int copyCount = Math.Min(n, WindowSize);
                                int startFrame = Math.Max(0, n - copyCount);
                                for (int i = 0; i < copyCount; i++)
                                {
                                    float sum = 0;
                                    int baseIdx = (startFrame + i) * channels;
                                    for (int c = 0; c < channels; c++) sum += rawShorts[baseIdx + c] / 32768f;
                                    monoWindow[i] = sum / channels;
                                }
                            }
                        }
                    }
                    finally
                    {
                        capture.ReleaseBuffer(frames);
                    }
                }

                float bassNow = 0f;
                if (gotAudio)
                {
                    for (int b = 0; b < BandCount; b++)
                    {
                        double mag = Goertzel(monoWindow, WindowSize, BandHz[b], sampleRate);
                        float norm = Math.Clamp((float)(Math.Log10(1 + mag * 14.0) * 0.85), 0f, 1f);
                        localBands[b] = norm > localBands[b]
                            ? localBands[b] * 0.35f + norm * 0.65f
                            : localBands[b] * 0.72f + norm * 0.28f;
                    }
                    bassNow = (localBands[0] + localBands[1] + localBands[2]) / 3f;
                }
                else
                {
                    for (int b = 0; b < BandCount; b++) localBands[b] *= 0.78f;
                }

                lock (_lock)
                {
                    Array.Copy(localBands, _bands, BandCount);
                    _bass = gotAudio ? _bass * 0.4f + bassNow * 0.6f : _bass * 0.78f;
                }
            }

            client.Stop();
        }
        catch (Exception)
        {
            // Audio device changed or unavailable; exit cleanly.
        }
        finally
        {
            if (mixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFmtPtr);
        }
    }

    private static double Goertzel(float[] samples, int count, double targetHz, int sampleRate)
    {
        double k = 0.5 + (count * targetHz / sampleRate);
        double omega = (2.0 * Math.PI * k) / count;
        double coeff = 2.0 * Math.Cos(omega);
        double q0 = 0, q1 = 0, q2 = 0;
        for (int i = 0; i < count; i++)
        {
            q0 = coeff * q1 - q2 + samples[i];
            q2 = q1;
            q1 = q0;
        }
        double power = q1 * q1 + q2 * q2 - q1 * q2 * coeff;
        return Math.Sqrt(Math.Max(0, power)) / (count * 0.5);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr format, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint numBufferFrames);
        [PreserveSig] int GetStreamLatency(out long hnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr deviceFormat);
        [PreserveSig] int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint numFramesToRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint numFramesInNextPacket);
    }
}
