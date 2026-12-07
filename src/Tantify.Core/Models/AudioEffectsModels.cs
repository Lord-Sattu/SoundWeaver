namespace Tantify.Core.Models;

public enum ReverbPreset
{
    Off,
    Room,
    Hall,
    Plate,
    Cathedral
}

public enum SpatialViewPlane
{
    TopXZ,
    FrontXY,
    SideZY
}

public sealed record AudioEffectsSettings
{
    public double PlaybackSpeed { get; init; } = 1.0;
    public bool KeepPitchSynced { get; init; } = true;
    public ReverbPreset ReverbPreset { get; init; } = ReverbPreset.Off;
    public double ReverbWetMix { get; init; } = 0.0;     // 0.0 .. 1.0
    public double ReverbRoomSize { get; init; } = 0.72;  // 0.1 .. 1.0
    public double ReverbDamping { get; init; } = 0.45;   // 0.0 .. 1.0
    public bool SpatialEnabled { get; init; }
    public double SpatialAzimuthDeg { get; init; } = 0.0;    // -180 .. +180 (0 = front, +90 = right, -90 = left)
    public double SpatialElevationDeg { get; init; } = 0.0;  // -90 .. +90
    public double SpatialDistanceMeters { get; init; } = 2.4; // 0.5 .. 12.0
    public double SpatialOcclusion { get; init; } = 0.0;     // 0.0 .. 1.0
    public double SpatialClarity { get; init; } = 0.72;      // 0.0 .. 1.0
    public double SpatialReflections { get; init; } = 0.45;  // 0.0 .. 1.0
    public double SpatialReverbMix { get; init; } = 0.45;    // 0.0 .. 1.0 (3D virtual room reverb)
    public bool EqualizerEnabled { get; init; }
    public string EqualizerPresetName { get; init; } = "Flat";
    public double Band60HzDb { get; init; }
    public double Band230HzDb { get; init; }
    public double Band910HzDb { get; init; }
    public double Band3600HzDb { get; init; }
    public double Band14000HzDb { get; init; }
    public double BassBoostDb { get; init; }

    public static IReadOnlyList<string> EqualizerPresetNames { get; } =
    [
        "Flat",
        "Bass Boost",
        "Pop",
        "Rock",
        "Lo-Fi",
        "Vocal",
        "Electronic",
        "Classical"
    ];

    public static IReadOnlyList<ReverbPreset> ReverbPresets { get; } = Enum.GetValues<ReverbPreset>();

    public (double X, double Y, double Z) GetCartesianCoordinates()
    {
        var azRad = SpatialAzimuthDeg * Math.PI / 180.0;
        var elRad = SpatialElevationDeg * Math.PI / 180.0;
        var horiz = SpatialDistanceMeters * Math.Cos(elRad);
        var x = horiz * Math.Sin(azRad);
        var y = SpatialDistanceMeters * Math.Sin(elRad);
        var z = horiz * Math.Cos(azRad);
        return (x, y, z);
    }

    public AudioEffectsSettings WithEqualizerPreset(string presetName)
    {
        var (b1, b2, b3, b4, b5, bass) = presetName switch
        {
            "Bass Boost" => (6.5, 4.0, 0.0, 1.0, 2.5, 7.0),
            "Pop" => (2.0, 1.0, 3.0, 4.0, 2.5, 1.5),
            "Rock" => (4.5, 2.0, -1.0, 3.5, 5.0, 3.0),
            "Lo-Fi" => (4.0, 3.0, 0.5, -3.5, -5.0, 4.0),
            "Vocal" => (-2.0, 1.0, 5.0, 4.5, 1.5, 0.0),
            "Electronic" => (5.5, 2.0, -1.5, 3.0, 6.0, 5.0),
            "Classical" => (1.5, 0.5, -0.5, 2.5, 4.0, 0.0),
            _ => (0.0, 0.0, 0.0, 0.0, 0.0, 0.0)
        };

        return this with
        {
            EqualizerEnabled = presetName != "Flat",
            EqualizerPresetName = presetName,
            Band60HzDb = b1,
            Band230HzDb = b2,
            Band910HzDb = b3,
            Band3600HzDb = b4,
            Band14000HzDb = b5,
            BassBoostDb = bass
        };
    }

    public AudioEffectsSettings WithReverbPreset(ReverbPreset preset)
    {
        var (wet, room, damp) = preset switch
        {
            ReverbPreset.Room => (0.35, 0.45, 0.60),
            ReverbPreset.Hall => (0.60, 0.78, 0.40),
            ReverbPreset.Plate => (0.50, 0.62, 0.25),
            ReverbPreset.Cathedral => (0.85, 0.96, 0.30),
            _ => (0.0, 0.72, 0.45)
        };

        return this with
        {
            ReverbPreset = preset,
            ReverbWetMix = wet,
            ReverbRoomSize = room,
            ReverbDamping = damp
        };
    }

    /// <summary>
    /// Interpolates the 5-band curve + BassBoost across 10 standard ISO bands
    /// used by LibVLC: 31, 62, 125, 250, 500, 1k, 2k, 4k, 8k, 16k Hz.
    /// </summary>
    public float[] ToTenBandGainsDb()
    {
        if (!EqualizerEnabled && BassBoostDb <= 0.05)
            return new float[10];

        var b60 = EqualizerEnabled ? Band60HzDb : 0.0;
        var b230 = EqualizerEnabled ? Band230HzDb : 0.0;
        var b910 = EqualizerEnabled ? Band910HzDb : 0.0;
        var b3k6 = EqualizerEnabled ? Band3600HzDb : 0.0;
        var b14k = EqualizerEnabled ? Band14000HzDb : 0.0;
        var bass = BassBoostDb;

        double[] raw =
        [
            b60 + bass * 0.90,                       // 31 Hz
            b60 + bass * 0.75,                       // 62 Hz
            (b60 * 0.5 + b230 * 0.5) + bass * 0.40,  // 125 Hz
            b230,                                    // 250 Hz
            b230 * 0.45 + b910 * 0.55,               // 500 Hz
            b910,                                    // 1 kHz
            b910 * 0.45 + b3k6 * 0.55,               // 2 kHz
            b3k6,                                    // 4 kHz
            b3k6 * 0.45 + b14k * 0.55,               // 8 kHz
            b14k                                     // 16 kHz
        ];

        var result = new float[10];
        for (int i = 0; i < 10; i++)
            result[i] = (float)Math.Clamp(raw[i], -12.0, 12.0);
        return result;
    }

    /// <summary>
    /// Interpolates the 5-band curve + BassBoost at any center frequency (in Hz),
    /// allowing exact mapping onto any Android device's native Audiofx Equalizer bands.
    /// </summary>
    public double EvaluateGainDbAtFrequencyHz(double freqHz)
    {
        if (!EqualizerEnabled && BassBoostDb <= 0.05)
            return 0.0;

        var b60 = (EqualizerEnabled ? Band60HzDb : 0.0) + BassBoostDb * 0.80;
        var b230 = (EqualizerEnabled ? Band230HzDb : 0.0) + BassBoostDb * 0.25;
        var b910 = EqualizerEnabled ? Band910HzDb : 0.0;
        var b3k6 = EqualizerEnabled ? Band3600HzDb : 0.0;
        var b14k = EqualizerEnabled ? Band14000HzDb : 0.0;

        double[] centers = [60, 230, 910, 3600, 14000];
        double[] gains = [b60, b230, b910, b3k6, b14k];

        if (freqHz <= centers[0]) return Math.Clamp(gains[0], -12.0, 12.0);
        if (freqHz >= centers[^1]) return Math.Clamp(gains[^1], -12.0, 12.0);

        var logF = Math.Log10(freqHz);
        for (int i = 0; i < centers.Length - 1; i++)
        {
            var f0 = Math.Log10(centers[i]);
            var f1 = Math.Log10(centers[i + 1]);
            if (logF >= f0 && logF <= f1)
            {
                var t = (logF - f0) / Math.Max(0.0001, f1 - f0);
                var val = gains[i] + (gains[i + 1] - gains[i]) * t;
                return Math.Clamp(val, -12.0, 12.0);
            }
        }

        return 0.0;
    }
}
