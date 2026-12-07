#if ANDROID
using Android.Content;
using Android.Media;
using Android.Media.Audiofx;
using Android.OS;
using Java.Nio;
using Tantify.Core.Models;
using Tantify.Core.Services.AudioPlayer;

namespace Tantify.Android;

/// <summary>
/// Crash-proof, zero-stutter Android audio engine using a 2-thread Producer-Consumer PCM pipeline:
/// - Decoder thread uses native MediaExtractor + MediaCodec to pre-decode up to ~10 seconds of
///   stereo PCM ahead into a bounded managed queue (eliminating MediaDataSource JNI callbacks
///   and WiFi jitter stalls).
/// - High-priority AudioTrack writer thread applies inline C# StereoReverbDsp and writes to
///   a ~500 ms AudioTrack buffer, owning all AudioTrack / Equalizer disposal exclusively.
/// Automatically falls back to Android MediaPlayer if container extraction fails.
/// </summary>
public sealed class AndroidMediaAudioEngine :
    Java.Lang.Object,
    IErrorReportingAudioEngine,
    IEffectsAudioEngine,
    IBufferProgressAudioEngine,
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
    private readonly PowerManager? _powerManager;
    private readonly AudioAttributes _musicAttributes;
    private readonly StereoReverbDsp _reverbDsp = new();
    private readonly object _pcmTrackLock = new();
    private readonly object _eqLock = new();
    private readonly SemaphoreSlim _audioOutGate = new(1, 1);
    private readonly ManualResetEventSlim _pauseGate = new(true);

    private AudioFocusRequestClass? _focusRequest;
    private PowerManager.WakeLock? _wakeLock;
    private NoisyAudioReceiver? _noisyReceiver;

    // Primary PCM pipeline state
    private CancellationTokenSource? _pcmCts;
    private AudioTrack? _audioTrack;
    private long _pendingPcmSeekUs = -1;
    private volatile bool _pcmActive;

    // Shared AudioFX state
    private global::Android.Media.MediaPlayer? _player;
    private global::Android.Media.Audiofx.Equalizer? _equalizer;
    private EnvironmentalReverb? _reverb;
    private PresetReverb? _presetReverb;
    private bool _envReverbUnsupported;
    private bool _presetReverbUnsupported;
    private bool _reverbIsInsertMode;
    private int _attachedAuxEffectId = -1;
    private int _attachedAudioSessionId = -1;
    private (int SessionId, bool Enabled, string Preset, double b1, double b2, double b3, double b4, double b5, double bass)? _lastAppliedEqState;
    private (int SessionId, double Speed, bool KeepPitch) _lastAppliedSpeedState;

    private AudioEffectsSettings _effects = new();
    private int _volumePercent = 85;
    private int _loadGeneration;
    private int _pendingSeekMs = -1;
    private volatile bool _isPrepared;
    private volatile bool _isPlaying;
    private bool _pausedByTransientFocusLoss;
    private volatile bool _disposed;

    public AndroidMediaAudioEngine(Context context)
    {
        _context = context.ApplicationContext ?? context;
        _mainHandler = new Handler(Looper.MainLooper!);
        _audioManager = (AudioManager?)_context.GetSystemService(Context.AudioService);
        _powerManager = (PowerManager?)_context.GetSystemService(Context.PowerService);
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
    public event Action<double>? BufferedFractionChanged;

    public bool IsPlaying => _isPlaying;
    public bool SupportsRealtimeReverbAndPitch => true;

    public void ApplyAudioEffects(AudioEffectsSettings effects)
    {
        _effects = effects;
        _reverbDsp.UpdateEffects(effects);

        if (_pcmActive)
        {
            lock (_pcmTrackLock)
            {
                if (_disposed || _audioTrack is null || !_isPrepared) return;
                ApplyEqualizerToSession(_audioTrack.AudioSessionId);
                if (_isPlaying) ApplySpeedToAudioTrack(_audioTrack);
            }
            return;
        }

        PostOnMain(() =>
        {
            if (_disposed || _player is null || !_isPrepared) return;
            ApplyAudioEffectsToPlayer(_player, applySpeed: _isPlaying);
        });
    }

    public Task OpenAndPlayAsync(string uri)
    {
        if (_disposed || string.IsNullOrWhiteSpace(uri))
            return Task.CompletedTask;

        var gen = Interlocked.Increment(ref _loadGeneration);
        SignalStopCurrentPlayback();

        _reverbDsp.ResetState();
        _reverbDsp.UpdateEffects(_effects);
        _reverbDsp.SetVolume(100);

        _isPrepared = false;
        _isPlaying = false;
        _pendingSeekMs = -1;
        Interlocked.Exchange(ref _pendingPcmSeekUs, -1);
        _pausedByTransientFocusLoss = false;
        _pauseGate.Set();
        _pcmActive = true;

        var isLocal = !uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                      !uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        BufferingChanged?.Invoke(true);
        PlayingChanged?.Invoke(false);
        BufferedFractionChanged?.Invoke(isLocal ? 1.0 : 0.0);

        var cts = new CancellationTokenSource();
        var prevCts = Interlocked.Exchange(ref _pcmCts, cts);
        if (prevCts is not null)
        {
            try { prevCts.Cancel(); } catch { }
        }

        var thread = new global::System.Threading.Thread(() => RunPcmPipeline(uri, gen, isLocal, cts))
        {
            IsBackground = true,
            Name = $"SoundWeaver-Dec-{gen}"
        };
        thread.Start();
        return Task.CompletedTask;
    }

    public void TogglePlayPause()
    {
        if (_pcmActive)
        {
            if (_isPlaying) Pause();
            else Play();
            return;
        }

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
                    ApplySpeedOnly(_player);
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
        if (_pcmActive)
        {
            _pauseGate.Reset();
            lock (_pcmTrackLock)
            {
                try { _audioTrack?.Pause(); } catch { }
            }
            ReleaseWakeLock();
            _isPlaying = false;
            PlayingChanged?.Invoke(false);
            return;
        }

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
        if (_pcmActive)
        {
            if (!_isPrepared) return;
            lock (_pcmTrackLock)
            {
                if (_audioTrack is null) return;
                try
                {
                    RequestPlaybackAudioFocus();
                    AcquireWakeLock();
                    ApplySpeedToAudioTrack(_audioTrack);
                    _audioTrack.Play();
                }
                catch { }
            }
            _pauseGate.Set();
            _isPlaying = true;
            PlayingChanged?.Invoke(true);
            return;
        }

        PostOnMain(() =>
        {
            if (_player is null || !_isPrepared) return;
            try
            {
                RequestPlaybackAudioFocus();
                ApplySpeedOnly(_player);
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
        if (_pcmActive)
        {
            var us = Math.Max(0L, (long)(position.TotalMilliseconds * 1000.0));
            Interlocked.Exchange(ref _pendingPcmSeekUs, us);
            PositionChanged?.Invoke(position < TimeSpan.Zero ? TimeSpan.Zero : position);
            return;
        }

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
        var vol = _volumePercent / 100f;

        if (_pcmActive)
        {
            lock (_pcmTrackLock)
            {
                try { _audioTrack?.SetVolume(vol); } catch { }
            }
            return;
        }

        PostOnMain(() =>
        {
            if (_player is null) return;
            try { _player.SetVolume(vol, vol); } catch { }
        });
    }

    // -------------------------------------------------------------------------
    // Producer-Consumer PCM Pipeline (MediaExtractor + MediaCodec -> Ring Buffer -> AudioTrack)
    // -------------------------------------------------------------------------

    private readonly struct PcmChunk
    {
        public readonly byte[] Data;
        public readonly int Length;
        public readonly int SampleRate;
        public readonly long PtsUs;
        public readonly bool IsSeekReset;
        public readonly bool IsEos;

        public PcmChunk(byte[] data, int length, int sampleRate, long ptsUs, bool isSeekReset = false, bool isEos = false)
        {
            Data = data;
            Length = length;
            SampleRate = sampleRate;
            PtsUs = ptsUs;
            IsSeekReset = isSeekReset;
            IsEos = isEos;
        }
    }

    private sealed class PcmRingQueue
    {
        private readonly object _lock = new();
        private readonly Queue<PcmChunk> _queue = new();
        private readonly Stack<byte[]> _pool = new();
        private readonly long _maxBufferedBytes;
        private long _bufferedBytes;
        private bool _completed;

        public PcmRingQueue(long maxBufferedBytes) => _maxBufferedBytes = maxBufferedBytes;

        public byte[] RentBuffer(int minSize)
        {
            lock (_lock)
            {
                while (_pool.Count > 0)
                {
                    var b = _pool.Pop();
                    if (b.Length >= minSize) return b;
                }
            }
            return new byte[Math.Max(minSize, 16384)];
        }

        public void ReturnBuffer(byte[]? buffer)
        {
            if (buffer is null) return;
            lock (_lock)
            {
                if (_pool.Count < 48)
                    _pool.Push(buffer);
            }
        }

        public bool Enqueue(PcmChunk chunk, CancellationToken ct)
        {
            lock (_lock)
            {
                while (!_completed && !ct.IsCancellationRequested && _bufferedBytes >= _maxBufferedBytes && !chunk.IsEos && !chunk.IsSeekReset)
                {
                    Monitor.Wait(_lock, 80);
                }

                if (ct.IsCancellationRequested)
                {
                    if (chunk.Data.Length > 0) ReturnBufferLocked(chunk.Data);
                    return false;
                }

                _queue.Enqueue(chunk);
                _bufferedBytes += chunk.Length;
                if (chunk.IsEos) _completed = true;
                Monitor.PulseAll(_lock);
                return true;
            }
        }

        public bool TryDequeue(out PcmChunk chunk, CancellationToken ct)
        {
            lock (_lock)
            {
                while (_queue.Count == 0 && !_completed && !ct.IsCancellationRequested)
                {
                    Monitor.Wait(_lock, 80);
                }

                if (ct.IsCancellationRequested || _queue.Count == 0)
                {
                    chunk = default;
                    return false;
                }

                chunk = _queue.Dequeue();
                _bufferedBytes = Math.Max(0, _bufferedBytes - chunk.Length);
                Monitor.PulseAll(_lock);
                return true;
            }
        }

        public void ClearAndResetCompletion()
        {
            lock (_lock)
            {
                while (_queue.Count > 0)
                {
                    var item = _queue.Dequeue();
                    if (item.Data.Length > 0) ReturnBufferLocked(item.Data);
                }
                _bufferedBytes = 0;
                _completed = false;
                Monitor.PulseAll(_lock);
            }
        }

        public void SignalAbort()
        {
            lock (_lock)
            {
                _completed = true;
                Monitor.PulseAll(_lock);
            }
        }

        private void ReturnBufferLocked(byte[] b)
        {
            if (_pool.Count < 48) _pool.Push(b);
        }
    }

    private void RunPcmPipeline(string uri, int gen, bool isLocal, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        MediaExtractor? extractor = null;
        MediaCodec? codec = null;
        PcmRingQueue? ringQueue = null;
        global::System.Threading.Thread? writerThread = null;
        bool writerStarted = false;
        bool hasDecodedAudio = false;
        bool enqueuedEos = false;
        int ctsOwners = 1;
        long durationUs = 0L;
        long lastDecodedPtsUs = 0L;
        int sampleRate = 44100;
        int channelCount = 2;

        void ReleaseCtsOwner()
        {
            if (Interlocked.Decrement(ref ctsOwners) == 0)
            {
                if (ReferenceEquals(_pcmCts, cts))
                    Interlocked.CompareExchange(ref _pcmCts, null, cts);
                try { cts.Dispose(); } catch { }
            }
        }

        try
        {
            if (ct.IsCancellationRequested || gen != _loadGeneration || _disposed)
                return;

            extractor = new MediaExtractor();
            ConfigureExtractorDataSource(extractor, uri);

            if (ct.IsCancellationRequested || gen != _loadGeneration || _disposed)
                return;

            int audioTrackIdx = -1;
            MediaFormat? audioFormat = null;
            string? mime = null;

            for (int i = 0; i < extractor.TrackCount; i++)
            {
                var fmt = extractor.GetTrackFormat(i);
                var m = fmt.GetString(MediaFormat.KeyMime);
                if (!string.IsNullOrWhiteSpace(m) && m.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                {
                    audioTrackIdx = i;
                    audioFormat = fmt;
                    mime = m;
                    break;
                }
            }

            if (audioTrackIdx < 0 || audioFormat is null || string.IsNullOrWhiteSpace(mime))
                throw new InvalidOperationException("No audio track found in media source.");

            extractor.SelectTrack(audioTrackIdx);

            sampleRate = audioFormat.ContainsKey(MediaFormat.KeySampleRate)
                ? Math.Clamp(audioFormat.GetInteger(MediaFormat.KeySampleRate), 8000, 192000)
                : 44100;
            channelCount = audioFormat.ContainsKey(MediaFormat.KeyChannelCount)
                ? Math.Clamp(audioFormat.GetInteger(MediaFormat.KeyChannelCount), 1, 8)
                : 2;
            durationUs = audioFormat.ContainsKey(MediaFormat.KeyDuration)
                ? audioFormat.GetLong(MediaFormat.KeyDuration)
                : 0L;

            if (ct.IsCancellationRequested || gen != _loadGeneration || _disposed)
                return;

            if (durationUs > 0)
            {
                DurationChanged?.Invoke(TimeSpan.FromTicks(durationUs * 10));
            }

            codec = MediaCodec.CreateDecoderByType(mime);
            codec.Configure(audioFormat, null, null, MediaCodecConfigFlags.None);
            codec.Start();

            var pendingSeek = Interlocked.Exchange(ref _pendingPcmSeekUs, -1);
            if (pendingSeek > 0)
            {
                extractor.SeekTo(pendingSeek, MediaExtractorSeekTo.ClosestSync);
            }

            // Up to ~8 seconds of pre-decoded stereo 16-bit PCM queued ahead in memory (~1.4 MB)
            long maxBufferBytes = (long)sampleRate * 4L * 8L;
            ringQueue = new PcmRingQueue(maxBufferBytes);

            var localQueue = ringQueue;
            var initialRate = sampleRate;
            Interlocked.Increment(ref ctsOwners);
            writerThread = new global::System.Threading.Thread(() =>
            {
                try
                {
                    RunAudioTrackWriter(localQueue, initialRate, gen, ct);
                }
                finally
                {
                    ReleaseCtsOwner();
                }
            })
            {
                IsBackground = true,
                Name = $"SoundWeaver-Out-{gen}"
            };
            writerStarted = true;
            writerThread.Start();

            var bufferInfo = new MediaCodec.BufferInfo();
            byte[] scratchRaw = new byte[32768];
            bool inputEos = false;
            bool outputEos = false;
            long lastBufferedEmitTick = 0;
            int consecutiveEmptyAfterInputEos = 0;

            while (!outputEos && !ct.IsCancellationRequested && gen == _loadGeneration && !_disposed)
            {
                // Handle live seek requests cleanly on decoder thread
                var seekTargetUs = Interlocked.Exchange(ref _pendingPcmSeekUs, -1);
                if (seekTargetUs >= 0)
                {
                    extractor.SeekTo(seekTargetUs, MediaExtractorSeekTo.ClosestSync);
                    codec.Flush();
                    ringQueue.ClearAndResetCompletion();
                    ringQueue.Enqueue(new PcmChunk([], 0, sampleRate, seekTargetUs, isSeekReset: true), ct);
                    inputEos = false;
                    outputEos = false;
                }

                // 1. Feed compressed frames to decoder
                if (!inputEos)
                {
                    int fed = 0;
                    while (fed < 4 && !inputEos && !ct.IsCancellationRequested && gen == _loadGeneration)
                    {
                        int inIdx = codec.DequeueInputBuffer(fed == 0 ? 2000 : 0);
                        if (inIdx < 0) break;

                        ByteBuffer? inBuf = codec.GetInputBuffer(inIdx);
                        if (inBuf is null)
                        {
                            codec.QueueInputBuffer(inIdx, 0, 0, 0, MediaCodecBufferFlags.None);
                            break;
                        }

                        inBuf.Clear();
                        int sampleSize = extractor.ReadSampleData(inBuf, 0);
                        if (sampleSize < 0)
                        {
                            codec.QueueInputBuffer(inIdx, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                            inputEos = true;
                        }
                        else
                        {
                            long ptsUs = extractor.SampleTime;
                            codec.QueueInputBuffer(inIdx, 0, sampleSize, Math.Max(0L, ptsUs), MediaCodecBufferFlags.None);
                            extractor.Advance();
                            fed++;
                        }
                    }
                }

                // 2. Drain decoded PCM frames into C# preload ring queue
                bool firstDrain = true;
                bool drainedAnyInPass = false;
                while (!outputEos && !ct.IsCancellationRequested && gen == _loadGeneration && !_disposed)
                {
                    int outIdx = codec.DequeueOutputBuffer(bufferInfo, firstDrain ? (inputEos ? 5000 : 3000) : 0);
                    firstDrain = false;

                    if (outIdx == (int)MediaCodecInfoState.TryAgainLater)
                        break;

                    if (outIdx == (int)MediaCodecInfoState.OutputBuffersChanged)
                        continue;

                    if (outIdx == (int)MediaCodecInfoState.OutputFormatChanged)
                    {
                        var outFmt = codec.OutputFormat;
                        if (outFmt.ContainsKey(MediaFormat.KeyChannelCount))
                            channelCount = Math.Clamp(outFmt.GetInteger(MediaFormat.KeyChannelCount), 1, 8);
                        if (outFmt.ContainsKey(MediaFormat.KeySampleRate))
                            sampleRate = Math.Clamp(outFmt.GetInteger(MediaFormat.KeySampleRate), 8000, 192000);
                        continue;
                    }

                    if (outIdx < 0)
                        break;

                    drainedAnyInPass = true;
                    consecutiveEmptyAfterInputEos = 0;
                    if (bufferInfo.PresentationTimeUs > lastDecodedPtsUs)
                        lastDecodedPtsUs = bufferInfo.PresentationTimeUs;

                    if (bufferInfo.Size > 0)
                    {
                        ByteBuffer? outBuf = codec.GetOutputBuffer(outIdx);
                        if (outBuf is not null)
                        {
                            if (scratchRaw.Length < bufferInfo.Size)
                                scratchRaw = new byte[bufferInfo.Size];

                            outBuf.Position(bufferInfo.Offset);
                            outBuf.Limit(bufferInfo.Offset + bufferInfo.Size);
                            outBuf.Get(scratchRaw, 0, bufferInfo.Size);

                            int neededStereo = channelCount == 1 ? (bufferInfo.Size & ~1) * 2 :
                                               channelCount == 2 ? (bufferInfo.Size & ~3) :
                                               (bufferInfo.Size / (channelCount * 2)) * 4;

                            if (neededStereo >= 4)
                            {
                                var stereoBuf = ringQueue.RentBuffer(neededStereo);
                                int stereoBytes = NormalizeToStereoS16(scratchRaw, bufferInfo.Size, channelCount, stereoBuf);
                                if (stereoBytes >= 4)
                                {
                                    hasDecodedAudio = true;
                                    if (!ringQueue.Enqueue(new PcmChunk(stereoBuf, stereoBytes, sampleRate, bufferInfo.PresentationTimeUs), ct))
                                        break;
                                }
                                else
                                {
                                    ringQueue.ReturnBuffer(stereoBuf);
                                }
                            }
                        }

                        if (!isLocal && durationUs > 0 && bufferInfo.PresentationTimeUs >= 0)
                        {
                            var now = global::System.Environment.TickCount64;
                            if (now - lastBufferedEmitTick >= 250)
                            {
                                lastBufferedEmitTick = now;
                                var ratio = Math.Clamp(bufferInfo.PresentationTimeUs / (double)durationUs, 0.0, 1.0);
                                BufferedFractionChanged?.Invoke(ratio);
                            }
                        }
                    }

                    codec.ReleaseOutputBuffer(outIdx, false);

                    if ((bufferInfo.Flags & MediaCodecBufferFlags.EndOfStream) != 0)
                    {
                        outputEos = true;
                        enqueuedEos = true;
                        if (!isLocal) BufferedFractionChanged?.Invoke(1.0);
                        ringQueue.Enqueue(new PcmChunk([], 0, sampleRate, Math.Max(durationUs, lastDecodedPtsUs), isEos: true), ct);
                    }
                }

                // Some Android hardware/C2 codecs never set EndOfStream flag after flushing final output frame.
                if (inputEos && !outputEos && !drainedAnyInPass && !ct.IsCancellationRequested && gen == _loadGeneration && !_disposed)
                {
                    if (++consecutiveEmptyAfterInputEos >= 35)
                    {
                        outputEos = true;
                        enqueuedEos = true;
                        if (!isLocal) BufferedFractionChanged?.Invoke(1.0);
                        ringQueue.Enqueue(new PcmChunk([], 0, sampleRate, Math.Max(durationUs, lastDecodedPtsUs), isEos: true), ct);
                    }
                }
            }
        }
        catch (System.OperationCanceledException)
        {
            // Normal track switch / disposal
        }
        catch (Exception ex)
        {
            global::System.Diagnostics.Debug.WriteLine($"[SoundWeaver PCM Engine] Error: {ex.Message}");
            if (!hasDecodedAudio && !ct.IsCancellationRequested && gen == _loadGeneration && !_disposed)
            {
                ringQueue?.SignalAbort();
                if (writerStarted && writerThread is not null)
                {
                    try { writerThread.Join(500); } catch { }
                }
                CleanupCodecAndExtractor(codec, extractor);
                codec = null;
                extractor = null;
                StartMediaPlayerFallback(uri, gen);
                return;
            }

            if (hasDecodedAudio && ringQueue is not null && !enqueuedEos &&
                !ct.IsCancellationRequested && gen == _loadGeneration && !_disposed &&
                durationUs > 0 && lastDecodedPtsUs >= durationUs - 8_000_000L)
            {
                enqueuedEos = true;
                if (!isLocal) BufferedFractionChanged?.Invoke(1.0);
                ringQueue.Enqueue(new PcmChunk([], 0, sampleRate, Math.Max(durationUs, lastDecodedPtsUs), isEos: true), ct);
            }
            else if (!ct.IsCancellationRequested && gen == _loadGeneration && !_disposed)
            {
                _isPlaying = false;
                BufferingChanged?.Invoke(false);
                PlayingChanged?.Invoke(false);
                PlaybackFailed?.Invoke($"Audio decode failed: {ex.Message}");
            }
        }
        finally
        {
            if (!enqueuedEos || ct.IsCancellationRequested || gen != _loadGeneration || _disposed)
            {
                ringQueue?.SignalAbort();
                if (writerStarted && writerThread is not null)
                {
                    try { writerThread.Join(800); } catch { }
                }
            }
            CleanupCodecAndExtractor(codec, extractor);
            ReleaseCtsOwner();
        }
    }

    private void RunAudioTrackWriter(PcmRingQueue ringQueue, int sampleRate, int gen, CancellationToken ct)
    {
        bool gateAcquired = false;
        AudioTrack? localTrack = null;

        try
        {
            try
            {
                global::Android.OS.Process.SetThreadPriority(global::Android.OS.ThreadPriority.Audio);
            }
            catch { }

            _audioOutGate.Wait(ct);
            gateAcquired = true;

            if (ct.IsCancellationRequested || gen != _loadGeneration || _disposed)
                return;

            localTrack = BuildAndConfigureAudioTrack(sampleRate);
            PostOnMain(RequestPlaybackAudioFocus);
            AcquireWakeLock();
            localTrack.Play();

            _isPrepared = true;
            _isPlaying = true;
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(true);

            long lastPosEmitTick = global::System.Environment.TickCount64;
            bool ended = false;
            long eosPtsUs = 0;
            long totalFramesWritten = 0;

            while (!ct.IsCancellationRequested && gen == _loadGeneration && !_disposed)
            {
                if (!_pauseGate.IsSet)
                {
                    _pauseGate.Wait(ct);
                    if (ct.IsCancellationRequested || gen != _loadGeneration || _disposed)
                        break;
                }

                if (!ringQueue.TryDequeue(out var chunk, ct))
                    break;

                try
                {
                    if (chunk.IsSeekReset)
                    {
                        lock (_pcmTrackLock)
                        {
                            if (ReferenceEquals(_audioTrack, localTrack))
                            {
                                localTrack.Pause();
                                localTrack.Flush();
                                if (_pauseGate.IsSet) localTrack.Play();
                            }
                        }
                        totalFramesWritten = 0;
                        _reverbDsp.ResetState();
                        PositionChanged?.Invoke(TimeSpan.FromTicks(Math.Max(0L, chunk.PtsUs) * 10));
                        lastPosEmitTick = global::System.Environment.TickCount64;
                        continue;
                    }

                    if (chunk.IsEos)
                    {
                        ended = true;
                        eosPtsUs = chunk.PtsUs;
                        break;
                    }

                    if (chunk.SampleRate != sampleRate && chunk.SampleRate >= 8000)
                    {
                        sampleRate = chunk.SampleRate;
                        totalFramesWritten = 0;
                        localTrack = BuildAndConfigureAudioTrack(sampleRate);
                        if (_pauseGate.IsSet) localTrack.Play();
                    }

                    if (chunk.Length >= 4)
                    {
                        _reverbDsp.SetVolume(100);
                        _reverbDsp.ProcessInterleavedS16(chunk.Data, chunk.Length);

                        int written = 0;
                        long zeroStallStart = 0;
                        while (written < chunk.Length && !ct.IsCancellationRequested && gen == _loadGeneration && !_disposed)
                        {
                            if (!_pauseGate.IsSet)
                            {
                                zeroStallStart = 0;
                                _pauseGate.Wait(ct);
                                continue;
                            }

                            int step = localTrack.Write(chunk.Data, written, chunk.Length - written, WriteMode.NonBlocking);
                            if (step > 0)
                            {
                                written += step;
                                totalFramesWritten += step / 4;
                                zeroStallStart = 0;
                            }
                            else if (step == 0)
                            {
                                var nowTick = global::System.Environment.TickCount64;
                                if (zeroStallStart == 0) zeroStallStart = nowTick;
                                else if (nowTick - zeroStallStart > 220)
                                {
                                    try
                                    {
                                        if (localTrack.PlayState != PlayState.Playing)
                                            localTrack.Play();
                                    }
                                    catch { }
                                }
                                if (nowTick - zeroStallStart > 3500)
                                    break;

                                if (ct.WaitHandle.WaitOne(8)) break;
                            }
                            else
                            {
                                break;
                            }
                        }
                    }

                    if (chunk.PtsUs >= 0)
                    {
                        var nowTick = global::System.Environment.TickCount64;
                        if (nowTick - lastPosEmitTick >= 220)
                        {
                            lastPosEmitTick = nowTick;
                            var displayUs = Math.Max(0L, chunk.PtsUs - 80_000L);
                            PositionChanged?.Invoke(TimeSpan.FromTicks(displayUs * 10));
                        }
                    }
                }
                finally
                {
                    if (chunk.Data.Length > 0)
                        ringQueue.ReturnBuffer(chunk.Data);
                }
            }

            if (ended && !ct.IsCancellationRequested && gen == _loadGeneration && !_disposed)
            {
                if (_effects.SpatialEnabled || (_effects.ReverbPreset != ReverbPreset.Off && _effects.ReverbWetMix > 0.01))
                {
                    var tailBytes = new byte[4096];
                    for (int i = 0; i < 12; i++)
                    {
                        if (ct.IsCancellationRequested || gen != _loadGeneration || _disposed) break;
                        Array.Clear(tailBytes);
                        _reverbDsp.SetVolume(100);
                        _reverbDsp.ProcessInterleavedS16(tailBytes, tailBytes.Length);
                        int w = localTrack.Write(tailBytes, 0, tailBytes.Length, WriteMode.Blocking);
                        if (w > 0) totalFramesWritten += w / 4;
                    }
                }

                // Wait smoothly for hardware AudioTrack buffer to drain before switching tracks
                long drainStart = global::System.Environment.TickCount64;
                while (!ct.IsCancellationRequested && gen == _loadGeneration && !_disposed &&
                       global::System.Environment.TickCount64 - drainStart < 650)
                {
                    try
                    {
                        if (localTrack.PlaybackHeadPosition >= totalFramesWritten)
                            break;
                    }
                    catch { break; }
                    if (ct.WaitHandle.WaitOne(20)) break;
                }

                if (!ct.IsCancellationRequested && gen == _loadGeneration && !_disposed)
                {
                    if (eosPtsUs > 0)
                        PositionChanged?.Invoke(TimeSpan.FromTicks(eosPtsUs * 10));
                    _isPlaying = false;
                    ReleaseWakeLock();
                    PlayingChanged?.Invoke(false);
                    MediaEnded?.Invoke();
                }
            }
        }
        catch (System.OperationCanceledException)
        {
            // Expected on track switch
        }
        catch (Exception ex)
        {
            global::System.Diagnostics.Debug.WriteLine($"[SoundWeaver Writer] Error: {ex.Message}");
        }
        finally
        {
            // Owning writer thread cleans up AudioTrack & Equalizer exclusively
            lock (_pcmTrackLock)
            {
                if (ReferenceEquals(_audioTrack, localTrack))
                {
                    ReleasePcmAudioTrackLocked();
                }
                else if (localTrack is not null)
                {
                    SafeDisposeAudioTrack(localTrack);
                }
            }

            ReleaseEqualizerOnly();

            if (gen == _loadGeneration)
                ReleaseWakeLock();

            if (gateAcquired)
            {
                try { _audioOutGate.Release(); } catch { }
            }
        }
    }

    private void ConfigureExtractorDataSource(MediaExtractor extractor, string uri)
    {
        if (uri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            extractor.SetDataSource(_context, global::Android.Net.Uri.Parse(uri)!, null);
        }
        else if (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var headers = new Dictionary<string, string>
            {
                ["User-Agent"] = BrowserUserAgent,
                ["Referer"] = "https://www.youtube.com/"
            };
            extractor.SetDataSource(uri, headers);
        }
        else
        {
            var localPath = uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                ? (System.Uri.TryCreate(uri, UriKind.Absolute, out var parsed) ? parsed.LocalPath : uri["file://".Length..])
                : uri;
            extractor.SetDataSource(localPath);
        }
    }

    private AudioTrack BuildAndConfigureAudioTrack(int sampleRate)
    {
        var minBuf = AudioTrack.GetMinBufferSize(sampleRate, ChannelOut.Stereo, Encoding.Pcm16bit);
        var halfSecondBytes = sampleRate * 2;
        var bufSize = Math.Max(minBuf * 6, Math.Max(halfSecondBytes, 32768));

        var audioFmt = new AudioFormat.Builder()!
            .SetEncoding(Encoding.Pcm16bit)!
            .SetSampleRate(sampleRate)!
            .SetChannelMask(ChannelOut.Stereo)!
            .Build()!;

        var newTrack = new AudioTrack.Builder()!
            .SetAudioAttributes(_musicAttributes)!
            .SetAudioFormat(audioFmt)!
            .SetBufferSizeInBytes(bufSize)!
            .SetTransferMode(AudioTrackMode.Stream)!
            .Build()!;

        newTrack.SetVolume(_volumePercent / 100f);

        lock (_pcmTrackLock)
        {
            ReleasePcmAudioTrackLocked();
            _audioTrack = newTrack;
            _lastAppliedEqState = null;
            _lastAppliedSpeedState = default;
        }

        ApplyEqualizerToSession(newTrack.AudioSessionId);
        ApplySpeedToAudioTrack(newTrack);
        return newTrack;
    }

    private static int NormalizeToStereoS16(byte[] raw, int byteCount, int channelCount, byte[] stereo)
    {
        if (channelCount == 2)
        {
            var aligned = Math.Min(byteCount & ~3, stereo.Length & ~3);
            global::System.Buffer.BlockCopy(raw, 0, stereo, 0, aligned);
            return aligned;
        }

        if (channelCount == 1)
        {
            var alignedMono = Math.Min(byteCount & ~1, (stereo.Length / 2) & ~1);
            var outBytes = alignedMono * 2;
            for (int i = 0, o = 0; i + 1 < alignedMono; i += 2, o += 4)
            {
                byte lo = raw[i];
                byte hi = raw[i + 1];
                stereo[o] = lo;
                stereo[o + 1] = hi;
                stereo[o + 2] = lo;
                stereo[o + 3] = hi;
            }
            return outBytes;
        }

        int frameBytes = channelCount * 2;
        int frames = Math.Min(byteCount / frameBytes, stereo.Length / 4);
        int targetBytes = frames * 4;
        for (int f = 0; f < frames; f++)
        {
            int src = f * frameBytes;
            int dst = f * 4;
            stereo[dst] = raw[src];
            stereo[dst + 1] = raw[src + 1];
            stereo[dst + 2] = raw[src + 2];
            stereo[dst + 3] = raw[src + 3];
        }
        return targetBytes;
    }

    private static void CleanupCodecAndExtractor(MediaCodec? codec, MediaExtractor? extractor)
    {
        if (codec is not null)
        {
            try { codec.Stop(); } catch { }
            try { codec.Release(); } catch { }
            try { codec.Dispose(); } catch { }
        }
        if (extractor is not null)
        {
            try { extractor.Release(); } catch { }
            try { extractor.Dispose(); } catch { }
        }
    }

    private void ReleasePcmAudioTrackLocked()
    {
        var old = _audioTrack;
        _audioTrack = null;
        if (old is not null)
            SafeDisposeAudioTrack(old);
    }

    private static void SafeDisposeAudioTrack(AudioTrack track)
    {
        try { track.Pause(); } catch { }
        try { track.Flush(); } catch { }
        try { track.Stop(); } catch { }
        try { track.Release(); } catch { }
        try { track.Dispose(); } catch { }
    }

    private void ApplySpeedToAudioTrack(AudioTrack track)
    {
        try
        {
            var sessionId = track.AudioSessionId;
            var speedVal = Math.Clamp(_effects.PlaybackSpeed, 0.5, 2.0);
            var key = (sessionId, Math.Round(speedVal, 3), _effects.KeepPitchSynced);
            if (_lastAppliedSpeedState == key)
                return;

            var speed = (float)speedVal;
            var pitch = _effects.KeepPitchSynced ? 1.0f : Math.Clamp(speed, 0.5f, 1.6f);
            var p = track.PlaybackParams ?? new PlaybackParams();
            p.SetSpeed(speed);
            p.SetPitch(pitch);
            track.PlaybackParams = p;
            _lastAppliedSpeedState = key;
        }
        catch { }
    }

    // -------------------------------------------------------------------------
    // MediaPlayer Fallback (for streams MediaExtractor cannot parse directly)
    // -------------------------------------------------------------------------

    private void StartMediaPlayerFallback(string uri, int gen)
    {
        PostOnMain(() =>
        {
            if (_disposed || gen != _loadGeneration) return;

            try
            {
                _pcmActive = false;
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
                ApplyAudioEffectsToPlayer(mp, applySpeed: false);
                mp.PrepareAsync();
            }
            catch (Exception ex)
            {
                _positionTimer.Stop();
                BufferingChanged?.Invoke(false);
                PlayingChanged?.Invoke(false);
                PlaybackFailed?.Invoke($"Unable to open audio stream: {ex.Message}");
            }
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
            ApplyAudioEffectsToPlayer(mp, applySpeed: true);
            mp.Start();
            _isPlaying = true;
            _positionTimer.Start();
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(true);
            BufferedFractionChanged?.Invoke(1.0);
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
        if (_disposed || _pcmActive || !_isPlaying || !_isPrepared) return;
        PostOnMain(() =>
        {
            if (_disposed || _pcmActive || !_isPlaying || !_isPrepared || _player is null) return;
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

    private void ApplyEqualizerToSession(int sessionId)
    {
        lock (_eqLock)
        {
            try
            {
                if (sessionId <= 0) return;

                var eqState = (
                    sessionId,
                    _effects.EqualizerEnabled,
                    _effects.EqualizerPresetName,
                    Math.Round(_effects.Band60HzDb, 2),
                    Math.Round(_effects.Band230HzDb, 2),
                    Math.Round(_effects.Band910HzDb, 2),
                    Math.Round(_effects.Band3600HzDb, 2),
                    Math.Round(_effects.Band14000HzDb, 2),
                    Math.Round(_effects.BassBoostDb, 2));

                if (_lastAppliedEqState == eqState && _equalizer is not null && _attachedAudioSessionId == sessionId)
                    return;

                if (_equalizer is null || _attachedAudioSessionId != sessionId)
                {
                    try { _equalizer?.Release(); _equalizer?.Dispose(); } catch { }
                    _equalizer = new global::Android.Media.Audiofx.Equalizer(0, sessionId);
                    _attachedAudioSessionId = sessionId;
                }

                var eqActive = _effects.EqualizerEnabled || _effects.BassBoostDb > 0.05;
                _equalizer.SetEnabled(eqActive);
                if (eqActive)
                {
                    var bands = _equalizer.NumberOfBands;
                    var range = _equalizer.GetBandLevelRange();
                    short minMb = range is { Length: >= 2 } ? range[0] : (short)-1500;
                    short maxMb = range is { Length: >= 2 } ? range[1] : (short)1500;
                    for (short b = 0; b < bands; b++)
                    {
                        var centerHz = Math.Max(20.0, _equalizer.GetCenterFreq(b) / 1000.0);
                        var gainDb = _effects.EvaluateGainDbAtFrequencyHz(centerHz);
                        var mb = (short)Math.Clamp((int)Math.Round(gainDb * 100.0), minMb, maxMb);
                        _equalizer.SetBandLevel(b, mb);
                    }
                }
                _lastAppliedEqState = eqState;
            }
            catch { }
        }
    }

    private void ReleaseEqualizerOnly()
    {
        lock (_eqLock)
        {
            try { _equalizer?.SetEnabled(false); _equalizer?.Release(); _equalizer?.Dispose(); } catch { }
            _equalizer = null;
            _attachedAudioSessionId = -1;
            _lastAppliedEqState = null;
        }
    }

    private void ApplyAudioEffectsToPlayer(global::Android.Media.MediaPlayer mp, bool applySpeed)
    {
        var sessionId = 0;
        try { sessionId = mp.AudioSessionId; } catch { }

        ApplyEqualizerToSession(sessionId);
        ApplyReverbToPlayer(mp, sessionId);

        if (applySpeed)
        {
            ApplySpeedOnly(mp);
        }
    }

    private void ApplyReverbToPlayer(global::Android.Media.MediaPlayer mp, int sessionId)
    {
        var reverbActive = _effects.ReverbPreset != ReverbPreset.Off && _effects.ReverbWetMix > 0.01;
        var wet = Math.Clamp(_effects.ReverbWetMix, 0.0, 1.0);
        var room = Math.Clamp(_effects.ReverbRoomSize, 0.1, 1.0);
        var damp = Math.Clamp(_effects.ReverbDamping, 0.0, 1.0);

        if (!_envReverbUnsupported && TryApplyEnvironmentalReverb(mp, sessionId, reverbActive, wet, room, damp))
            return;

        if (!_presetReverbUnsupported)
            TryApplyPresetReverb(mp, sessionId, reverbActive, wet, room);
    }

    private bool TryApplyEnvironmentalReverb(
        global::Android.Media.MediaPlayer mp,
        int sessionId,
        bool reverbActive,
        double wet,
        double room,
        double damp)
    {
        try
        {
            if (_reverb is null)
            {
                try
                {
                    _reverb = new EnvironmentalReverb(0, 0);
                    _reverbIsInsertMode = false;
                }
                catch
                {
                    if (sessionId > 0)
                    {
                        _reverb = new EnvironmentalReverb(0, sessionId);
                        _reverbIsInsertMode = true;
                    }
                    else
                    {
                        return false;
                    }
                }
            }

            if (reverbActive)
            {
                var decayMs = _effects.ReverbPreset switch
                {
                    ReverbPreset.Room => (int)Math.Round(650 + room * 950),
                    ReverbPreset.Plate => (int)Math.Round(1300 + room * 1700),
                    ReverbPreset.Cathedral => (int)Math.Round(3000 + room * 4500),
                    _ => (int)Math.Round(1700 + room * 2400)
                };

                _reverb.RoomLevel = (short)Math.Clamp((int)Math.Round(-500 + wet * 500), -9000, 0);
                _reverb.RoomHFLevel = (short)Math.Clamp((int)Math.Round(-damp * 2400), -5000, 0);
                _reverb.DecayTime = Math.Clamp(decayMs, 300, 10000);
                _reverb.DecayHFRatio = (short)Math.Clamp((int)Math.Round((1.0 - damp * 0.65) * 1000), 150, 1000);
                _reverb.ReflectionsLevel = (short)Math.Clamp((int)Math.Round(-600 + wet * 1200), -9000, 1000);
                _reverb.ReflectionsDelay = 24;
                _reverb.ReverbLevel = (short)Math.Clamp((int)Math.Round(-200 + wet * 1600), -9000, 1800);
                _reverb.ReverbDelay = (int)Math.Clamp((int)Math.Round(20 + room * 55), 0, 100);
                _reverb.Diffusion = (short)1000;
                _reverb.Density = (short)1000;
            }

            var status = _reverb.SetEnabled(reverbActive);
            if (reverbActive && status != AudioEffectStatus.Success)
            {
                ReleaseEnvReverbOnly();
                _envReverbUnsupported = true;
                return false;
            }

            if (!_reverbIsInsertMode)
            {
                try
                {
                    if (_attachedAuxEffectId != _reverb.Id)
                    {
                        mp.AttachAuxEffect(_reverb.Id);
                        _attachedAuxEffectId = _reverb.Id;
                    }
                    var sendLevel = reverbActive ? (float)Math.Clamp(0.35 + wet * 0.65, 0.0, 1.0) : 0f;
                    mp.SetAuxEffectSendLevel(sendLevel);
                }
                catch
                {
                    _attachedAuxEffectId = -1;
                }
            }
            return true;
        }
        catch
        {
            ReleaseEnvReverbOnly();
            _envReverbUnsupported = true;
            return false;
        }
    }

    private void TryApplyPresetReverb(
        global::Android.Media.MediaPlayer mp,
        int sessionId,
        bool reverbActive,
        double wet,
        double room)
    {
        try
        {
            if (_presetReverb is null)
            {
                try
                {
                    _presetReverb = new PresetReverb(0, 0);
                    _reverbIsInsertMode = false;
                }
                catch
                {
                    if (sessionId > 0)
                    {
                        _presetReverb = new PresetReverb(0, sessionId);
                        _reverbIsInsertMode = true;
                    }
                    else
                    {
                        _presetReverbUnsupported = true;
                        return;
                    }
                }
            }

            if (reverbActive)
            {
                _presetReverb.Preset = _effects.ReverbPreset switch
                {
                    ReverbPreset.Room => room >= 0.65
                        ? PresetReverb.PresetLargeroom
                        : (room >= 0.40 ? PresetReverb.PresetMediumroom : PresetReverb.PresetSmallroom),
                    ReverbPreset.Plate => PresetReverb.PresetPlate,
                    ReverbPreset.Hall => room >= 0.65 ? PresetReverb.PresetLargehall : PresetReverb.PresetMediumhall,
                    ReverbPreset.Cathedral => PresetReverb.PresetLargehall,
                    _ => PresetReverb.PresetNone
                };
            }
            else
            {
                _presetReverb.Preset = PresetReverb.PresetNone;
            }

            var status = _presetReverb.SetEnabled(reverbActive);
            if (reverbActive && status != AudioEffectStatus.Success)
            {
                ReleasePresetReverbOnly();
                _presetReverbUnsupported = true;
                return;
            }

            if (!_reverbIsInsertMode)
            {
                try
                {
                    if (_attachedAuxEffectId != _presetReverb.Id)
                    {
                        mp.AttachAuxEffect(_presetReverb.Id);
                        _attachedAuxEffectId = _presetReverb.Id;
                    }
                    var sendLevel = reverbActive ? (float)Math.Clamp(0.45 + wet * 0.55, 0.0, 1.0) : 0f;
                    mp.SetAuxEffectSendLevel(sendLevel);
                }
                catch
                {
                    _attachedAuxEffectId = -1;
                }
            }
        }
        catch
        {
            ReleasePresetReverbOnly();
            _presetReverbUnsupported = true;
        }
    }

    private void ReleaseEnvReverbOnly()
    {
        if (_reverb is null) return;
        try { _reverb.SetEnabled(false); _reverb.Release(); _reverb.Dispose(); } catch { }
        _reverb = null;
        _attachedAuxEffectId = -1;
    }

    private void ReleasePresetReverbOnly()
    {
        if (_presetReverb is null) return;
        try { _presetReverb.SetEnabled(false); _presetReverb.Release(); _presetReverb.Dispose(); } catch { }
        _presetReverb = null;
        _attachedAuxEffectId = -1;
    }

    private void ApplySpeedOnly(global::Android.Media.MediaPlayer mp)
    {
        try
        {
            var speed = (float)Math.Clamp(_effects.PlaybackSpeed, 0.5, 2.0);
            var pitch = _effects.KeepPitchSynced ? 1.0f : Math.Clamp(speed, 0.5f, 1.6f);
            var p = mp.PlaybackParams ?? new PlaybackParams();
            p.SetSpeed(speed);
            p.SetPitch(pitch);
            mp.PlaybackParams = p;
        }
        catch { }
    }

    private void SignalStopCurrentPlayback()
    {
        // Signal-only abort from caller thread: ZERO cross-thread Dispose() or AudioTrack native calls!
        var oldCts = Interlocked.Exchange(ref _pcmCts, null);
        if (oldCts is not null)
        {
            try { oldCts.Cancel(); } catch { }
        }
        _pauseGate.Set();
        ReleaseWakeLock();
        ReleasePlayerInternal();
    }

    private void ReleasePlayerInternal()
    {
        if (_player is null) return;
        ReleaseEqualizerOnly();
        _attachedAuxEffectId = -1;
        ReleaseEnvReverbOnly();
        ReleasePresetReverbOnly();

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

        _ = Task.Run(() =>
        {
            try { old.Stop(); } catch { }
            try { old.Reset(); } catch { }
            try { old.Release(); } catch { }
            try { old.Dispose(); } catch { }
        });
    }

    private void AcquireWakeLock()
    {
        try
        {
            if (_powerManager is null) return;
            if (_wakeLock is null)
            {
                _wakeLock = _powerManager.NewWakeLock(WakeLockFlags.Partial, "SoundWeaver:AudioPlayback");
                if (_wakeLock is not null) _wakeLock.SetReferenceCounted(false);
            }
            if (_wakeLock is not null && !_wakeLock.IsHeld)
                _wakeLock.Acquire();
        }
        catch { }
    }

    private void ReleaseWakeLock()
    {
        try
        {
            if (_wakeLock is not null && _wakeLock.IsHeld)
                _wakeLock.Release();
        }
        catch { }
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
                {
                    var duck = (_volumePercent / 100f) * 0.3f;
                    if (_pcmActive)
                    {
                        lock (_pcmTrackLock)
                        {
                            try { _audioTrack?.SetVolume(duck); } catch { }
                        }
                    }
                    else if (_player is not null)
                    {
                        try { _player.SetVolume(duck, duck); } catch { }
                    }
                    break;
                }
                case AudioFocus.Gain:
                {
                    var restore = _volumePercent / 100f;
                    if (_pcmActive)
                    {
                        lock (_pcmTrackLock)
                        {
                            try { _audioTrack?.SetVolume(restore); } catch { }
                        }
                    }
                    else if (_player is not null)
                    {
                        try { _player.SetVolume(restore, restore); } catch { }
                    }
                    if (_pausedByTransientFocusLoss)
                    {
                        _pausedByTransientFocusLoss = false;
                        Play();
                    }
                    break;
                }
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
            SignalStopCurrentPlayback();
            if (_audioOutGate.Wait(800))
            {
                try { _pauseGate.Dispose(); } catch { }
            }
        }
        base.Dispose(disposing);
    }
}
#endif
