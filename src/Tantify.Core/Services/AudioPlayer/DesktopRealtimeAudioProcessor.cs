using System.Runtime.InteropServices;
using Tantify.Core.Models;

namespace Tantify.Core.Services.AudioPlayer;

/// <summary>
/// Allocation-free studio DSP combining natural externalized 3D binaural spatialization
/// (dual virtual emitters, Woodworth ITD, spherical head-shadow shelf, pinna front/back &
/// elevation cues, wall-damped early reflections) with a gain-compensated, C1-soft-limited
/// stereo Freeverb tank (8 parallel combs + 4 series allpass filters per channel).
/// </summary>
public sealed class StereoReverbDsp
{
    private const int CombCount = 8;
    private const int AllpassCount = 4;
    private const int StereoSpread = 23;
    private const float CombScale = 1.0f / CombCount;
    private const float AllpassFeedback = 0.5f;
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

    // Binaural 3D Spatial Delay, Wall-Damped Early Reflections & HRTF Spectral Filters
    private readonly float[] _itdBufL = new float[ItdBufSize];
    private readonly float[] _itdBufR = new float[ItdBufSize];
    private int _itdWriteIdx;
    private readonly float[] _reflBufL = new float[ReflBufSize];
    private readonly float[] _reflBufR = new float[ReflBufSize];
    private int _reflWriteIdx;

    // Smoothed spatial target states (coherent Mid HRTF + Stereo Side + directional EQ/room)
    private float _curDelayL, _curDelayR;
    private float _curIldL = 1.0f, _curIldR = 1.0f;
    private float _curSideWidth = 0.90f;
    private float _curSideBias;
    private float _curHeadCutL, _curHeadCutR;
    private float _curAirCut = 0.96f;
    private float _curFrontLift;
    private float _curRearCut;
    private float _curElevCue;
    private float _curDirectGain = 1.0f;
    private float _curRevSendGain = 1.0f;
    private float _curReflMix;
    private float _curReflPanBias; // Shifts room wall bounce intensity with azimuth

    // Smoothed reverb parameters (prevent clicks when moving sliders)
    private float _curWet, _curDry = 1.0f, _curRoom = 0.78f, _curDamp = 0.35f;

    // Filter state variables
    private float _hsStateL, _hsStateR;       // Brown-Duda head-shadow shelf (~1.5 kHz)
    private float _airLpL, _airLpR;           // Occlusion + distance air absorption
    private float _frontLoL, _frontLoR;       // Front presence band (~2.3 kHz)
    private float _pinnaLoL, _pinnaLoR;       // Rear pinna notch low edge (~2.5 kHz)
    private float _pinnaHiL, _pinnaHiR;       // Rear pinna notch high edge (~6.5 kHz)
    private float _elevLpL, _elevLpR;         // Elevation shelf state
    private float _torsoLpL, _torsoLpR;       // Torso low-mid bounce (~380 Hz)
    private float _reflLpL, _reflLpR;         // Wall-absorption lowpass (~4.0 kHz)
    private float _revHpStateL, _revHpStateR; // ~85 Hz high-pass send for reverb clarity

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
            ReverbPreset.Room => 0.74f,
            ReverbPreset.Plate => 0.88f,
            ReverbPreset.Cathedral => 1.05f,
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
            _hsStateL = _hsStateR = 0f;
            _airLpL = _airLpR = 0f;
            _frontLoL = _frontLoR = 0f;
            _pinnaLoL = _pinnaLoR = 0f;
            _pinnaHiL = _pinnaHiR = 0f;
            _elevLpL = _elevLpR = 0f;
            _torsoLpL = _torsoLpR = 0f;
            _reflLpL = _reflLpR = 0f;
            _revHpStateL = _revHpStateR = 0f;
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

        // Spatial target derivation: dearVR-style coupled HRTF EQ, directional wall reflections, and distance-linked reverb
        float tDelayL = 0f, tDelayR = 0f;
        float tIldL = 1f, tIldR = 1f;
        float tSideWidth = 0.90f;
        float tSideBias = 0f;
        float tHeadCutL = 0f, tHeadCutR = 0f;
        float tAirCut = 0.97f;
        float tFrontLift = 0f;
        float tRearCut = 0f;
        float tElevCue = 0f;
        float tDirectGain = 1f;
        float tRevSendGain = 1f;
        float tReflMix = 0f;
        float tReflPanBias = 0f;
        int reflTapShiftL = 0, reflTapShiftR = 0;

        float effectiveWet = reverbOn ? wetAmount : 0f;
        float baseRoomSize = Volatile.Read(ref _roomSize);
        float baseDamping = Volatile.Read(ref _damping);
        float effectiveRoomSize = baseRoomSize;
        float effectiveDamping = baseDamping;
        float reverbCrossFeed = 0.14f;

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
            float absPan = MathF.Abs(pan);
            float frontBack = MathF.Cos(azRad) * cosEl; // +1 front, -1 back
            float distNorm = Math.Clamp((distM - 0.5f) / 11.5f, 0f, 1f);

            // Woodworth spherical head ITD (~0..28.9 samples = 0..0.65ms) applied coherently to center core
            float itd = (absPan + MathF.Asin(absPan)) * 11.2f;
            tDelayL = pan > 0f ? itd : 0f;
            tDelayR = pan < 0f ? itd : 0f;

            // Smooth head-related ILD (+1.4 dB near ear, -5.8 dB far ear)
            tIldL = pan >= 0f ? (1f - 0.48f * absPan) : (1f + 0.16f * absPan);
            tIldR = pan <= 0f ? (1f - 0.48f * absPan) : (1f + 0.16f * absPan);

            // Preserve lush stereo width up close; narrow organically into point-in-hall at 12m
            tSideWidth = Math.Clamp((0.94f - distNorm * 0.44f) * (1f - 0.36f * absPan), 0.24f, 0.96f);
            tSideBias = pan * 0.26f;

            // Brown-Duda contralateral HF head-shadow shelf (~1.5 kHz)
            tHeadCutL = Math.Max(0f, pan) * 0.56f;
            tHeadCutR = Math.Max(0f, -pan) * 0.56f;

            // Distance + Occlusion air absorption (far/occluded sources lose upper air sparkle cleanly)
            tAirCut = Math.Clamp(0.97f - occlusion * 0.80f - distNorm * 0.42f + clarity * 0.08f, 0.10f, 0.97f);

            // Directional Pinna EQ: front clarity peak vs rear pinna shadow notch + HF dampening
            tFrontLift = frontBack > 0f ? frontBack * (0.24f + clarity * 0.14f) * (1f - distNorm * 0.35f) : 0f;
            tRearCut = frontBack < 0f ? (-frontBack) * (0.58f - clarity * 0.16f) : 0f;
            tElevCue = sinEl * 0.36f;

            // Inverse distance direct compression & externalizing wall reflection timing shifted by azimuth
            tDirectGain = (1f / (1f + 0.135f * Math.Max(0f, distM - 0.6f))) * (1f - occlusion * 0.24f);
            tRevSendGain = 1f / (1f + 0.025f * Math.Max(0f, distM - 0.6f));
            tReflMix = reflections * (0.22f + 0.36f * distNorm) * (1.10f - clarity * 0.28f);
            tReflPanBias = pan * 0.32f;
            int shift = (int)MathF.Round(pan * 140f); // Asymmetric left/right wall arrival times
            reflTapShiftL = shift;
            reflTapShiftR = -shift;

            // dearVR-style distance-coupled Reverb: swells dramatically with Distance + 3D Reverb + Reflections
            float spatialTail = spatialReverb * (0.28f + 0.62f * MathF.Sqrt(distNorm))
                              + reflections * (0.10f + 0.18f * distNorm);
            effectiveWet = reverbOn
                ? Math.Clamp(Math.Max(wetAmount, spatialTail * 0.85f) + 0.18f * wetAmount * spatialTail, 0f, 1f)
                : Math.Clamp(spatialTail, 0f, 0.95f);

            // Distance & rear/occlusion also expand virtual room size and darken late reverb damping dynamically
            float rearDampBoost = frontBack < 0f ? (-frontBack) * 0.18f : 0f;
            float spatialRoom = Math.Clamp(0.45f + distNorm * 0.46f + spatialReverb * 0.12f, 0.42f, 0.98f);
            float spatialDamp = Math.Clamp(0.24f + distNorm * 0.24f + occlusion * 0.42f + rearDampBoost - clarity * 0.16f, 0.08f, 0.88f);
            effectiveRoomSize = reverbOn ? Math.Max(baseRoomSize, spatialRoom) : spatialRoom;
            effectiveDamping = reverbOn ? 0.5f * (baseDamping + spatialDamp) : spatialDamp;
            reverbCrossFeed = 0.24f - 0.08f * absPan; // Keep directional bias in late room tail
        }

        // Studio-calibrated Freeverb: full dramatic wet response across Room, Hall, Plate, Cathedral & 3D
        float targetRoom = Math.Clamp(0.66f + effectiveRoomSize * 0.27f, 0.66f, 0.93f);
        float targetDamp = Math.Clamp(effectiveDamping * 0.54f, 0.04f, 0.54f);
        float targetWet = Math.Clamp(effectiveWet, 0f, 1f);
        float targetDry = Math.Clamp(1.0f - targetWet * 0.56f, 0.38f, 1.0f);
        bool runReverbTank = reverbOn || (spatialOn && targetWet > 0.01f);

        lock (_stateLock)
        {
            var s16 = MemoryMarshal.Cast<byte, short>(pcmBytes.AsSpan(0, byteCount));
            for (int i = 0; i + 1 < s16.Length; i += 2)
            {
                float inL = s16[i] * (1.0f / 32768.0f);
                float inR = s16[i + 1] * (1.0f / 32768.0f);
                float revSrcL = inL;
                float revSrcR = inR;

                if (spatialOn)
                {
                    const float smooth = 0.0022f;
                    _curDelayL += (tDelayL - _curDelayL) * smooth;
                    _curDelayR += (tDelayR - _curDelayR) * smooth;
                    _curIldL += (tIldL - _curIldL) * smooth;
                    _curIldR += (tIldR - _curIldR) * smooth;
                    _curSideWidth += (tSideWidth - _curSideWidth) * smooth;
                    _curSideBias += (tSideBias - _curSideBias) * smooth;
                    _curHeadCutL += (tHeadCutL - _curHeadCutL) * smooth;
                    _curHeadCutR += (tHeadCutR - _curHeadCutR) * smooth;
                    _curAirCut += (tAirCut - _curAirCut) * smooth;
                    _curFrontLift += (tFrontLift - _curFrontLift) * smooth;
                    _curRearCut += (tRearCut - _curRearCut) * smooth;
                    _curElevCue += (tElevCue - _curElevCue) * smooth;
                    _curDirectGain += (tDirectGain - _curDirectGain) * smooth;
                    _curRevSendGain += (tRevSendGain - _curRevSendGain) * smooth;
                    _curReflMix += (tReflMix - _curReflMix) * smooth;
                    _curReflPanBias += (tReflPanBias - _curReflPanBias) * smooth;

                    // Phase-pure Mid/Side spatialization: single coherent delay line on Mid avoids comb-filter phaser artifacts
                    float mid = 0.5f * (inL + inR);
                    float side = 0.5f * (inL - inR);

                    int wIdx = _itdWriteIdx;
                    _itdBufL[wIdx] = mid;
                    float midL = ReadFractional(_itdBufL, wIdx, _curDelayL) * _curIldL;
                    float midR = ReadFractional(_itdBufL, wIdx, _curDelayR) * _curIldR;
                    _itdWriteIdx = (wIdx + 1) & ItdBufMask;

                    // Recombine preserved stereo Side around the positioned core
                    float sideL = side * _curSideWidth * (1f - _curSideBias);
                    float sideR = side * _curSideWidth * (1f + _curSideBias);
                    float earL = midL + sideL;
                    float earR = midR - sideR;

                    // Brown-Duda contralateral HF head-shadow shelf (~1.5 kHz; keeps bass & vocals warm)
                    _hsStateL += (earL - _hsStateL) * 0.20f;
                    _hsStateR += (earR - _hsStateR) * 0.20f;
                    earL -= (earL - _hsStateL) * _curHeadCutL;
                    earR -= (earR - _hsStateR) * _curHeadCutR;

                    // Distance + Occlusion air absorption low-pass
                    _airLpL += (earL - _airLpL) * _curAirCut;
                    _airLpR += (earR - _airLpR) * _curAirCut;
                    earL = _airLpL;
                    earR = _airLpR;

                    // Directional Pinna EQ: front 2.5-5 kHz presence vs rear 2.5-6.5 kHz pinna dip
                    _frontLoL += (earL - _frontLoL) * 0.26f;
                    _frontLoR += (earR - _frontLoR) * 0.26f;
                    _pinnaLoL += (earL - _pinnaLoL) * 0.30f;
                    _pinnaLoR += (earR - _pinnaLoR) * 0.30f;
                    _pinnaHiL += (earL - _pinnaHiL) * 0.64f;
                    _pinnaHiR += (earR - _pinnaHiR) * 0.64f;

                    if (_curFrontLift > 0.002f)
                    {
                        earL += (earL - _frontLoL) * _curFrontLift;
                        earR += (earR - _frontLoR) * _curFrontLift;
                    }
                    if (_curRearCut > 0.002f)
                    {
                        earL -= (_pinnaHiL - _pinnaLoL) * _curRearCut + (earL - _pinnaLoL) * (_curRearCut * 0.32f);
                        earR -= (_pinnaHiR - _pinnaLoR) * _curRearCut + (earR - _pinnaLoR) * (_curRearCut * 0.32f);
                    }

                    // Elevation cues: +overhead pinna air lift / -below warm torso resonance
                    _elevLpL += (earL - _elevLpL) * 0.50f;
                    _elevLpR += (earR - _elevLpR) * 0.50f;
                    _torsoLpL += (earL - _torsoLpL) * 0.055f;
                    _torsoLpR += (earR - _torsoLpR) * 0.055f;
                    if (_curElevCue >= 0f)
                    {
                        earL += (earL - _elevLpL) * _curElevCue;
                        earR += (earR - _elevLpR) * _curElevCue;
                    }
                    else
                    {
                        float down = -_curElevCue;
                        earL += (_torsoLpL * 0.42f - (earL - _elevLpL) * 0.60f) * down;
                        earR += (_torsoLpR * 0.42f - (earR - _elevLpR) * 0.60f) * down;
                    }

                    // Externalizing stereo wall reflections (arrival time & L/R energy follow 3D direction)
                    int rw = _reflWriteIdx;
                    _reflLpL += (earL - _reflLpL) * 0.42f;
                    _reflLpR += (earR - _reflLpR) * 0.42f;
                    _reflBufL[rw] = _reflLpL;
                    _reflBufR[rw] = _reflLpR;
                    if (_curReflMix > 0.004f)
                    {
                        float tapL = (_reflBufR[(rw - (367 + reflTapShiftL)) & ReflBufMask] * 0.46f
                                    + _reflBufL[(rw - (631 + reflTapShiftL)) & ReflBufMask] * 0.35f
                                    + _reflBufR[(rw - 977) & ReflBufMask] * 0.25f
                                    + _reflBufL[(rw - 1433) & ReflBufMask] * 0.16f) * (1f - _curReflPanBias * 0.4f);
                        float tapR = (_reflBufL[(rw - (397 + reflTapShiftR)) & ReflBufMask] * 0.46f
                                    + _reflBufR[(rw - (673 + reflTapShiftR)) & ReflBufMask] * 0.35f
                                    + _reflBufL[(rw - 1039) & ReflBufMask] * 0.25f
                                    + _reflBufR[(rw - 1499) & ReflBufMask] * 0.16f) * (1f + _curReflPanBias * 0.4f);
                        inL = earL * _curDirectGain + tapL * _curReflMix;
                        inR = earR * _curDirectGain + tapR * _curReflMix;
                    }
                    else
                    {
                        inL = earL * _curDirectGain;
                        inR = earR * _curDirectGain;
                    }
                    _reflWriteIdx = (rw + 1) & ReflBufMask;
                    revSrcL = earL * _curRevSendGain;
                    revSrcR = earR * _curRevSendGain;
                }

                float mixedL, mixedR;
                if (runReverbTank && (targetWet > 0.01f || _curWet > 0.01f))
                {
                    const float revSmooth = 0.0020f;
                    _curWet += (targetWet - _curWet) * revSmooth;
                    _curDry += (targetDry - _curDry) * revSmooth;
                    _curRoom += (targetRoom - _curRoom) * revSmooth;
                    _curDamp += (targetDamp - _curDamp) * revSmooth;

                    float room = _curRoom;
                    float damp1 = _curDamp;
                    float damp2 = 1.0f - damp1;

                    // Gentle high-pass (~85 Hz) keeps sub-bass kick tight while letting rich low-mids bloom cleanly
                    _revHpStateL += (revSrcL - _revHpStateL) * 0.012f;
                    _revHpStateR += (revSrcR - _revHpStateR) * 0.012f;
                    float cleanL = revSrcL - _revHpStateL;
                    float cleanR = revSrcR - _revHpStateR;

                    // RMS-compensated comb excitation: strong, lush reverb across Room/Hall/Plate/Cathedral & 3D without distortion
                    float combDrive = 0.96f * MathF.Sqrt(Math.Max(0.08f, 1.0f - room * room));
                    float mainW = 1.0f - reverbCrossFeed;
                    float revInL = (cleanL * mainW + cleanR * reverbCrossFeed) * combDrive;
                    float revInR = (cleanR * mainW + cleanL * reverbCrossFeed) * combDrive;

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

                    // Bold studio wet output scaling with C1 soft-limiter protection
                    outL *= CombScale * 4.2f;
                    outR *= CombScale * 4.2f;

                    for (int a = 0; a < AllpassCount; a++)
                    {
                        var aBufL = _allL[a];
                        var aIdxL = _allIdxL[a];
                        var bufOutL = aBufL[aIdxL];
                        float newDelayL = outL + bufOutL * AllpassFeedback;
                        aBufL[aIdxL] = newDelayL;
                        outL = bufOutL - AllpassFeedback * newDelayL;
                        if (++aIdxL >= aBufL.Length) aIdxL = 0;
                        _allIdxL[a] = aIdxL;

                        var aBufR = _allR[a];
                        var aIdxR = _allIdxR[a];
                        var bufOutR = aBufR[aIdxR];
                        float newDelayR = outR + bufOutR * AllpassFeedback;
                        aBufR[aIdxR] = newDelayR;
                        outR = bufOutR - AllpassFeedback * newDelayR;
                        if (++aIdxR >= aBufR.Length) aIdxR = 0;
                        _allIdxR[a] = aIdxR;
                    }

                    float wetGain = _curWet * 1.15f;
                    mixedL = (outL * wetGain + inL * _curDry) * vol;
                    mixedR = (outR * wetGain + inR * _curDry) * vol;
                }
                else
                {
                    _curWet *= 0.995f;
                    mixedL = inL * vol;
                    mixedR = inR * vol;
                }

                // C1-continuous soft-knee limiter (zero discontinuity crackle on loud musical bursts)
                mixedL = SoftLimit(mixedL);
                mixedR = SoftLimit(mixedR);

                s16[i] = (short)Math.Clamp((int)MathF.Round(mixedL * 32767.0f), -32768, 32767);
                s16[i + 1] = (short)Math.Clamp((int)MathF.Round(mixedR * 32767.0f), -32768, 32767);
            }
        }
    }

    private static float SoftLimit(float x)
    {
        const float knee = 0.84f;
        const float headroom = 1.0f - knee;
        float ax = MathF.Abs(x);
        if (ax <= knee) return x;
        float shaped = knee + headroom * MathF.Tanh((ax - knee) / headroom);
        return x >= 0f ? shaped : -shaped;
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
