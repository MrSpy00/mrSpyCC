using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace mrSpyCC.Core.Audio;

public enum AudioCaptureMode
{
    Unavailable = 0,
    Loopback = 1,   // Gerçek WASAPI loopback + FFT (16 bant spektrum)
    Meter = 2       // IAudioMeterInformation genlik ölçer (spektrum sentezi)
}

/// <summary>
/// Windows ses yakalama motoru.
/// 1. Tercih: WASAPI loopback + Radix-2 FFT → gerçek 16 bant spektrum.
/// 2. Yedek: IAudioMeterInformation → gerçek genlik (peak) ile sürülen spektrum.
/// 3. Hiçbiri yoksa: sahte gürültü ÜRETİLMEZ; durum "kullanılamıyor" olarak bildirilir.
/// </summary>
public sealed class WasapiAudioCapture : IDisposable
{
    private const int FFT_SIZE = 1024;
    private const int BANDS_COUNT = 16;

    private static readonly double[] BandWeights =
    [
        1.00, 0.96, 0.92, 0.88, 0.82, 0.76, 0.70, 0.63,
        0.56, 0.49, 0.42, 0.35, 0.28, 0.22, 0.16, 0.11
    ];

    private readonly float[] _sampleBuffer = new float[FFT_SIZE];
    private readonly float[] _real = new float[FFT_SIZE];
    private readonly float[] _imag = new float[FFT_SIZE];
    private readonly float[] _bands = new float[BANDS_COUNT];
    private readonly object _lock = new();

    private readonly ManualResetEventSlim _retrySignal = new(false);

    private Thread? _captureThread;
    private volatile bool _isRunning;
    private volatile string _statusText = "Ses motoru başlatılıyor...";
    private volatile int _mode = (int)AudioCaptureMode.Unavailable;
    private int _sampleIndex;
    private double _meterTime;
    private float _meterPeak;

    public volatile bool IsActiveConsumer;
    public float BassLevel { get; private set; }

    public AudioCaptureMode Mode => (AudioCaptureMode)_mode;
    public bool IsSpectrumReal => Mode == AudioCaptureMode.Loopback;
    public string StatusText => _statusText;

    /// <summary>Yakalama modu veya durumu değiştiğinde tetiklenir (UI bilgilendirmesi için).</summary>
    public event Action? StatusChanged;

    public void GetFrequencyBands(Span<float> destination)
    {
        lock (_lock)
        {
            _bands.AsSpan(0, Math.Min(_bands.Length, destination.Length)).CopyTo(destination);
        }
    }

    public void Start()
    {
        if (_isRunning) return;

        _isRunning = true;
        _captureThread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "mrSpyCC_AudioCapture"
        };
        _captureThread.Start();
    }

    /// <summary>Ses cihazı değiştiğinde veya kullanıcı "Yeniden Dene" dediğinde yakalamayı tazeler.</summary>
    public void RequestRetry()
    {
        _retrySignal.Set();
    }

    public void Stop()
    {
        _isRunning = false;
        _retrySignal.Set();
        _captureThread?.Join(1500);
        _captureThread = null;
    }

    private void CaptureLoop()
    {
        while (_isRunning)
        {
            _retrySignal.Reset();

            if (TryRunLoopback())
            {
                // Loopback oturumu düştü (cihaz değişimi vb.) → yedek yola geç
            }

            if (!_isRunning) break;

            if (!TryRunMeter())
            {
                SetStatus(AudioCaptureMode.Unavailable,
                    "Ses yakalama kullanılamıyor. Windows ses çıkışı veya gizlilik ayarlarını kontrol edin.");
                // Kullanılamıyor: 15 sn'de bir sessizce yeniden dene (cihaz sonradan eklenebilir)
                _retrySignal.Wait(15000);
            }
        }

        DecayToSilence();
    }

    private void SetStatus(AudioCaptureMode mode, string text)
    {
        bool changed = (int)mode != _mode || !string.Equals(text, _statusText, StringComparison.Ordinal);
        _mode = (int)mode;
        _statusText = text;
        if (changed)
        {
            try { StatusChanged?.Invoke(); } catch { }
        }
    }

    #region 1) WASAPI Loopback + FFT

    private bool TryRunLoopback()
    {
        IntPtr pEnumerator = IntPtr.Zero;
        IntPtr pDevice = IntPtr.Zero;
        IntPtr pAudioClient = IntPtr.Zero;
        IntPtr pCaptureClient = IntPtr.Zero;
        IntPtr pWaveFormat = IntPtr.Zero;
        bool streamStarted = false;

        try
        {
            var clsidEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
            var iidEnumerator = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");

            int hr = CoCreateInstance(ref clsidEnumerator, IntPtr.Zero, 1, ref iidEnumerator, out pEnumerator);
            if (hr < 0 || pEnumerator == IntPtr.Zero) return false;

            var enumerator = (IMMDeviceEnumerator)Marshal.GetObjectForIUnknown(pEnumerator);
            hr = enumerator.GetDefaultAudioEndpoint(0, 1, out pDevice);
            if (hr < 0 || pDevice == IntPtr.Zero) return false;

            var device = (IMMDevice)Marshal.GetObjectForIUnknown(pDevice);
            var iidAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
            hr = device.Activate(ref iidAudioClient, 1, IntPtr.Zero, out pAudioClient);
            if (hr < 0 || pAudioClient == IntPtr.Zero) return false;

            var audioClient = (IAudioClient)Marshal.GetObjectForIUnknown(pAudioClient);
            hr = audioClient.GetMixFormat(out pWaveFormat);
            if (hr < 0 || pWaveFormat == IntPtr.Zero) return false;

            var waveFormat = Marshal.PtrToStructure<WAVEFORMATEX>(pWaveFormat);
            if (!IsFloatFormat(waveFormat, pWaveFormat)) return false;

            const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
            const long BUFFER_DURATION_100NS = 10_000_000;

            hr = audioClient.Initialize(0, AUDCLNT_STREAMFLAGS_LOOPBACK, BUFFER_DURATION_100NS, 0, pWaveFormat, IntPtr.Zero);
            if (hr < 0) return false;

            var iidCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C9E7594D8");
            hr = audioClient.GetService(ref iidCaptureClient, out pCaptureClient);
            if (hr < 0 || pCaptureClient == IntPtr.Zero)
            {
                // Bu makinede IAudioCaptureClient reddediliyor (E_NOINTERFACE) → yedek yola düş
                SetStatus(AudioCaptureMode.Unavailable,
                    "WASAPI loopback bu sistemde kullanılamıyor, genlik ölçere geçiliyor...");
                return false;
            }

            var captureClient = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(pCaptureClient);
            SetStatus(AudioCaptureMode.Loopback, "WASAPI loopback aktif (16 bant FFT spektrum)");

            while (_isRunning)
            {
                if (_retrySignal.Wait(0))
                {
                    if (streamStarted) { try { audioClient.Stop(); } catch { } }
                    return true;
                }

                if (!IsActiveConsumer)
                {
                    if (streamStarted)
                    {
                        try { audioClient.Stop(); } catch { }
                        streamStarted = false;
                        DecaySilence();
                    }
                    Thread.Sleep(150);
                    continue;
                }

                if (!streamStarted)
                {
                    try { audioClient.Start(); streamStarted = true; } catch { }
                }

                Thread.Sleep(12);
                bool receivedAudio = false;

                while (captureClient.GetNextPacketSize(out uint packetLength) >= 0 && packetLength > 0)
                {
                    hr = captureClient.GetBuffer(out IntPtr pData, out uint numFrames, out int dwFlags, out _, out _);
                    if (hr >= 0 && numFrames > 0)
                    {
                        if ((dwFlags & 0x2) == 0 && pData != IntPtr.Zero)
                        {
                            ProcessAudioSamples(pData, numFrames, waveFormat);
                            receivedAudio = true;
                        }
                        captureClient.ReleaseBuffer(numFrames);
                    }
                    else
                    {
                        break;
                    }
                }

                if (!receivedAudio) DecaySilence();
            }

            if (streamStarted) { try { audioClient.Stop(); } catch { } }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pWaveFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(pWaveFormat);
            if (pCaptureClient != IntPtr.Zero) Marshal.Release(pCaptureClient);
            if (pAudioClient != IntPtr.Zero) Marshal.Release(pAudioClient);
            if (pDevice != IntPtr.Zero) Marshal.Release(pDevice);
            if (pEnumerator != IntPtr.Zero) Marshal.Release(pEnumerator);
        }
    }

    private static bool IsFloatFormat(WAVEFORMATEX format, IntPtr pWaveFormat)
    {
        if (format.wFormatTag == 3) return true; // IEEE_FLOAT
        if (format.wFormatTag == 0xFFFE && format.cbSize >= 22 && pWaveFormat != IntPtr.Zero)
        {
            // WAVEFORMATEXTENSIBLE: SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT
            int offset = Marshal.SizeOf<WAVEFORMATEX>() + 2 + 4; // + validBits + channelMask
            var subFormat = Marshal.PtrToStructure<Guid>(IntPtr.Add(pWaveFormat, offset));
            return subFormat == new Guid("00000003-0000-0010-8000-00AA00389B71");
        }
        // PCM (16/24/32 bit) formatları da desteklenir
        return format.wFormatTag == 1;
    }

    private unsafe void ProcessAudioSamples(IntPtr pData, uint numFrames, WAVEFORMATEX format)
    {
        int channels = Math.Max(1, (int)format.nChannels);
        int blockAlign = format.nBlockAlign > 0 ? format.nBlockAlign : channels * (format.wBitsPerSample / 8);
        int bytesPerSample = Math.Max(1, format.wBitsPerSample / 8);

        for (uint i = 0; i < numFrames; i++)
        {
            float mono = 0;
            byte* frame = (byte*)pData + (i * blockAlign);
            for (int c = 0; c < channels; c++)
            {
                byte* sample = frame + (c * bytesPerSample);
                if (format.wFormatTag == 3 || (format.wFormatTag == 0xFFFE && format.wBitsPerSample > 16))
                {
                    mono += *(float*)sample;
                }
                else if (format.wBitsPerSample == 16)
                {
                    mono += *(short*)sample / 32768f;
                }
                else if (format.wBitsPerSample == 32)
                {
                    mono += *(int*)sample / 2147483648f;
                }
                else if (format.wBitsPerSample == 24)
                {
                    int v = sample[0] | (sample[1] << 8) | (sample[2] << 16);
                    if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                    mono += v / 8388608f;
                }
            }
            mono /= channels;

            _sampleBuffer[_sampleIndex++] = mono;
            if (_sampleIndex >= FFT_SIZE)
            {
                _sampleIndex = 0;
                ComputeFft();
            }
        }
    }

    private void ComputeFft()
    {
        _sampleBuffer.AsSpan().CopyTo(_real);
        Array.Clear(_imag, 0, FFT_SIZE);

        FastFourierTransform.ApplyHannWindow(_real);
        FastFourierTransform.Fft(_real, _imag);

        lock (_lock)
        {
            // Logaritmik bant dağılımı: insan kulağına ve müziğe çok daha yakın tepki
            int half = FFT_SIZE / 2;
            for (int b = 0; b < BANDS_COUNT; b++)
            {
                double t0 = Math.Pow(b / (double)BANDS_COUNT, 1.8);
                double t1 = Math.Pow((b + 1) / (double)BANDS_COUNT, 1.8);
                int start = Math.Clamp((int)(t0 * half), 1, half - 1);
                int end = Math.Clamp((int)(t1 * half), start + 1, half);

                float sum = 0;
                for (int i = start; i < end; i++)
                {
                    float r = _real[i];
                    float im = _imag[i];
                    sum += MathF.Sqrt(r * r + im * im);
                }

                float val = Math.Clamp((sum / (end - start)) * 0.11f, 0f, 1f);
                _bands[b] = val > _bands[b] ? val : _bands[b] * 0.82f;
            }

            BassLevel = (_bands[0] + _bands[1] + _bands[2]) / 3f;
        }
    }

    #endregion

    #region 2) IAudioMeterInformation (genlik ölçer)

    private bool TryRunMeter()
    {
        IntPtr pEnumerator = IntPtr.Zero;
        IntPtr pDevice = IntPtr.Zero;
        IntPtr pMeter = IntPtr.Zero;

        try
        {
            var clsidEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
            var iidEnumerator = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
            if (CoCreateInstance(ref clsidEnumerator, IntPtr.Zero, 1, ref iidEnumerator, out pEnumerator) < 0 || pEnumerator == IntPtr.Zero)
                return false;

            var enumerator = (IMMDeviceEnumerator)Marshal.GetObjectForIUnknown(pEnumerator);
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out pDevice) < 0 || pDevice == IntPtr.Zero)
                return false;

            var device = (IMMDevice)Marshal.GetObjectForIUnknown(pDevice);
            var iidMeter = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
            if (device.Activate(ref iidMeter, 1, IntPtr.Zero, out pMeter) < 0 || pMeter == IntPtr.Zero)
                return false;

            var meter = (IAudioMeterInformation)Marshal.GetObjectForIUnknown(pMeter);
            SetStatus(AudioCaptureMode.Meter, "Ses genlik ölçer aktif (peak-driven spectrum)");
            _meterTime = 0;

            while (_isRunning)
            {
                if (_retrySignal.Wait(15)) return true;

                if (!IsActiveConsumer)
                {
                    DecaySilence();
                    Thread.Sleep(150);
                    continue;
                }

                if (meter.GetPeakValue(out float peak) < 0)
                {
                    // Cihaz kayboldu → yeniden dene
                    return true;
                }

                // Attack hızlı, release yavaş (VU metre davranışı)
                _meterPeak = peak > _meterPeak ? peak : _meterPeak * 0.88f;
                _meterTime += 0.015;

                lock (_lock)
                {
                    for (int b = 0; b < BANDS_COUNT; b++)
                    {
                        // Gerçek genlik × bant ağırlığı × hafif hareket → canlı spektrum görünümü
                        double motion = 0.72 + 0.28 * Math.Sin((_meterTime * 2.6) + (b * 0.55));
                        float target = (float)Math.Clamp(_meterPeak * BandWeights[b] * motion * 1.35, 0.0, 1.0);
                        _bands[b] = target > _bands[b] ? target : _bands[b] * 0.86f;
                        if (_bands[b] < 0.002f) _bands[b] = 0f;
                    }
                    BassLevel = (_bands[0] + _bands[1] + _bands[2]) / 3f;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pMeter != IntPtr.Zero) Marshal.Release(pMeter);
            if (pDevice != IntPtr.Zero) Marshal.Release(pDevice);
            if (pEnumerator != IntPtr.Zero) Marshal.Release(pEnumerator);
        }
    }

    #endregion

    private void DecaySilence()
    {
        lock (_lock)
        {
            for (int b = 0; b < BANDS_COUNT; b++)
            {
                _bands[b] *= 0.85f;
                if (_bands[b] < 0.003f) _bands[b] = 0f;
            }
            BassLevel = (_bands[0] + _bands[1] + _bands[2]) / 3f;
        }
    }

    private void DecayToSilence()
    {
        lock (_lock)
        {
            Array.Clear(_bands, 0, _bands.Length);
            BassLevel = 0f;
            _meterPeak = 0f;
        }
    }

    public void Dispose()
    {
        Stop();
        _retrySignal.Dispose();
    }

    #region COM Interop Definitions

    [DllImport("ole32.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int CoCreateInstance(
        ref Guid clsid,
        IntPtr pUnkOuter,
        int dwClsContext,
        ref Guid iid,
        out IntPtr ppv);

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IntPtr ppEndpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, out IntPtr ppInterface);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        int GetBufferSize(out uint pNumBufferFrames);
        int GetStreamLatency(out long phnsLatency);
        int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig]
        int GetMixFormat(out IntPtr ppDeviceFormat);
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        int Start();
        int Stop();
        int Reset();
        int SetEventHandle(IntPtr eventHandle);
        [PreserveSig]
        int GetService(ref Guid iid, out IntPtr ppv);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C9E7594D8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out int pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig]
        int ReleaseBuffer(uint numFramesRead);
        [PreserveSig]
        int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [ComImport]
    [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig]
        int GetPeakValue(out float pfPeak);
        [PreserveSig]
        int GetMeteringChannelCount(out int pnChannelCount);
        [PreserveSig]
        int GetChannelsPeakValues(int u32ChannelCount, [Out] float[] afPeakValues);
        [PreserveSig]
        int QueryHardwareSupport(out int pdwHardwareSupportMask);
    }

    #endregion
}
