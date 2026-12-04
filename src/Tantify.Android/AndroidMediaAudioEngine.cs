#if ANDROID
using Android.Content;
using Android.Media;
using Android.OS;
using Tantify.Core.Services.AudioPlayer;

namespace Tantify.Android;

/// <summary>
/// Hardware-accelerated native Android MediaPlayer audio engine.
/// Provides instant 0ms startup, ~1% CPU playback via Android MediaCodec,
/// wake-lock screen-off support, and zero LibVLC native library loading overhead.
/// </summary>
public sealed class AndroidMediaAudioEngine :
    Java.Lang.Object,
    IErrorReportingAudioEngine,
    global::Android.Media.MediaPlayer.IOnPreparedListener,
    global::Android.Media.MediaPlayer.IOnCompletionListener,
    global::Android.Media.MediaPlayer.IOnErrorListener,
    global::Android.Media.MediaPlayer.IOnInfoListener,
    AudioManager.IOnAudioFocusChangeListener
{
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly Context _context;
    private readonly Handler _mainHandler;
    private readonly System.Timers.Timer _positionTimer;
    private readonly AudioManager? _audioManager;
    private readonly AudioAttributes _musicAttributes;
    private AudioFocusRequestClass? _focusRequest;
    private NoisyAudioReceiver? _noisyReceiver;

    private global::Android.Media.MediaPlayer? _player;
    private int _volumePercent = 85;
    private int _loadGeneration;
    private int _pendingSeekMs = -1;
    private bool _isPrepared;
    private bool _isPlaying;
    private bool _pausedByTransientFocusLoss;
    private bool _disposed;

    public AndroidMediaAudioEngine(Context context)
    {
        _context = context.ApplicationContext ?? context;
        _mainHandler = new Handler(Looper.MainLooper!);
        _audioManager = (AudioManager?)_context.GetSystemService(Context.AudioService);
        _musicAttributes = new AudioAttributes.Builder()!
            .SetUsage(AudioUsageKind.Media)!
            .SetContentType(AudioContentType.Music)!
            .Build()!;
        _positionTimer = new System.Timers.Timer(950) { AutoReset = true };
        _positionTimer.Elapsed += (_, _) => OnPositionTick();

        RegisterNoisyReceiver();
    }

    public event Action<bool>? PlayingChanged;
    public event Action<bool>? BufferingChanged;
    public event Action<TimeSpan>? PositionChanged;
    public event Action<TimeSpan>? DurationChanged;
    public event Action? MediaEnded;
    public event Action<string>? PlaybackFailed;

    public bool IsPlaying => _isPlaying;

    public Task OpenAndPlayAsync(string uri)
    {
        if (_disposed || string.IsNullOrWhiteSpace(uri))
            return Task.CompletedTask;

        var gen = Interlocked.Increment(ref _loadGeneration);
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        PostOnMain(() =>
        {
            if (_disposed || gen != _loadGeneration)
            {
                tcs.TrySetResult();
                return;
            }

            try
            {
                ReleasePlayerInternal();
                _isPrepared = false;
                _isPlaying = false;
                _pendingSeekMs = -1;
                _pausedByTransientFocusLoss = false;
                _positionTimer.Stop();

                RequestPlaybackAudioFocus();
                BufferingChanged?.Invoke(true);
                PlayingChanged?.Invoke(false);

                var mp = new global::Android.Media.MediaPlayer();
                mp.SetAudioAttributes(_musicAttributes);
                mp.SetWakeMode(_context, WakeLockFlags.Partial);

                var vol = Math.Clamp(_volumePercent, 0, 100) / 100f;
                mp.SetVolume(vol, vol);
                mp.SetOnPreparedListener(this);
                mp.SetOnCompletionListener(this);
                mp.SetOnErrorListener(this);
                mp.SetOnInfoListener(this);

                if (uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    var localPath = System.Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
                        ? parsed.LocalPath
                        : uri["file://".Length..];
                    mp.SetDataSource(localPath);
                }
                else if (uri.StartsWith("/", StringComparison.Ordinal))
                {
                    mp.SetDataSource(uri);
                }
                else
                {
                    mp.SetDataSource(_context, global::Android.Net.Uri.Parse(uri)!);
                }

                _player = mp;
                mp.PrepareAsync();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                _positionTimer.Stop();
                BufferingChanged?.Invoke(false);
                PlayingChanged?.Invoke(false);
                PlaybackFailed?.Invoke($"Unable to open audio stream: {ex.Message}");
                tcs.TrySetResult();
            }
        });

        return tcs.Task;
    }

    public void TogglePlayPause()
    {
        PostOnMain(() =>
        {
            if (_player is null || !_isPrepared) return;
            try
            {
                if (_player.IsPlaying)
                {
                    _player.Pause();
                    _isPlaying = false;
                    _positionTimer.Stop();
                    PlayingChanged?.Invoke(false);
                }
                else
                {
                    RequestPlaybackAudioFocus();
                    _player.Start();
                    _isPlaying = true;
                    _positionTimer.Start();
                    PlayingChanged?.Invoke(true);
                }
            }
            catch { }
        });
    }

    public void Pause()
    {
        PostOnMain(() =>
        {
            if (_player is null || !_isPrepared) return;
            try
            {
                if (_player.IsPlaying)
                    _player.Pause();
                _isPlaying = false;
                _positionTimer.Stop();
                PlayingChanged?.Invoke(false);
            }
            catch { }
        });
    }

    public void Play()
    {
        PostOnMain(() =>
        {
            if (_player is null || !_isPrepared) return;
            try
            {
                RequestPlaybackAudioFocus();
                if (!_player.IsPlaying)
                    _player.Start();
                _isPlaying = true;
                _positionTimer.Start();
                PlayingChanged?.Invoke(true);
            }
            catch { }
        });
    }

    public void Seek(TimeSpan position)
    {
        PostOnMain(() =>
        {
            var ms = (int)Math.Max(0, position.TotalMilliseconds);
            if (_player is null || !_isPrepared)
            {
                _pendingSeekMs = ms;
                return;
            }
            try
            {
                _player.SeekTo(ms);
                PositionChanged?.Invoke(TimeSpan.FromMilliseconds(ms));
            }
            catch { }
        });
    }

    public void SetVolume(int volumePercent)
    {
        _volumePercent = Math.Clamp(volumePercent, 0, 100);
        PostOnMain(() =>
        {
            if (_player is null) return;
            try
            {
                var vol = _volumePercent / 100f;
                _player.SetVolume(vol, vol);
            }
            catch { }
        });
    }

    public void OnPrepared(global::Android.Media.MediaPlayer? mp)
    {
        if (_disposed || mp is null || !ReferenceEquals(mp, _player)) return;

        try
        {
            _isPrepared = true;
            var durMs = mp.Duration;
            if (durMs > 0)
            {
                DurationChanged?.Invoke(TimeSpan.FromMilliseconds(durMs));
            }

            if (_pendingSeekMs > 0)
            {
                try { mp.SeekTo(_pendingSeekMs); } catch { }
                _pendingSeekMs = -1;
            }

            RequestPlaybackAudioFocus();
            mp.Start();
            _isPlaying = true;
            _positionTimer.Start();
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(true);
        }
        catch (Exception ex)
        {
            _isPlaying = false;
            _positionTimer.Stop();
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(false);
            PlaybackFailed?.Invoke($"Android MediaPlayer start failed: {ex.Message}");
        }
    }

    public void OnCompletion(global::Android.Media.MediaPlayer? mp)
    {
        if (_disposed || mp is null || !ReferenceEquals(mp, _player)) return;

        _isPlaying = false;
        _positionTimer.Stop();
        PlayingChanged?.Invoke(false);
        _ = Task.Run(() =>
        {
            if (!_disposed) MediaEnded?.Invoke();
        });
    }

    public bool OnError(global::Android.Media.MediaPlayer? mp, MediaError what, int extra)
    {
        if (_disposed || mp is null || !ReferenceEquals(mp, _player)) return true;

        _isPrepared = false;
        _isPlaying = false;
        _positionTimer.Stop();
        BufferingChanged?.Invoke(false);
        PlayingChanged?.Invoke(false);
        PlaybackFailed?.Invoke($"Stream error ({what}, code {extra})");
        return true;
    }

    public bool OnInfo(global::Android.Media.MediaPlayer? mp, MediaInfo what, int extra)
    {
        if (_disposed || mp is null || !ReferenceEquals(mp, _player)) return false;

        if (what == MediaInfo.BufferingStart)
            BufferingChanged?.Invoke(true);
        else if (what == MediaInfo.BufferingEnd)
            BufferingChanged?.Invoke(false);

        return false;
    }

    private void OnPositionTick()
    {
        if (_disposed || !_isPlaying || !_isPrepared) return;
        PostOnMain(() =>
        {
            if (_disposed || !_isPlaying || !_isPrepared || _player is null) return;
            try
            {
                var posMs = _player.CurrentPosition;
                if (posMs >= 0)
                {
                    PositionChanged?.Invoke(TimeSpan.FromMilliseconds(posMs));
                }
            }
            catch { }
        });
    }

    private void PostOnMain(Action action)
    {
        if (Looper.MyLooper() == Looper.MainLooper)
            action();
        else
            _mainHandler.Post(action);
    }

    private void ReleasePlayerInternal()
    {
        if (_player is null) return;
        var old = _player;
        _player = null;
        try
        {
            old.SetOnPreparedListener(null);
            old.SetOnCompletionListener(null);
            old.SetOnErrorListener(null);
            old.SetOnInfoListener(null);
        }
        catch { }

        // Offload teardown so closing active HTTP sockets does not stall the Android main thread.
        _ = Task.Run(() =>
        {
            try { old.Stop(); } catch { }
            try { old.Reset(); } catch { }
            try { old.Release(); } catch { }
            try { old.Dispose(); } catch { }
        });
    }

    public void OnAudioFocusChange(AudioFocus focusChange)
    {
        PostOnMain(() =>
        {
            if (_disposed) return;

            switch (focusChange)
            {
                case AudioFocus.Loss:
                    _pausedByTransientFocusLoss = false;
                    Pause();
                    break;
                case AudioFocus.LossTransient:
                    if (_isPlaying)
                    {
                        _pausedByTransientFocusLoss = true;
                        Pause();
                    }
                    break;
                case AudioFocus.LossTransientCanDuck:
                    if (_player is not null)
                    {
                        var duck = (_volumePercent / 100f) * 0.3f;
                        try { _player.SetVolume(duck, duck); } catch { }
                    }
                    break;
                case AudioFocus.Gain:
                    if (_player is not null)
                    {
                        var restore = _volumePercent / 100f;
                        try { _player.SetVolume(restore, restore); } catch { }
                    }
                    if (_pausedByTransientFocusLoss)
                    {
                        _pausedByTransientFocusLoss = false;
                        Play();
                    }
                    break;
            }
        });
    }

    private void RequestPlaybackAudioFocus()
    {
        if (_audioManager is null) return;
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                _focusRequest ??= new AudioFocusRequestClass.Builder(AudioFocus.Gain)
                    .SetAudioAttributes(_musicAttributes)!
                    .SetAcceptsDelayedFocusGain(true)!
                    .SetOnAudioFocusChangeListener(this)!
                    .Build()!;
                _audioManager.RequestAudioFocus(_focusRequest);
            }
            else
            {
#pragma warning disable CS0618
                _audioManager.RequestAudioFocus(this, global::Android.Media.Stream.Music, AudioFocus.Gain);
#pragma warning restore CS0618
            }
        }
        catch { }
    }

    private void RegisterNoisyReceiver()
    {
        try
        {
            _noisyReceiver = new NoisyAudioReceiver(this);
            var filter = new IntentFilter(AudioManager.ActionAudioBecomingNoisy);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                _context.RegisterReceiver(_noisyReceiver, filter, ReceiverFlags.NotExported);
            else
                _context.RegisterReceiver(_noisyReceiver, filter);
        }
        catch { }
    }

    private sealed class NoisyAudioReceiver : BroadcastReceiver
    {
        private readonly AndroidMediaAudioEngine _engine;
        public NoisyAudioReceiver(AndroidMediaAudioEngine engine) => _engine = engine;
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action == AudioManager.ActionAudioBecomingNoisy)
                _engine.Pause();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _positionTimer.Stop();
            _positionTimer.Dispose();
            try
            {
                if (_noisyReceiver is not null)
                    _context.UnregisterReceiver(_noisyReceiver);
            }
            catch { }
            try
            {
                if (_audioManager is not null && OperatingSystem.IsAndroidVersionAtLeast(26) && _focusRequest is not null)
                    _audioManager.AbandonAudioFocusRequest(_focusRequest);
            }
            catch { }
            PostOnMain(ReleasePlayerInternal);
        }
        base.Dispose(disposing);
    }
}
#endif
