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

/// <summary>
/// Cross-platform LibVLCSharp audio engine (Windows + Android).
/// Configured with browser user-agent and network buffering to reliably stream
/// YouTube (googlevideo), JioSaavn, Piped, Invidious, and local audio.
/// </summary>
public sealed class LibVlcAudioEngine : IAudioEngine
{
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly LibVLC _libVlc;
    private readonly MediaPlayer _player;

    public LibVlcAudioEngine()
    {
        InitializeLibVlcCore();

        _libVlc = new LibVLC(
            "--no-video",
            $"--http-user-agent={BrowserUserAgent}",
            "--http-referrer=https://www.youtube.com/",
            "--network-caching=3000",
            "--live-caching=3000",
            "--file-caching=2000");

        _player = new MediaPlayer(_libVlc);

        _player.Playing += (_, _) =>
        {
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(true);
        };
        _player.Paused += (_, _) => PlayingChanged?.Invoke(false);
        _player.Stopped += (_, _) => PlayingChanged?.Invoke(false);
        _player.EncounteredError += (_, _) =>
        {
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(false);
        };
        _player.Buffering += (_, e) => BufferingChanged?.Invoke(e.Cache < 100f);
        _player.TimeChanged += (_, e) => PositionChanged?.Invoke(TimeSpan.FromMilliseconds(Math.Max(0, e.Time)));
        _player.LengthChanged += (_, e) => DurationChanged?.Invoke(TimeSpan.FromMilliseconds(Math.Max(0, e.Length)));
        _player.EndReached += (_, _) => MediaEnded?.Invoke();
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

        LibVLCSharp.Shared.Core.Initialize();
    }

    public event Action<bool>? PlayingChanged;
    public event Action<bool>? BufferingChanged;
    public event Action<TimeSpan>? PositionChanged;
    public event Action<TimeSpan>? DurationChanged;
    public event Action? MediaEnded;

    public bool IsPlaying => _player.IsPlaying;

    public Task OpenAndPlayAsync(string uri)
    {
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

        _player.Play(media);
        return Task.CompletedTask;
    }

    public void TogglePlayPause()
    {
        if (_player.IsPlaying) _player.Pause();
        else _player.Play();
    }

    public void Pause() => _player.Pause();
    public void Play() => _player.Play();

    public void Seek(TimeSpan position)
    {
        _player.Time = (long)Math.Max(0, position.TotalMilliseconds);
    }

    public void SetVolume(int volumePercent)
    {
        _player.Volume = Math.Clamp(volumePercent, 0, 100);
    }

    public void Dispose()
    {
        _player.Dispose();
        _libVlc.Dispose();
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

    public TantifyAudioPlayer(PluginRegistry registry, IAudioEngine? engine = null)
    {
        _registry = registry;
        _engine = engine ?? new LibVlcAudioEngine();

        _engine.PlayingChanged += p => Emit(_snapshot with { IsPlaying = p });
        _engine.BufferingChanged += b => Emit(_snapshot with { IsBuffering = b });
        _engine.PositionChanged += pos => Emit(_snapshot with { Position = pos });
        _engine.DurationChanged += dur =>
        {
            if (dur > TimeSpan.Zero) Emit(_snapshot with { Duration = dur });
        };
        _engine.MediaEnded += () => _ = HandleMediaEndedAsync();
        _engine.SetVolume((int)Math.Round(_snapshot.Volume * 100));
    }

    public event Action<PlayerSnapshot>? SnapshotChanged;
    public event Action<TantifyTrack>? TrackStarted;
    public PlayerSnapshot Snapshot => _snapshot;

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

    public async Task PlayTracksAsync(IReadOnlyList<TantifyTrack> tracks, int initialIndex = 0)
    {
        if (tracks.Count == 0) return;
        var clamped = Math.Clamp(initialIndex, 0, tracks.Count - 1);
        Emit(_snapshot with { Queue = tracks.ToList(), CurrentIndex = clamped, ErrorMessage = null });
        await LoadAndPlayIndexAsync(clamped);
    }

    public async Task PlaySingleAsync(TantifyTrack track)
    {
        var idx = _snapshot.Queue.ToList().FindIndex(t => t.Id == track.Id);
        if (idx >= 0)
        {
            await LoadAndPlayIndexAsync(idx);
            return;
        }
        var nextQueue = _snapshot.Queue.Append(track).ToList();
        var targetIdx = nextQueue.Count - 1;
        Emit(_snapshot with { Queue = nextQueue, CurrentIndex = targetIdx });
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
        var track = _snapshot.Queue[index];

        Emit(_snapshot with
        {
            CurrentIndex = index,
            IsResolving = true,
            Position = TimeSpan.Zero,
            Duration = track.Duration,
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
                offlinePath);

            if (nonce != _playRequestNonce) return;

            Emit(_snapshot with { CurrentSourcedTrack = sourced, IsResolving = false });
            await _engine.OpenAndPlayAsync(sourced.PlayableUri);
            TrackStarted?.Invoke(track);
        }
        catch (Exception ex)
        {
            if (nonce != _playRequestNonce) return;
            Emit(_snapshot with { IsResolving = false, IsPlaying = false, ErrorMessage = ex.Message });
        }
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
        if (prevIdx >= 0) await LoadAndPlayIndexAsync(prevIdx);
        else if (_snapshot.RepeatMode == PlaybackRepeatMode.All) await LoadAndPlayIndexAsync(_snapshot.Queue.Count - 1);
    }

    private async Task HandleMediaEndedAsync()
    {
        if (_snapshot.RepeatMode == PlaybackRepeatMode.One && _snapshot.CurrentIndex >= 0)
        {
            await LoadAndPlayIndexAsync(_snapshot.CurrentIndex);
            return;
        }
        if (_snapshot.HasNext) await NextAsync();
    }

    private void Emit(PlayerSnapshot next)
    {
        _snapshot = next;
        SnapshotChanged?.Invoke(next);
    }

    public void Dispose() => _engine.Dispose();
}
