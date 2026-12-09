using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using Tantify.Core.Models;
using Tantify.Core.Services.Plugins;

namespace Tantify.Core.Services.AudioPlayer;

public enum PlaybackRepeatMode
{
    None,
    One,
    All
}

public interface IAudioEngine : IDisposable
{
    event Action<bool>? PlayingChanged;
    event Action<bool>? BufferingChanged;
    event Action<TimeSpan>? PositionChanged;
    event Action<TimeSpan>? DurationChanged;
    event Action? MediaEnded;

    bool IsPlaying { get; }
    Task OpenAndPlayAsync(string uri);
    void TogglePlayPause();
    void Pause();
    void Play();
    void Seek(TimeSpan position);
    void SetVolume(int volumePercent);
}

public interface IErrorReportingAudioEngine : IAudioEngine
{
    event Action<string>? PlaybackFailed;
}

public interface IEffectsAudioEngine : IAudioEngine
{
    bool SupportsRealtimeReverbAndPitch { get; }
    void ApplyAudioEffects(AudioEffectsSettings effects);
}

public interface IBufferProgressAudioEngine : IAudioEngine
{
    event Action<double>? BufferedFractionChanged;
}

/// <summary>
/// Cross-platform LibVLCSharp audio engine (Windows + Android).
/// Configured with browser user-agent and network buffering to reliably stream
/// YouTube (googlevideo), JioSaavn, Piped, Invidious, and local audio.
/// </summary>
public sealed class LibVlcAudioEngine : IErrorReportingAudioEngine, IEffectsAudioEngine, IBufferProgressAudioEngine
{
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly LibVLC _libVlc;
    private readonly MediaPlayer _player;
    private readonly SemaphoreSlim _vlcLock = new(1, 1);
    private readonly StereoReverbDsp _reverbDsp = new();
    private readonly WinMmWaveOutSink? _waveOutSink;
    private readonly MediaPlayer.LibVLCAudioPlayCb? _audioPlayCb;
    private readonly MediaPlayer.LibVLCAudioPauseCb? _audioPauseCb;
    private readonly MediaPlayer.LibVLCAudioResumeCb? _audioResumeCb;
    private readonly MediaPlayer.LibVLCAudioFlushCb? _audioFlushCb;
    private readonly MediaPlayer.LibVLCAudioDrainCb? _audioDrainCb;
    private readonly MediaPlayer.LibVLCVolumeCb? _audioVolumeCb;
    private Media? _currentMedia;
    private Equalizer? _vlcEqualizer;
    private AudioEffectsSettings _effects = new();
    private long _lastPositionTickMs;
    private long _playOpenGen;
    private volatile bool _isLocalUri;
    private float _lastCachePercent;
    private volatile bool _disposed;

    public LibVlcAudioEngine()
    {
        InitializeLibVlcCore();

        _libVlc = new LibVLC(
            "--no-video",
            "--no-spu",
            "--no-osd",
            "--no-stats",
            "--no-sub-autodetect-file",
            "--ignore-config",
            "--quiet",
            $"--http-user-agent={BrowserUserAgent}",
            "--http-referrer=https://www.youtube.com/",
            "--network-caching=3000",
            "--live-caching=3000",
            "--file-caching=2000");

        _player = new MediaPlayer(_libVlc);

        if (WinMmWaveOutSink.TryCreate(out var waveOut) && waveOut is not null)
        {
            _waveOutSink = waveOut;
            _audioPlayCb = (_, samples, count, _) =>
            {
                if (!_disposed) _waveOutSink.Write(samples, count, _reverbDsp);
            };
            _audioPauseCb = (_, _) =>
            {
                if (!_disposed) _waveOutSink.Pause();
            };
            _audioResumeCb = (_, _) =>
            {
                if (!_disposed) _waveOutSink.Resume();
            };
            _audioFlushCb = (_, _) =>
            {
                if (!_disposed)
                {
                    _waveOutSink.Flush();
                    _reverbDsp.ResetState();
                }
            };
            _audioDrainCb = _ => { };
            _audioVolumeCb = (_, vol, mute) =>
            {
                if (!_disposed) _reverbDsp.SetVolume((int)Math.Round(vol * 100f), mute);
            };

            _player.SetAudioFormat("S16N", 44100, 2);
            _player.SetAudioCallbacks(_audioPlayCb, _audioPauseCb, _audioResumeCb, _audioFlushCb, _audioDrainCb);
            _player.SetVolumeCallback(_audioVolumeCb);
        }

        _player.Playing += (_, _) =>
        {
            if (_disposed) return;
            _lastCachePercent = 100f;
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(true);
            EmitBufferedEstimate();
        };
        _player.Paused += (_, _) =>
        {
            if (!_disposed) PlayingChanged?.Invoke(false);
        };
        _player.Stopped += (_, _) =>
        {
            if (!_disposed)
            {
                BufferingChanged?.Invoke(false);
                PlayingChanged?.Invoke(false);
            }
        };
        // Offload error and EndReached off LibVLC's native event-manager thread:
        // calling MediaPlayer.Play/Stop/Seek synchronously inside LibVLC callbacks deadlocks native LibVLC mutexes.
        _player.EncounteredError += (_, _) =>
        {
            if (_disposed) return;
            _ = Task.Run(() =>
            {
                if (_disposed) return;
                BufferingChanged?.Invoke(false);
                PlayingChanged?.Invoke(false);
                PlaybackFailed?.Invoke("LibVLC encountered an error opening the audio stream.");
            });
        };
        _player.Buffering += (_, e) =>
        {
            if (_disposed) return;
            _lastCachePercent = Math.Clamp(e.Cache, 0f, 100f);
            BufferingChanged?.Invoke(e.Cache < 100f);
            EmitBufferedEstimate();
        };
        _player.TimeChanged += (_, e) =>
        {
            if (_disposed) return;
            var now = Environment.TickCount64;
            if (now - _lastPositionTickMs < 400) return;
            _lastPositionTickMs = now;
            PositionChanged?.Invoke(TimeSpan.FromMilliseconds(Math.Max(0, e.Time)));
            EmitBufferedEstimate();
        };
        _player.LengthChanged += (_, e) =>
        {
            if (!_disposed) DurationChanged?.Invoke(TimeSpan.FromMilliseconds(Math.Max(0, e.Length)));
        };
        _player.EndReached += (_, _) =>
        {
            if (_disposed) return;
            _ = Task.Run(() =>
            {
                if (!_disposed) MediaEnded?.Invoke();
            });
        };
    }

    private static void InitializeLibVlcCore()
    {
        try
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "win-x64",
                Architecture.X86 => "win-x86",
                Architecture.Arm64 => "win-arm64",
                _ => "win-x64"
            };
            var libvlcDir = Path.Combine(baseDir, "libvlc", arch);
            if (Directory.Exists(libvlcDir))
            {
                LibVLCSharp.Shared.Core.Initialize(libvlcDir);
                return;
            }
        }
        catch { }

        try
        {
            LibVLCSharp.Shared.Core.Initialize();
        }
        catch { }
    }

    public event Action<bool>? PlayingChanged;
    public event Action<bool>? BufferingChanged;
    public event Action<TimeSpan>? PositionChanged;
    public event Action<TimeSpan>? DurationChanged;
    public event Action? MediaEnded;
    public event Action<string>? PlaybackFailed;
    public event Action<double>? BufferedFractionChanged;

    public bool IsPlaying => _player.IsPlaying;

    private void EmitBufferedEstimate()
    {
        if (_disposed) return;
        if (_isLocalUri)
        {
            BufferedFractionChanged?.Invoke(1.0);
            return;
        }
        var lenMs = Math.Max(1L, _player.Length);
        var posRatio = Math.Clamp(_player.Time / (double)lenMs, 0.0, 1.0);
        var lookaheadRatio = Math.Clamp(14000.0 / lenMs, 0.04, 0.20) * (_lastCachePercent / 100.0);
        BufferedFractionChanged?.Invoke(Math.Clamp(posRatio + lookaheadRatio, posRatio, 1.0));
    }
    public bool SupportsRealtimeReverbAndPitch => _waveOutSink is not null;

    public void ApplyAudioEffects(AudioEffectsSettings effects)
    {
        _effects = effects;
        _reverbDsp.UpdateEffects(effects);
        if (_disposed) return;

        _ = Task.Run(async () =>
        {
            await _vlcLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                ApplyRealtimeEqualizerAndSpeedLocked(effects);
            }
            catch { }
            finally { _vlcLock.Release(); }
        });
    }

    private void ApplyRealtimeEqualizerAndSpeedLocked(AudioEffectsSettings effects)
    {
        try
        {
            var rate = (float)Math.Clamp(effects.PlaybackSpeed, 0.5, 2.0);
            _player.SetRate(rate);
        }
        catch { }

        try
        {
            if (effects.EqualizerEnabled || effects.BassBoostDb > 0.05)
            {
                _vlcEqualizer ??= new Equalizer();
                _vlcEqualizer.SetPreamp(0f);
                var bands = effects.ToTenBandGainsDb();
                var count = Math.Min((uint)bands.Length, _vlcEqualizer.BandCount);
                for (uint i = 0; i < count; i++)
                {
                    _vlcEqualizer.SetAmp(bands[i], i);
                }
                _player.SetEqualizer(_vlcEqualizer);
            }
            else
            {
                _player.UnsetEqualizer();
            }
        }
        catch { }
    }

    public Task OpenAndPlayAsync(string uri)
    {
        if (_disposed || string.IsNullOrWhiteSpace(uri))
            return Task.CompletedTask;

        var gen = Interlocked.Increment(ref _playOpenGen);
        return Task.Run(async () =>
        {
            await _vlcLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed || gen != Volatile.Read(ref _playOpenGen))
                    return;

                var fx = _effects;
                _isLocalUri = !uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                              !uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                _lastCachePercent = _isLocalUri ? 100f : 0f;
                BufferedFractionChanged?.Invoke(_isLocalUri ? 1.0 : 0.0);

                Media media;
                if (uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    media = new Media(_libVlc, new Uri(uri));
                }
                else
                {
                    media = new Media(_libVlc, uri, FromType.FromLocation);
                    media.AddOption($":http-user-agent={BrowserUserAgent}");
                    media.AddOption(":http-referrer=https://www.youtube.com/");
                    media.AddOption(":network-caching=3000");
                }

                if (!fx.KeepPitchSynced)
                {
                    media.AddOption(":no-audio-time-stretch");
                }

                _waveOutSink?.Flush();
                _reverbDsp.ResetState();
                _reverbDsp.UpdateEffects(fx);

                var oldMedia = _currentMedia;
                _currentMedia = media;
                BufferingChanged?.Invoke(true);
                _player.Play(media);
                ApplyRealtimeEqualizerAndSpeedLocked(fx);
                try { oldMedia?.Dispose(); } catch { }
            }
            catch (Exception ex)
            {
                if (!_disposed)
                    PlaybackFailed?.Invoke($"LibVLC open failed: {ex.Message}");
            }
            finally
            {
                _vlcLock.Release();
            }
        });
    }

    public void TogglePlayPause()
    {
        if (_disposed) return;
        _ = Task.Run(async () =>
        {
            await _vlcLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                if (_player.IsPlaying) _player.Pause();
                else _player.Play();
            }
            catch { }
            finally { _vlcLock.Release(); }
        });
    }

    public void Pause()
    {
        if (_disposed) return;
        _ = Task.Run(async () =>
        {
            await _vlcLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_disposed) _player.Pause();
            }
            catch { }
            finally { _vlcLock.Release(); }
        });
    }

    public void Play()
    {
        if (_disposed) return;
        _ = Task.Run(async () =>
        {
            await _vlcLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_disposed) _player.Play();
            }
            catch { }
            finally { _vlcLock.Release(); }
        });
    }

    public void Seek(TimeSpan position)
    {
        if (_disposed) return;
        _lastPositionTickMs = 0;
        var targetMs = (long)Math.Max(0, position.TotalMilliseconds);
        _ = Task.Run(async () =>
        {
            await _vlcLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_disposed) _player.Time = targetMs;
            }
            catch { }
            finally { _vlcLock.Release(); }
        });
    }

    public void SetVolume(int volumePercent)
    {
        if (_disposed) return;
        var clamped = Math.Clamp(volumePercent, 0, 100);
        _reverbDsp.SetVolume(clamped);
        if (_waveOutSink is null)
        {
            try { _player.Volume = clamped; } catch { }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _vlcLock.Wait(500);
        try
        {
            try { _vlcEqualizer?.Dispose(); } catch { }
            _vlcEqualizer = null;
            try { _currentMedia?.Dispose(); } catch { }
            _currentMedia = null;
            try { _player.Dispose(); } catch { }
            try { _libVlc.Dispose(); } catch { }
            try { _waveOutSink?.Dispose(); } catch { }
        }
        finally
        {
            try { _vlcLock.Release(); } catch { }
            _vlcLock.Dispose();
        }
    }
}

/// <summary>
/// Background-initialized audio engine proxy so app startup never blocks the UI thread
/// while native LibVLC libraries load.
/// </summary>
public sealed class DeferredAudioEngine : IErrorReportingAudioEngine, IEffectsAudioEngine, IBufferProgressAudioEngine
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private IAudioEngine? _inner;
    private int _pendingVolume = 85;
    private AudioEffectsSettings _pendingEffects = new();
    private bool _disposed;

    public event Action<bool>? PlayingChanged;
    public event Action<bool>? BufferingChanged;
    public event Action<TimeSpan>? PositionChanged;
    public event Action<TimeSpan>? DurationChanged;
    public event Action? MediaEnded;
    public event Action<string>? PlaybackFailed;
    public event Action<double>? BufferedFractionChanged;

    public bool IsPlaying => _inner?.IsPlaying ?? false;
    public bool SupportsRealtimeReverbAndPitch => (_inner as IEffectsAudioEngine)?.SupportsRealtimeReverbAndPitch ?? false;

    public void ApplyAudioEffects(AudioEffectsSettings effects)
    {
        _pendingEffects = effects;
        (_inner as IEffectsAudioEngine)?.ApplyAudioEffects(effects);
    }

    public void WarmupInBackground()
    {
        _ = Task.Run(async () =>
        {
            try { await GetOrCreateInnerAsync(); } catch { }
        });
    }

    private async Task<IAudioEngine> GetOrCreateInnerAsync()
    {
        if (_inner is { } ready) return ready;

        await _initLock.WaitAsync();
        try
        {
            if (_inner is not null) return _inner;
            if (_disposed) return new NullAudioEngine();

            IAudioEngine created = await Task.Run<IAudioEngine>(() =>
            {
                try { return new LibVlcAudioEngine(); }
                catch (Exception ex)
                {
                    PlaybackFailed?.Invoke($"Audio engine init failed: {ex.Message}");
                    return new NullAudioEngine();
                }
            });

            created.PlayingChanged += p => PlayingChanged?.Invoke(p);
            created.BufferingChanged += b => BufferingChanged?.Invoke(b);
            created.PositionChanged += pos => PositionChanged?.Invoke(pos);
            created.DurationChanged += dur => DurationChanged?.Invoke(dur);
            created.MediaEnded += () => MediaEnded?.Invoke();
            if (created is IErrorReportingAudioEngine errEngine)
            {
                errEngine.PlaybackFailed += msg => PlaybackFailed?.Invoke(msg);
            }
            if (created is IBufferProgressAudioEngine bufEngine)
            {
                bufEngine.BufferedFractionChanged += ratio => BufferedFractionChanged?.Invoke(ratio);
            }
            created.SetVolume(_pendingVolume);
            if (created is IEffectsAudioEngine fxEngine)
            {
                fxEngine.ApplyAudioEffects(_pendingEffects);
            }

            _inner = created;
            return created;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task OpenAndPlayAsync(string uri)
    {
        var engine = await GetOrCreateInnerAsync();
        await engine.OpenAndPlayAsync(uri);
    }

    public void TogglePlayPause()
    {
        if (_inner is not null) _inner.TogglePlayPause();
        else _ = GetOrCreateInnerAsync().ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.TogglePlayPause(); });
    }

    public void Pause() => _inner?.Pause();
    public void Play() => _inner?.Play();
    public void Seek(TimeSpan position) => _inner?.Seek(position);

    public void SetVolume(int volumePercent)
    {
        _pendingVolume = Math.Clamp(volumePercent, 0, 100);
        _inner?.SetVolume(_pendingVolume);
    }

    public void Dispose()
    {
        _disposed = true;
        _inner?.Dispose();
        _initLock.Dispose();
    }
}

public sealed record PlayerSnapshot
{
    public IReadOnlyList<TantifyTrack> Queue { get; init; } = [];
    public int CurrentIndex { get; init; } = -1;
    public SourcedTrack? CurrentSourcedTrack { get; init; }
    public bool IsPlaying { get; init; }
    public bool IsBuffering { get; init; }
    public bool IsResolving { get; init; }
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }
    public double BufferedFraction { get; init; }
    public double Volume { get; init; } = 0.85;
    public bool IsMuted { get; init; }
    public bool Shuffle { get; init; }
    public PlaybackRepeatMode RepeatMode { get; init; } = PlaybackRepeatMode.None;
    public string? ErrorMessage { get; init; }

    public TantifyTrack? CurrentTrack =>
        CurrentIndex >= 0 && CurrentIndex < Queue.Count
            ? Queue[CurrentIndex]
            : CurrentSourcedTrack?.Track;

    public bool HasNext => Queue.Count > 0 &&
        (CurrentIndex < Queue.Count - 1 || RepeatMode == PlaybackRepeatMode.All || Shuffle);

    public bool HasPrevious => Queue.Count > 0 &&
        (CurrentIndex > 0 || RepeatMode == PlaybackRepeatMode.All);
}

/// <summary>
/// Spotube-style reactive audio player orchestrator managing queue, shuffle,
/// repeat, stream resolution via PluginRegistry, and offline fallback.
/// </summary>
public sealed class TantifyAudioPlayer : IDisposable
{
    private readonly PluginRegistry _registry;
    private readonly IAudioEngine _engine;
    private readonly Random _random = new();

    private PlayerSnapshot _snapshot = new();
    private string _activeAudioPluginId = "youtube-explode";
    private AudioQuality _preferredQuality = AudioQuality.High;
    private bool _preferOffline = true;
    private IReadOnlyDictionary<string, string> _downloadedPaths = new Dictionary<string, string>();
    private int _playRequestNonce;
    private int _lastHandledEndedNonce = -1;
    private CancellationTokenSource? _loadCts;
    private int _upNextSyncNonce;
    private CancellationTokenSource? _upNextSyncCts;
    private AudioEffectsSettings _effects = new();
    private readonly HashSet<string> _autoplayTrackIds = new();
    private readonly HashSet<string> _playedTrackIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TantifyTrack> _playedHistory = new();
    private int _fallbackAttemptCount;
    private readonly HashSet<string> _failedStreamUrls = new(StringComparer.OrdinalIgnoreCase);

    public static Func<IAudioEngine>? DefaultEngineFactory { get; set; }
    public bool AutoplaySimilarMusic { get; set; } = true;

    public TantifyAudioPlayer(PluginRegistry registry, IAudioEngine? engine = null)
    {
        _registry = registry;
        _engine = engine ?? CreateDefaultEngine();

        _engine.PlayingChanged += p => Emit(_snapshot with { IsPlaying = p });
        _engine.BufferingChanged += b => Emit(_snapshot with { IsBuffering = b });
        _engine.PositionChanged += pos => Emit(_snapshot with { Position = pos });
        _engine.DurationChanged += dur =>
        {
            if (dur > TimeSpan.Zero) Emit(_snapshot with { Duration = dur });
        };
        _engine.MediaEnded += () =>
        {
            var endedNonce = Volatile.Read(ref _playRequestNonce);
            _ = Task.Run(() => HandleMediaEndedAsync(endedNonce));
        };
        if (_engine is IErrorReportingAudioEngine errorEngine)
        {
            errorEngine.PlaybackFailed += msg =>
            {
                var failedNonce = Volatile.Read(ref _playRequestNonce);
                _ = Task.Run(() => HandlePlaybackFailedAsync(msg, failedNonce));
            };
        }
        if (_engine is IBufferProgressAudioEngine bufEngine)
        {
            bufEngine.BufferedFractionChanged += ratio =>
                Emit(_snapshot with { BufferedFraction = Math.Clamp(ratio, 0.0, 1.0) });
        }
        _engine.SetVolume((int)Math.Round(_snapshot.Volume * 100));
    }

    public event Action<PlayerSnapshot>? SnapshotChanged;
    public event Action<TantifyTrack>? TrackStarted;
    public PlayerSnapshot Snapshot => _snapshot;
    public AudioEffectsSettings Effects => _effects;

    public void ApplyAudioEffects(AudioEffectsSettings effects)
    {
        _effects = effects;
        if (_engine is IEffectsAudioEngine fxEngine)
        {
            fxEngine.ApplyAudioEffects(effects);
        }
    }

    public void UpdateConfig(
        string activeAudioPluginId,
        AudioQuality preferredQuality,
        bool preferOffline,
        IReadOnlyDictionary<string, string> downloadedPaths)
    {
        _activeAudioPluginId = activeAudioPluginId;
        _preferredQuality = preferredQuality;
        _preferOffline = preferOffline;
        _downloadedPaths = downloadedPaths;
    }

    public void SeedPlayedHistory(IEnumerable<TantifyTrack> history)
    {
        foreach (var t in history)
        {
            RecordPlayedTrack(t);
        }
    }

    private void RecordPlayedTrack(TantifyTrack track)
    {
        if (_playedTrackIds.Add(track.Id))
        {
            _playedHistory.Add(track);
            if (_playedHistory.Count > 250)
                _playedHistory.RemoveAt(0);
        }
    }

    private bool WasAlreadyPlayedOrQueued(TantifyTrack candidate, HashSet<string> queueIds)
    {
        if (queueIds.Contains(candidate.Id) ||
            _autoplayTrackIds.Contains(candidate.Id) ||
            _playedTrackIds.Contains(candidate.Id))
        {
            return true;
        }

        if (_snapshot.Queue.Any(q => TrackSimilarityFilter.IsSameSong(q, candidate)))
            return true;

        return _playedHistory.Any(p => TrackSimilarityFilter.IsSameSong(p, candidate));
    }

    public async Task PlayTracksAsync(IReadOnlyList<TantifyTrack> tracks, int initialIndex = 0)
    {
        if (tracks.Count == 0) return;
        var clamped = Math.Clamp(initialIndex, 0, tracks.Count - 1);
        Emit(_snapshot with { Queue = tracks.ToList(), CurrentIndex = clamped, ErrorMessage = null });
        await LoadAndPlayIndexAsync(clamped);
    }

    public async Task PlaySingleAsync(TantifyTrack track)
    {
        // Strip stale auto-recommended Up Next tracks when selecting a new song
        // and ensure the newly selected song becomes active with Up Next right after it.
        var baseQueue = _snapshot.Queue
            .Where(t => !_autoplayTrackIds.Contains(t.Id))
            .Where(t => !string.Equals(t.Id, track.Id, StringComparison.Ordinal))
            .ToList();

        _autoplayTrackIds.Clear();
        baseQueue.Add(track);
        var targetIdx = baseQueue.Count - 1;
        Emit(_snapshot with { Queue = baseQueue, CurrentIndex = targetIdx });
        await LoadAndPlayIndexAsync(targetIdx);
    }

    public void AddToQueue(TantifyTrack track)
        => Emit(_snapshot with { Queue = _snapshot.Queue.Append(track).ToList() });

    public void PlayNext(TantifyTrack track)
    {
        var list = _snapshot.Queue.ToList();
        var insertAt = Math.Clamp(_snapshot.CurrentIndex + 1, 0, list.Count);
        list.Insert(insertAt, track);
        Emit(_snapshot with { Queue = list });
    }

    public void RemoveFromQueue(int index)
    {
        if (index < 0 || index >= _snapshot.Queue.Count) return;
        var list = _snapshot.Queue.ToList();
        list.RemoveAt(index);
        var nextIdx = _snapshot.CurrentIndex;
        if (index < nextIdx) nextIdx--;
        else if (index == nextIdx) nextIdx = list.Count == 0 ? -1 : Math.Clamp(nextIdx, 0, list.Count - 1);
        Emit(_snapshot with { Queue = list, CurrentIndex = nextIdx });
    }

    public Task JumpToQueueIndexAsync(int index)
        => index >= 0 && index < _snapshot.Queue.Count ? LoadAndPlayIndexAsync(index) : Task.CompletedTask;

    private async Task LoadAndPlayIndexAsync(int index)
    {
        if (index < 0 || index >= _snapshot.Queue.Count) return;
        var nonce = Interlocked.Increment(ref _playRequestNonce);
        var cts = new CancellationTokenSource();
        var prevCts = Interlocked.Exchange(ref _loadCts, cts);
        if (prevCts is not null)
        {
            try { prevCts.Cancel(); } catch { }
            try { prevCts.Dispose(); } catch { }
        }
        var ct = cts.Token;

        _fallbackAttemptCount = 0;
        _failedStreamUrls.Clear();
        var track = _snapshot.Queue[index];
        // Once an auto-recommended track starts playing, promote it out of unplayed autoplay suggestions.
        _autoplayTrackIds.Remove(track.Id);
        RecordPlayedTrack(track);

        // Immediately clear stale auto-recommended tracks ahead of CurrentIndex so Up Next
        // synchronizes cleanly with the newly playing song.
        var prunedQueue = new List<TantifyTrack>(_snapshot.Queue.Count);
        for (int i = 0; i < _snapshot.Queue.Count; i++)
        {
            var item = _snapshot.Queue[i];
            if (i <= index || !_autoplayTrackIds.Contains(item.Id))
                prunedQueue.Add(item);
        }

        Emit(_snapshot with
        {
            Queue = prunedQueue,
            CurrentIndex = index,
            IsResolving = true,
            Position = TimeSpan.Zero,
            Duration = track.Duration,
            BufferedFraction = 0.0,
            ErrorMessage = null
        });

        try
        {
            _downloadedPaths.TryGetValue(track.Id, out var offlinePath);
            var sourced = await _registry.ResolveTrackAsync(
                track,
                _activeAudioPluginId,
                _preferredQuality,
                _preferOffline,
                offlinePath,
                ct);

            if (nonce != _playRequestNonce || ct.IsCancellationRequested) return;

            Emit(_snapshot with { CurrentSourcedTrack = sourced, IsResolving = false, IsBuffering = true });
            await _engine.OpenAndPlayAsync(sourced.PlayableUri);
            if (nonce != _playRequestNonce || ct.IsCancellationRequested) return;

            TrackStarted?.Invoke(track);
            _ = SynchronizeUpNextAndPrefetchAsync(track, index, nonce);
        }
        catch (OperationCanceledException) when (nonce != _playRequestNonce || ct.IsCancellationRequested)
        {
            // Superseded by a newer track selection.
        }
        catch (Exception ex)
        {
            if (nonce != _playRequestNonce) return;
            Emit(_snapshot with { IsResolving = false, IsBuffering = false, IsPlaying = false, ErrorMessage = ex.Message });
        }
    }

    private async Task HandlePlaybackFailedAsync(string errorMessage, int failedNonce)
    {
        var nonce = Volatile.Read(ref _playRequestNonce);
        if (failedNonce != nonce) return;
        var sourced = _snapshot.CurrentSourcedTrack;
        var track = _snapshot.CurrentTrack;
        if (sourced is null || track is null || sourced.SelectedSource.IsLocalFile)
        {
            Emit(_snapshot with { IsBuffering = false, IsPlaying = false, ErrorMessage = errorMessage });
            return;
        }

        _failedStreamUrls.Add(sourced.PlayableUri);

        // 1. Try another stream option within the current sourced track (e.g. switch OPUS -> AAC/M4A)
        var nextOption = sourced.Sources.FirstOrDefault(s => !_failedStreamUrls.Contains(s.Url) && !s.IsExpired);
        if (nextOption is not null && _fallbackAttemptCount < 3)
        {
            _fallbackAttemptCount++;
            try
            {
                var updated = sourced with { SelectedSource = nextOption };
                if (nonce != _playRequestNonce) return;
                Emit(_snapshot with { CurrentSourcedTrack = updated, IsBuffering = true, ErrorMessage = null });
                await _engine.OpenAndPlayAsync(updated.PlayableUri);
                return;
            }
            catch { }
        }

        // 2. Fallback to alternative audio plugin (e.g., JioSaavn 320kbps AAC or Piped)
        if (_fallbackAttemptCount < 4)
        {
            _fallbackAttemptCount = 4;
            try
            {
                var altPluginId = !string.Equals(sourced.SelectedSource.PluginId, "jiosaavn-api", StringComparison.OrdinalIgnoreCase)
                    ? "jiosaavn-api"
                    : "piped";
                var altSourced = await _registry.ResolveTrackAsync(
                    track,
                    altPluginId,
                    _preferredQuality,
                    preferOffline: false,
                    offlineMatchPath: null);

                if (nonce != _playRequestNonce) return;
                if (!_failedStreamUrls.Contains(altSourced.PlayableUri))
                {
                    Emit(_snapshot with { CurrentSourcedTrack = altSourced, IsBuffering = true, ErrorMessage = null });
                    await _engine.OpenAndPlayAsync(altSourced.PlayableUri);
                    return;
                }
            }
            catch { }
        }

        if (nonce == _playRequestNonce)
        {
            Emit(_snapshot with { IsBuffering = false, IsPlaying = false, ErrorMessage = errorMessage });
        }
    }

    private async Task SynchronizeUpNextAndPrefetchAsync(TantifyTrack track, int currentIndex, int playNonce)
    {
        var syncNonce = Interlocked.Increment(ref _upNextSyncNonce);
        var cts = new CancellationTokenSource();
        var prevCts = Interlocked.Exchange(ref _upNextSyncCts, cts);
        if (prevCts is not null)
        {
            try { prevCts.Cancel(); } catch { }
            try { prevCts.Dispose(); } catch { }
        }
        var ct = cts.Token;

        if (AutoplaySimilarMusic && _snapshot.RepeatMode == PlaybackRepeatMode.None)
        {
            try
            {
                var similar = await _registry.GetSimilarTracksAsync(track, _activeAudioPluginId, 12, ct);
                if (syncNonce != _upNextSyncNonce || playNonce != _playRequestNonce || ct.IsCancellationRequested)
                    return;

                var currentSnapshot = _snapshot;
                var idxNow = currentSnapshot.CurrentIndex;
                if (idxNow < 0 || idxNow >= currentSnapshot.Queue.Count || currentSnapshot.Queue[idxNow].Id != track.Id)
                    return;

                // Preserve played prefix [0..idxNow] and any explicit user-queued tracks after idxNow
                var prefix = currentSnapshot.Queue.Take(idxNow + 1).ToList();
                var manualAhead = currentSnapshot.Queue
                    .Skip(idxNow + 1)
                    .Where(q => !_autoplayTrackIds.Contains(q.Id))
                    .ToList();

                var existingManualIds = new HashSet<string>(prefix.Select(t => t.Id).Concat(manualAhead.Select(t => t.Id)));
                var toAdd = similar
                    .Where(s => !TrackSimilarityFilter.IsSameSong(track, s) &&
                                !WasAlreadyPlayedOrQueued(s, existingManualIds))
                    .ToList();

                _autoplayTrackIds.Clear();
                foreach (var s in toAdd)
                    _autoplayTrackIds.Add(s.Id);

                var synchronizedQueue = prefix.Concat(manualAhead).Concat(toAdd).ToList();
                Emit(currentSnapshot with { Queue = synchronizedQueue });
            }
            catch (OperationCanceledException) { return; }
            catch { }
        }

        try
        {
            // Defer next-track stream pre-resolution slightly so active playback stays smooth.
            await Task.Delay(500, ct);
            if (syncNonce != _upNextSyncNonce || playNonce != _playRequestNonce || ct.IsCancellationRequested)
                return;

            var snap = _snapshot;
            var nextIdx = snap.CurrentIndex + 1;
            if (nextIdx >= snap.Queue.Count) return;

            var nextTrack = snap.Queue[nextIdx];
            _downloadedPaths.TryGetValue(nextTrack.Id, out var offlinePath);
            await _registry.ResolveTrackAsync(
                nextTrack,
                _activeAudioPluginId,
                _preferredQuality,
                _preferOffline,
                offlinePath,
                ct);
        }
        catch { }
    }

    private async Task AutoplayNextSimilarAsync(TantifyTrack track)
    {
        try
        {
            var similar = await _registry.GetSimilarTracksAsync(track, _activeAudioPluginId, 10);
            var existingIds = new HashSet<string>(_snapshot.Queue.Select(t => t.Id));
            var toAdd = similar
                .Where(s => !TrackSimilarityFilter.IsSameSong(track, s) &&
                            !WasAlreadyPlayedOrQueued(s, existingIds))
                .ToList();

            if (toAdd.Count > 0)
            {
                foreach (var s in toAdd) _autoplayTrackIds.Add(s.Id);
                var playIdx = _snapshot.Queue.Count;
                var newQueue = _snapshot.Queue.Concat(toAdd).ToList();
                Emit(_snapshot with { Queue = newQueue });
                await LoadAndPlayIndexAsync(playIdx);
            }
        }
        catch { }
    }

    public async Task SwitchStreamOptionAsync(AudioStreamOption option)
    {
        var current = _snapshot.CurrentSourcedTrack;
        if (current is null) return;
        var pos = _snapshot.Position;
        Emit(_snapshot with { CurrentSourcedTrack = current with { SelectedSource = option } });
        await _engine.OpenAndPlayAsync(option.Url);
        if (pos > TimeSpan.Zero) _engine.Seek(pos);
    }

    public void TogglePlayPause()
    {
        if (_snapshot.CurrentTrack is null) return;
        _engine.TogglePlayPause();
    }

    public void Seek(TimeSpan position)
    {
        _engine.Seek(position);
        Emit(_snapshot with { Position = position });
    }

    public void SetVolume(double volume)
    {
        var clamped = Math.Clamp(volume, 0.0, 1.0);
        _engine.SetVolume(_snapshot.IsMuted ? 0 : (int)Math.Round(clamped * 100));
        Emit(_snapshot with { Volume = clamped });
    }

    public void ToggleMute()
    {
        var muted = !_snapshot.IsMuted;
        _engine.SetVolume(muted ? 0 : (int)Math.Round(_snapshot.Volume * 100));
        Emit(_snapshot with { IsMuted = muted });
    }

    public void ToggleShuffle() => Emit(_snapshot with { Shuffle = !_snapshot.Shuffle });

    public void CycleRepeatMode()
    {
        var next = _snapshot.RepeatMode switch
        {
            PlaybackRepeatMode.None => PlaybackRepeatMode.All,
            PlaybackRepeatMode.All => PlaybackRepeatMode.One,
            _ => PlaybackRepeatMode.None
        };
        Emit(_snapshot with { RepeatMode = next });
    }

    public async Task NextAsync()
    {
        if (_snapshot.Queue.Count == 0) return;
        if (_snapshot.Shuffle && _snapshot.Queue.Count > 1)
        {
            int candidate;
            do { candidate = _random.Next(_snapshot.Queue.Count); }
            while (candidate == _snapshot.CurrentIndex);
            await LoadAndPlayIndexAsync(candidate);
            return;
        }

        var nextIdx = _snapshot.CurrentIndex + 1;
        if (nextIdx < _snapshot.Queue.Count) await LoadAndPlayIndexAsync(nextIdx);
        else if (_snapshot.RepeatMode == PlaybackRepeatMode.All) await LoadAndPlayIndexAsync(0);
        else if (AutoplaySimilarMusic && _snapshot.CurrentTrack is not null)
        {
            await AutoplayNextSimilarAsync(_snapshot.CurrentTrack);
        }
    }

    public async Task PreviousAsync()
    {
        if (_snapshot.Queue.Count == 0) return;
        if (_snapshot.Position.TotalSeconds > 4)
        {
            Seek(TimeSpan.Zero);
            return;
        }

        var prevIdx = _snapshot.CurrentIndex - 1;
        if (prevIdx >= 0)
        {
            await LoadAndPlayIndexAsync(prevIdx);
        }
        else if (_snapshot.RepeatMode == PlaybackRepeatMode.All)
        {
            await LoadAndPlayIndexAsync(_snapshot.Queue.Count - 1);
        }
        else
        {
            Seek(TimeSpan.Zero);
            if (!_snapshot.IsPlaying)
                _engine.Play();
        }
    }

    private async Task HandleMediaEndedAsync(int endedNonce)
    {
        if (endedNonce != Volatile.Read(ref _playRequestNonce))
            return;
        if (_snapshot.IsResolving)
            return;
        if (Interlocked.Exchange(ref _lastHandledEndedNonce, endedNonce) == endedNonce)
            return;

        if (_snapshot.RepeatMode == PlaybackRepeatMode.One && _snapshot.CurrentIndex >= 0)
        {
            if (_snapshot.CurrentSourcedTrack is { } current && !current.SelectedSource.IsExpired)
            {
                Interlocked.Exchange(ref _lastHandledEndedNonce, -1);
                Seek(TimeSpan.Zero);
                _engine.Play();
            }
            else
            {
                await LoadAndPlayIndexAsync(_snapshot.CurrentIndex);
            }
            return;
        }
        if (_snapshot.HasNext)
        {
            await NextAsync();
            return;
        }

        if (AutoplaySimilarMusic && _snapshot.CurrentTrack is not null)
        {
            await AutoplayNextSimilarAsync(_snapshot.CurrentTrack);
        }
    }

    private static IAudioEngine CreateDefaultEngine()
    {
        if (DefaultEngineFactory is not null)
        {
            try
            {
                return DefaultEngineFactory();
            }
            catch { }
        }
        var deferred = new DeferredAudioEngine();
        return deferred;
    }

    public void WarmupEngineInBackground()
    {
        if (_engine is DeferredAudioEngine deferred)
            deferred.WarmupInBackground();
    }

    private void Emit(PlayerSnapshot next)
    {
        _snapshot = next;
        SnapshotChanged?.Invoke(next);
    }

    public void Dispose()
    {
        var loadCts = Interlocked.Exchange(ref _loadCts, null);
        if (loadCts is not null)
        {
            try { loadCts.Cancel(); } catch { }
            try { loadCts.Dispose(); } catch { }
        }
        var upNextCts = Interlocked.Exchange(ref _upNextSyncCts, null);
        if (upNextCts is not null)
        {
            try { upNextCts.Cancel(); } catch { }
            try { upNextCts.Dispose(); } catch { }
        }
        _engine.Dispose();
    }
}

/// <summary>
/// Safe fallback audio engine used when native playback libraries cannot be loaded
/// on a specific device/platform, preventing fatal application crashes.
/// </summary>
public sealed class NullAudioEngine : IAudioEngine
{
    public event Action<bool>? PlayingChanged;
    public event Action<bool>? BufferingChanged;
    public event Action<TimeSpan>? PositionChanged;
    public event Action<TimeSpan>? DurationChanged { add { } remove { } }
    public event Action? MediaEnded { add { } remove { } }

    public bool IsPlaying => false;

    public Task OpenAndPlayAsync(string uri)
    {
        PlayingChanged?.Invoke(false);
        BufferingChanged?.Invoke(false);
        return Task.CompletedTask;
    }

    public void Play() => PlayingChanged?.Invoke(false);
    public void Pause() => PlayingChanged?.Invoke(false);
    public void TogglePlayPause() => PlayingChanged?.Invoke(false);
    public void Seek(TimeSpan position) => PositionChanged?.Invoke(position);
    public void SetVolume(int volumePercent) { }
    public void Dispose() { }
}
