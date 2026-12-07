using System.Runtime.InteropServices;
using Tantify.Core.Models;

namespace Tantify.Core.Services.AudioPlayer;

/// <summary>
/// Allocation-free stereo Freeverb DSP (8 parallel comb filters + 4 series allpass filters
/// per channel with stereo width decorrelation) operating inline on 16-bit stereo 44.1 kHz PCM.
/// Thread-safe parameter updates apply smoothly in realtime with zero playback interruption.
/// </summary>
public sealed class StereoReverbDsp
{
    private const int CombCount = 8;
    private const int AllpassCount = 4;
    private const int StereoSpread = 23;
    private const float FixedGain = 0.022f;
    private const float ScaleWet = 2.6f;
    private const float ScaleDry = 1.0f;
    private const float ScaleDamp = 0.42f;
    private const float ScaleRoom = 0.28f;
    private const float OffsetRoom = 0.70f;
    private const int ItdBufSize = 128;
    private const int ItdBufMask = ItdBufSize - 1;
    private const int ReflBufSize = 4096;
    private const int ReflBufMask = ReflBufSize - 1;

    private static readonly int[] CombTunings = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
    private static readonly int[] AllpassTunings = [556, 441, 341, 225];

    private readonly float[][] _combL = new float[CombCount][];
    private readonly float[][] _combR = new float[CombCount][];
    private readonly int[] _combIdxL = new int[CombCount];
    private readonly int[] _combIdxR = new int[CombCount];
    private readonly float[] _combStoreL = new float[CombCount];
    private readonly float[] _combStoreR = new float[CombCount];

    private readonly float[][] _allL = new float[AllpassCount][];
    private readonly float[][] _allR = new float[AllpassCount][];
    private readonly int[] _allIdxL = new int[AllpassCount];
    private readonly int[] _allIdxR = new int[AllpassCount];

    // Binaural 3D Spatial Delay, Early Reflections & Head-Shadow Filters
    private readonly float[] _itdBufL = new float[ItdBufSize];
    private readonly float[] _itdBufR = new float[ItdBufSize];
    private int _itdWriteIdx;
    private readonly float[] _reflBufL = new float[ReflBufSize];
    private readonly float[] _reflBufR = new float[ReflBufSize];
    private int _reflWriteIdx;

    private float _curDelayL, _curDelayR;
    private float _curGainL = 1f, _curGainR = 1f;
    private float _curAlphaL = 0.9f, _curAlphaR = 0.9f;
    private float _lpStateL, _lpStateR;
    private float _rearStateL, _rearStateR;
    private float _airStateL, _airStateR;

    private readonly object _stateLock = new();

    private float _wetMix;
    private float _roomSize = 0.75f;
    private float _damping = 0.45f;
    private float _volumeGain = 0.85f;
    private bool _muted;
    private bool _reverbEnabled;

    // Lock-free spatial targets
    private bool _spatialEnabled;
    private float _targetAzimuthDeg;
    private float _targetElevationDeg;
    private float _targetDistanceM = 2.4f;
    private float _targetOcclusion;
    private float _targetClarity = 0.72f;
    private float _targetReflections = 0.45f;
    private float _targetSpatialReverbMix = 0.45f;

    public StereoReverbDsp()
    {
        for (int i = 0; i < CombCount; i++)
        {
            _combL[i] = new float[CombTunings[i]];
            _combR[i] = new float[CombTunings[i] + StereoSpread];
        }
        for (int i = 0; i < AllpassCount; i++)
        {
            _allL[i] = new float[AllpassTunings[i]];
            _allR[i] = new float[AllpassTunings[i] + StereoSpread];
        }
    }

    public void UpdateEffects(AudioEffectsSettings fx)
    {
        var enabled = fx.ReverbPreset != ReverbPreset.Off && fx.ReverbWetMix > 0.01;
        var roomMul = fx.ReverbPreset switch
        {
            ReverbPreset.Room => 0.78f,
            ReverbPreset.Plate => 0.92f,
            ReverbPreset.Cathedral => 1.08f,
            _ => 1.0f
        };

        Volatile.Write(ref _reverbEnabled, enabled);
        Volatile.Write(ref _wetMix, (float)Math.Clamp(fx.ReverbWetMix, 0.0, 1.0));
        Volatile.Write(ref _roomSize, (float)Math.Clamp(fx.ReverbRoomSize * roomMul, 0.1, 1.0));
        Volatile.Write(ref _damping, (float)Math.Clamp(fx.ReverbDamping, 0.0, 1.0));

        Volatile.Write(ref _spatialEnabled, fx.SpatialEnabled);
        Volatile.Write(ref _targetAzimuthDeg, (float)Math.Clamp(fx.SpatialAzimuthDeg, -180.0, 180.0));
        Volatile.Write(ref _targetElevationDeg, (float)Math.Clamp(fx.SpatialElevationDeg, -90.0, 90.0));
        Volatile.Write(ref _targetDistanceM, (float)Math.Clamp(fx.SpatialDistanceMeters, 0.5, 12.0));
        Volatile.Write(ref _targetOcclusion, (float)Math.Clamp(fx.SpatialOcclusion, 0.0, 1.0));
        Volatile.Write(ref _targetClarity, (float)Math.Clamp(fx.SpatialClarity, 0.0, 1.0));
        Volatile.Write(ref _targetReflections, (float)Math.Clamp(fx.SpatialReflections, 0.0, 1.0));
        Volatile.Write(ref _targetSpatialReverbMix, (float)Math.Clamp(fx.SpatialReverbMix, 0.0, 1.0));
    }

    public void SetVolume(int volumePercent, bool muted = false)
    {
        Volatile.Write(ref _volumeGain, Math.Clamp(volumePercent, 0, 100) / 100f);
        Volatile.Write(ref _muted, muted);
    }

    public void ResetState()
    {
        lock (_stateLock)
        {
            for (int i = 0; i < CombCount; i++)
            {
                Array.Clear(_combL[i]);
                Array.Clear(_combR[i]);
                _combIdxL[i] = 0;
                _combIdxR[i] = 0;
                _combStoreL[i] = 0f;
                _combStoreR[i] = 0f;
            }
            for (int i = 0; i < AllpassCount; i++)
            {
                Array.Clear(_allL[i]);
                Array.Clear(_allR[i]);
                _allIdxL[i] = 0;
                _allIdxR[i] = 0;
            }
            Array.Clear(_itdBufL);
            Array.Clear(_itdBufR);
            Array.Clear(_reflBufL);
            Array.Clear(_reflBufR);
            _itdWriteIdx = 0;
            _reflWriteIdx = 0;
            _lpStateL = 0f;
            _lpStateR = 0f;
            _rearStateL = 0f;
            _rearStateR = 0f;
            _airStateL = 0f;
            _airStateR = 0f;
        }
    }

    public void ProcessInterleavedS16(byte[] pcmBytes, int byteCount)
    {
        var vol = Volatile.Read(ref _muted) ? 0f : Volatile.Read(ref _volumeGain);
        var reverbOn = Volatile.Read(ref _reverbEnabled);
        var wetAmount = Volatile.Read(ref _wetMix);
        var spatialOn = Volatile.Read(ref _spatialEnabled);

        var totalSamples = byteCount / 2;
        if (totalSamples < 2) return;

        if (!spatialOn && (!reverbOn || wetAmount <= 0.01f))
        {
            if (Math.Abs(vol - 1.0f) < 0.005f)
                return;

            var s16 = MemoryMarshal.Cast<byte, short>(pcmBytes.AsSpan(0, byteCount));
            for (int i = 0; i < s16.Length; i++)
            {
                s16[i] = (short)Math.Clamp((int)Math.Round(s16[i] * vol), -32768, 32767);
            }
            return;
        }

        // Spatial target derivation
        float targetDelayL = 0f, targetDelayR = 0f;
        float targetGainL = 1f, targetGainR = 1f;
        float targetAlphaL = 0.92f, targetAlphaR = 0.92f;
        float monoCollapse = 0f;
        float frontBackAtten = 0f;
        float elevBright = 0f;
        float distDirectGain = 1f;
        float reflMix = 0f;
        float effectiveWet = reverbOn ? wetAmount : 0f;
        float baseRoomSize = Volatile.Read(ref _roomSize);
        float baseDamping = Volatile.Read(ref _damping);
        float effectiveRoomSize = baseRoomSize;
        float effectiveDamping = baseDamping;
        float reverbCrossFeed = 1.0f; // 1.0 = classic mono sum; <1.0 = 3D directional reverb feed

        if (spatialOn)
        {
            float azRad = Volatile.Read(ref _targetAzimuthDeg) * (MathF.PI / 180f);
            float elRad = Volatile.Read(ref _targetElevationDeg) * (MathF.PI / 180f);
            float distM = Volatile.Read(ref _targetDistanceM);
            float occlusion = Volatile.Read(ref _targetOcclusion);
            float clarity = Volatile.Read(ref _targetClarity);
            float reflections = Volatile.Read(ref _targetReflections);
            float spatialReverb = Volatile.Read(ref _targetSpatialReverbMix);

            float cosEl = MathF.Cos(elRad);
            float sinEl = MathF.Sin(elRad);
            float pan = Math.Clamp(MathF.Sin(azRad) * cosEl, -1f, 1f);
            float frontBack = MathF.Cos(azRad) * cosEl; // +1 front, -1 back

            // Woodworth ITD (~0..30 samples at 44.1kHz)
            float absPan = MathF.Abs(pan);
            float itdSamples = (absPan + MathF.Asin(absPan) * 0.45f) * 20f;
            targetDelayL = pan > 0f ? itdSamples : 0f;
            targetDelayR = pan < 0f ? itdSamples : 0f;

            // ILD level difference + stereo focus collapse so full mix pans around head
            float nearBoost = 1f + 0.16f * absPan;
            float farCut = 1f - 0.56f * absPan;
            targetGainL = pan >= 0f ? farCut : nearBoost;
            targetGainR = pan <= 0f ? farCut : nearBoost;
            monoCollapse = 0.28f + 0.52f * absPan;

            // Head-shadow + occlusion + distance air low-pass cutoff
            float distNorm = Math.Clamp((distM - 0.5f) / 11.5f, 0f, 1f);
            float baseCut = 1.0f - occlusion * 0.86f - distNorm * 0.24f + clarity * 0.16f;
            targetAlphaL = Math.Clamp(baseCut - Math.Max(0f, pan) * 0.58f, 0.08f, 0.95f);
            targetAlphaR = Math.Clamp(baseCut - Math.Max(0f, -pan) * 0.58f, 0.08f, 0.95f);

            // Pinna front/back & elevation cues
            frontBackAtten = frontBack < 0f ? (-frontBack) * (0.48f - clarity * 0.18f) : 0f;
            elevBright = sinEl * 0.22f;

            // Distance inverse compression law + dearVR virtual acoustics room reverb send
            distDirectGain = 1f / (1f + 0.12f * Math.Max(0f, distM - 0.8f));
            reflMix = reflections * (0.14f + 0.34f * distNorm) * (1.15f - clarity * 0.45f);
            float spatialTail = spatialReverb * (0.24f + 0.50f * distNorm) + reflections * (0.08f + 0.16f * distNorm);
            effectiveWet = reverbOn
                ? Math.Clamp(spatialTail * 0.65f + wetAmount * 0.85f, 0f, 1f)
                : Math.Clamp(spatialTail, 0f, 0.95f);

            float spatialRoom = Math.Clamp(0.72f + distNorm * 0.18f + spatialReverb * 0.08f, 0.65f, 0.96f);
            float spatialDamp = Math.Clamp(0.32f + occlusion * 0.42f - clarity * 0.14f, 0.08f, 0.85f);
            effectiveRoomSize = reverbOn ? Math.Max(baseRoomSize, spatialRoom) : spatialRoom;
            effectiveDamping = reverbOn ? 0.5f * (baseDamping + spatialDamp) : spatialDamp;
            reverbCrossFeed = 0.48f; // Preserve 3D ear asymmetry inside the early reverb bloom
        }

        var room = OffsetRoom + effectiveRoomSize * ScaleRoom;
        var damp1 = effectiveDamping * ScaleDamp;
        var damp2 = 1.0f - damp1;
        var wet = effectiveWet * ScaleWet;
        var dry = Math.Max(0.45f, ScaleDry - effectiveWet * 0.32f);
        bool runReverbTank = reverbOn || (spatialOn && effectiveWet > 0.01f);

        lock (_stateLock)
        {
            var s16 = MemoryMarshal.Cast<byte, short>(pcmBytes.AsSpan(0, byteCount));
            for (int i = 0; i + 1 < s16.Length; i += 2)
            {
                float inL = s16[i] * (1.0f / 32768.0f);
                float inR = s16[i + 1] * (1.0f / 32768.0f);

                if (spatialOn)
                {
                    // Smooth per-sample ramp so interactive dragging is 100% click-free
                    const float smooth = 0.0025f;
                    _curDelayL += (targetDelayL - _curDelayL) * smooth;
                    _curDelayR += (targetDelayR - _curDelayR) * smooth;
                    _curGainL += (targetGainL - _curGainL) * smooth;
                    _curGainR += (targetGainR - _curGainR) * smooth;
                    _curAlphaL += (targetAlphaL - _curAlphaL) * smooth;
                    _curAlphaR += (targetAlphaR - _curAlphaR) * smooth;

                    float mid = 0.5f * (inL + inR);
                    float srcL = inL + (mid - inL) * monoCollapse;
                    float srcR = inR + (mid - inR) * monoCollapse;

                    int wIdx = _itdWriteIdx;
                    _itdBufL[wIdx] = srcL;
                    _itdBufR[wIdx] = srcR;

                    float delL = ReadFractional(_itdBufL, wIdx, _curDelayL);
                    float delR = ReadFractional(_itdBufR, wIdx, _curDelayR);
                    _itdWriteIdx = (wIdx + 1) & ItdBufMask;

                    // Head shadow + occlusion low-pass
                    _lpStateL += (delL - _lpStateL) * _curAlphaL;
                    _lpStateR += (delR - _lpStateR) * _curAlphaR;
                    float earL = _lpStateL * _curGainL;
                    float earR = _lpStateR * _curGainR;

                    // Rear-hemisphere pinna damping (darkens upper mids slightly when behind head)
                    _rearStateL += (earL - _rearStateL) * 0.24f;
                    _rearStateR += (earR - _rearStateR) * 0.24f;
                    if (frontBackAtten > 0.001f)
                    {
                        earL += (_rearStateL - earL) * frontBackAtten;
                        earR += (_rearStateR - earR) * frontBackAtten;
                    }

                    // Elevation high-shelf air cue (+up crispness, -down warmth)
                    _airStateL += (earL - _airStateL) * 0.42f;
                    _airStateR += (earR - _airStateR) * 0.42f;
                    earL += (earL - _airStateL) * elevBright;
                    earR += (earR - _airStateR) * elevBright;

                    // Early spatial room reflections (dearVR-style taps)
                    int rw = _reflWriteIdx;
                    _reflBufL[rw] = earL;
                    _reflBufR[rw] = earR;
                    if (reflMix > 0.005f)
                    {
                        float tapL = (_reflBufR[(rw - 487) & ReflBufMask] * 0.48f
                                    + _reflBufL[(rw - 839) & ReflBufMask] * 0.34f
                                    + _reflBufR[(rw - 1307) & ReflBufMask] * 0.26f
                                    + _reflBufL[(rw - 1811) & ReflBufMask] * 0.18f);
                        float tapR = (_reflBufL[(rw - 523) & ReflBufMask] * 0.48f
                                    + _reflBufR[(rw - 887) & ReflBufMask] * 0.34f
                                    + _reflBufL[(rw - 1361) & ReflBufMask] * 0.26f
                                    + _reflBufR[(rw - 1877) & ReflBufMask] * 0.18f);
                        inL = earL * distDirectGain + tapL * reflMix;
                        inR = earR * distDirectGain + tapR * reflMix;
                    }
                    else
                    {
                        inL = earL * distDirectGain;
                        inR = earR * distDirectGain;
                    }
                    _reflWriteIdx = (rw + 1) & ReflBufMask;
                }

                float mixedL, mixedR;
                if (runReverbTank && effectiveWet > 0.01f)
                {
                    float mainW = 2.0f - reverbCrossFeed;
                    float revInL = (inL * mainW + inR * reverbCrossFeed) * FixedGain;
                    float revInR = (inR * mainW + inL * reverbCrossFeed) * FixedGain;
                    float outL = 0f;
                    float outR = 0f;

                    for (int c = 0; c < CombCount; c++)
                    {
                        var bufL = _combL[c];
                        var idxL = _combIdxL[c];
                        var yL = bufL[idxL];
                        _combStoreL[c] = yL * damp2 + _combStoreL[c] * damp1;
                        bufL[idxL] = revInL + _combStoreL[c] * room;
                        if (++idxL >= bufL.Length) idxL = 0;
                        _combIdxL[c] = idxL;
                        outL += yL;

                        var bufR = _combR[c];
                        var idxR = _combIdxR[c];
                        var yR = bufR[idxR];
                        _combStoreR[c] = yR * damp2 + _combStoreR[c] * damp1;
                        bufR[idxR] = revInR + _combStoreR[c] * room;
                        if (++idxR >= bufR.Length) idxR = 0;
                        _combIdxR[c] = idxR;
                        outR += yR;
                    }

                    for (int a = 0; a < AllpassCount; a++)
                    {
                        var aBufL = _allL[a];
                        var aIdxL = _allIdxL[a];
                        var bufOutL = aBufL[aIdxL];
                        aBufL[aIdxL] = outL + bufOutL * 0.5f;
                        outL = bufOutL - outL;
                        if (++aIdxL >= aBufL.Length) aIdxL = 0;
                        _allIdxL[a] = aIdxL;

                        var aBufR = _allR[a];
                        var aIdxR = _allIdxR[a];
                        var bufOutR = aBufR[aIdxR];
                        aBufR[aIdxR] = outR + bufOutR * 0.5f;
                        outR = bufOutR - outR;
                        if (++aIdxR >= aBufR.Length) aIdxR = 0;
                        _allIdxR[a] = aIdxR;
                    }

                    mixedL = (outL * wet + inL * dry) * vol;
                    mixedR = (outR * wet + inR * dry) * vol;
                }
                else
                {
                    mixedL = inL * vol;
                    mixedR = inR * vol;
                }

                // Soft-clip saturation guard for warm peaks
                if (mixedL > 0.92f || mixedL < -0.92f) mixedL = MathF.Tanh(mixedL);
                if (mixedR > 0.92f || mixedR < -0.92f) mixedR = MathF.Tanh(mixedR);

                s16[i] = (short)Math.Clamp((int)MathF.Round(mixedL * 32767.0f), -32768, 32767);
                s16[i + 1] = (short)Math.Clamp((int)MathF.Round(mixedR * 32767.0f), -32768, 32767);
            }
        }
    }

    private static float ReadFractional(float[] ring, int writeIdx, float delaySamples)
    {
        if (delaySamples <= 0.001f)
            return ring[writeIdx];
        int i0 = (int)delaySamples;
        float frac = delaySamples - i0;
        float s0 = ring[(writeIdx - i0) & ItdBufMask];
        float s1 = ring[(writeIdx - i0 - 1) & ItdBufMask];
        return s0 + (s1 - s0) * frac;
    }
}

/// <summary>
/// Lightweight zero-dependency Windows WinMM waveOut sink for playing 44.1 kHz 16-bit stereo PCM
/// directly from LibVLC audio callbacks without interrupting network streaming or seeking.
/// </summary>
internal sealed class WinMmWaveOutSink : IDisposable
{
    private const int SampleRate = 44100;
    private const int Channels = 2;
    private const int BitsPerSample = 16;
    private const int WaveMapper = -1;
    private const uint WhdrDone = 0x00000001;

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

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    private sealed class QueuedBuffer
    {
        public byte[] Data = [];
        public GCHandle DataPin;
        public GCHandle HeaderPin;
        public IntPtr HeaderPtr;

        public void ReleasePins()
        {
            if (HeaderPin.IsAllocated) HeaderPin.Free();
            if (DataPin.IsAllocated) DataPin.Free();
            HeaderPtr = IntPtr.Zero;
        }
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out IntPtr hWaveOut, int uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutPause(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutRestart(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr hWaveOut);

    private readonly object _lock = new();
    private readonly List<QueuedBuffer> _inFlight = new();
    private readonly Queue<byte[]> _freeBuffers = new();
    private IntPtr _handle;
    private bool _disposed;

    private WinMmWaveOutSink(IntPtr handle) => _handle = handle;

    public static bool TryCreate(out WinMmWaveOutSink? sink)
    {
        sink = null;
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = Channels,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = BitsPerSample,
                nBlockAlign = (ushort)(Channels * (BitsPerSample / 8)),
                nAvgBytesPerSec = SampleRate * Channels * (BitsPerSample / 8),
                cbSize = 0
            };

            if (waveOutOpen(out var handle, WaveMapper, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) == 0 && handle != IntPtr.Zero)
            {
                sink = new WinMmWaveOutSink(handle);
                return true;
            }
        }
        catch { }
        return false;
    }

    public void Write(IntPtr samplesPtr, uint sampleCountPerChannel, StereoReverbDsp dsp)
    {
        if (samplesPtr == IntPtr.Zero || sampleCountPerChannel == 0) return;
        int byteCount = checked((int)sampleCountPerChannel * Channels * (BitsPerSample / 8));
        if (byteCount <= 0) return;

        byte[] buf;
        lock (_lock)
        {
            if (_disposed || _handle == IntPtr.Zero) return;
            ReclaimCompletedLocked();
            buf = RentBufferLocked(byteCount);
        }

        Marshal.Copy(samplesPtr, buf, 0, byteCount);
        dsp.ProcessInterleavedS16(buf, byteCount);

        lock (_lock)
        {
            if (_disposed || _handle == IntPtr.Zero)
            {
                if (_freeBuffers.Count < 64) _freeBuffers.Enqueue(buf);
                return;
            }

            var hdrSize = Marshal.SizeOf<WAVEHDR>();
            var dataPin = GCHandle.Alloc(buf, GCHandleType.Pinned);
            var hdr = new WAVEHDR
            {
                lpData = dataPin.AddrOfPinnedObject(),
                dwBufferLength = (uint)byteCount
            };
            var hdrPin = GCHandle.Alloc(hdr, GCHandleType.Pinned);
            var hdrPtr = hdrPin.AddrOfPinnedObject();

            if (waveOutPrepareHeader(_handle, hdrPtr, hdrSize) == 0 &&
                waveOutWrite(_handle, hdrPtr, hdrSize) == 0)
            {
                _inFlight.Add(new QueuedBuffer
                {
                    Data = buf,
                    DataPin = dataPin,
                    HeaderPin = hdrPin,
                    HeaderPtr = hdrPtr
                });
            }
            else
            {
                try { waveOutUnprepareHeader(_handle, hdrPtr, hdrSize); } catch { }
                hdrPin.Free();
                dataPin.Free();
                if (_freeBuffers.Count < 64) _freeBuffers.Enqueue(buf);
            }
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            if (!_disposed && _handle != IntPtr.Zero)
                try { waveOutPause(_handle); } catch { }
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            if (!_disposed && _handle != IntPtr.Zero)
                try { waveOutRestart(_handle); } catch { }
        }
    }

    public void Flush()
    {
        lock (_lock)
        {
            if (_disposed || _handle == IntPtr.Zero) return;
            try { waveOutReset(_handle); } catch { }
            ReclaimCompletedLocked(forceAll: true);
        }
    }

    private byte[] RentBufferLocked(int minLength)
    {
        while (_freeBuffers.Count > 0)
        {
            var candidate = _freeBuffers.Dequeue();
            if (candidate.Length >= minLength)
                return candidate;
        }
        return new byte[minLength];
    }

    private void ReclaimCompletedLocked(bool forceAll = false)
    {
        var hdrSize = Marshal.SizeOf<WAVEHDR>();
        for (int i = _inFlight.Count - 1; i >= 0; i--)
        {
            var item = _inFlight[i];
            var hdr = Marshal.PtrToStructure<WAVEHDR>(item.HeaderPtr);
            if (!forceAll && (hdr.dwFlags & WhdrDone) == 0)
                continue;

            try { waveOutUnprepareHeader(_handle, item.HeaderPtr, hdrSize); } catch { }
            var data = item.Data;
            item.ReleasePins();
            _inFlight.RemoveAt(i);
            if (_freeBuffers.Count < 64) _freeBuffers.Enqueue(data);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_handle != IntPtr.Zero)
            {
                try { waveOutReset(_handle); } catch { }
                ReclaimCompletedLocked(forceAll: true);
                try { waveOutClose(_handle); } catch { }
                _handle = IntPtr.Zero;
            }
            _freeBuffers.Clear();
        }
    }
}
