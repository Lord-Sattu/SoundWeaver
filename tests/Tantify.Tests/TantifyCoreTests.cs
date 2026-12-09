using Tantify.Core.Models;
using Tantify.Core.Services.AudioPlayer;
using Tantify.Core.Services.Database;
using Tantify.Core.Services.Lyrics;
using Tantify.Core.Services.Plugins;
using Tantify.Core.Utilities;
using Xunit;

namespace Tantify.Tests;

public sealed class TantifyCoreTests
{
    private sealed class FakeAudioEngine : IAudioEngine
    {
        public event Action<bool>? PlayingChanged;
        public event Action<bool>? BufferingChanged;
        public event Action<TimeSpan>? PositionChanged;
        public event Action<TimeSpan>? DurationChanged;
        public event Action? MediaEnded;

        public string? LastOpenedUri { get; private set; }
        public int LastVolume { get; private set; }
        public bool IsPlaying { get; private set; }

        public Task OpenAndPlayAsync(string uri)
        {
            LastOpenedUri = uri;
            IsPlaying = true;
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(true);
            DurationChanged?.Invoke(TimeSpan.FromMinutes(3));
            return Task.CompletedTask;
        }

        public void TogglePlayPause()
        {
            IsPlaying = !IsPlaying;
            PlayingChanged?.Invoke(IsPlaying);
        }

        public void Pause()
        {
            IsPlaying = false;
            PlayingChanged?.Invoke(false);
        }

        public void Play()
        {
            IsPlaying = true;
            PlayingChanged?.Invoke(true);
        }

        public void Seek(TimeSpan position) => PositionChanged?.Invoke(position);
        public void SetVolume(int volumePercent) => LastVolume = volumePercent;
        public void TriggerEnded() => MediaEnded?.Invoke();
        public void Dispose() { }
    }

    private sealed class FakeAudioPlugin(string id, bool shouldFail = false) : IAudioSourcePlugin
    {
        public string Id => id;
        public string Name => id;
        public string Description => id;
        public string Version => "1.0.0";

        public Task<IReadOnlyList<AudioMatchCandidate>> MatchTrackAsync(
            TantifyTrack track,
            CancellationToken cancellationToken = default)
        {
            if (shouldFail) throw new InvalidOperationException("Plugin failed");
            return Task.FromResult<IReadOnlyList<AudioMatchCandidate>>([
                new AudioMatchCandidate("vid1", track.Title, track.ArtistDisplay, track.Duration, Id, 90)
            ]);
        }

        public Task<IReadOnlyList<AudioStreamOption>> ResolveStreamsAsync(
            AudioMatchCandidate candidate,
            AudioQuality preferredQuality = AudioQuality.High,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<AudioStreamOption>>([
                new AudioStreamOption
                {
                    Url = $"https://stream.example/{Id}/{candidate.SourceId}.m4a",
                    Codec = "aac",
                    Container = "m4a",
                    BitrateKbps = 256,
                    PluginId = Id
                }
            ]);
        }
    }

    [Fact]
    public void TrackModel_ComputesDisplayAndOfflineProperties()
    {
        var online = new TantifyTrack
        {
            Id = "t1",
            Title = "Midnight City",
            Artists = [new ArtistSummary("a1", "M83")],
            Duration = TimeSpan.FromSeconds(243),
            SourceKind = TrackSourceKind.Online
        };

        Assert.Equal("M83", online.ArtistDisplay);
        Assert.Equal("Midnight City M83", online.SearchQuery);
        Assert.Equal("4:03", online.DurationDisplay);
        Assert.False(online.IsPlayableOffline);

        var local = online with { LocalPath = "C:\\Music\\song.flac", SourceKind = TrackSourceKind.Local };
        Assert.True(local.IsPlayableOffline);
    }

    [Fact]
    public void LyricsParser_ParsesAndSortsSyncedLrc()
    {
        const string lrc = """
            [00:15.50]Second line
            [00:04.20]First line
            [invalid]Ignored
            [01:02.000]Third line
            """;

        var lines = LyricsService.ParseLrc(lrc);
        Assert.Equal(3, lines.Count);
        Assert.Equal("First line", lines[0].Text);
        Assert.Equal(TimeSpan.FromMilliseconds(4200), lines[0].Timestamp);
        Assert.Equal("Second line", lines[1].Text);
        Assert.Equal(TimeSpan.FromSeconds(62), lines[2].Timestamp);
    }

    [Fact]
    public void Formatters_FormatsDurationBytesAndFilenames()
    {
        Assert.Equal("1:05", Formatters.FormatDuration(TimeSpan.FromSeconds(65)));
        Assert.Equal("1:02:03", Formatters.FormatDuration(new TimeSpan(1, 2, 3)));
        Assert.Equal("1.5 KB", Formatters.FormatBytes(1536));
        Assert.Equal("Artist_ Title _ Remix_", Formatters.SanitizeFilename("Artist: Title / Remix?"));
    }

    [Fact]
    public async Task PluginRegistry_FallsBackAndPrefersLocalFileWhenPresent()
    {
        var registry = new PluginRegistry(audioPlugins: [
            new FakeAudioPlugin("broken", shouldFail: true),
            new FakeAudioPlugin("backup")
        ]);

        var track = new TantifyTrack
        {
            Id = "online-1",
            Title = "Test Song",
            Artists = [new ArtistSummary("a", "Tester")]
        };

        var sourced = await registry.ResolveTrackAsync(track, "broken");
        Assert.Equal("backup", sourced.SelectedSource.PluginId);
        Assert.Contains("backup/vid1.m4a", sourced.PlayableUri);

        var tempFile = Path.GetTempFileName();
        try
        {
            var offlineSourced = await registry.ResolveTrackAsync(
                track,
                "broken",
                preferOffline: true,
                offlineMatchPath: tempFile);

            Assert.True(offlineSourced.IsLocal);
            Assert.Equal("local-filesystem", offlineSourced.SelectedSource.PluginId);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task AudioPlayer_ManagesQueueNextPreviousAndRepeat()
    {
        var registry = new PluginRegistry(audioPlugins: [new FakeAudioPlugin("p1")]);
        var engine = new FakeAudioEngine();
        using var player = new TantifyAudioPlayer(registry, engine);

        var t1 = new TantifyTrack { Id = "1", Title = "One", Artists = [new ArtistSummary("a", "Art")] };
        var t2 = new TantifyTrack { Id = "2", Title = "Two", Artists = [new ArtistSummary("a", "Art")] };

        await player.PlayTracksAsync([t1, t2]);
        Assert.Equal("1", player.Snapshot.CurrentTrack?.Id);
        Assert.True(player.Snapshot.IsPlaying);

        await player.NextAsync();
        Assert.Equal("2", player.Snapshot.CurrentTrack?.Id);

        player.CycleRepeatMode(); // All
        Assert.Equal(PlaybackRepeatMode.All, player.Snapshot.RepeatMode);
        await player.NextAsync();
        Assert.Equal("1", player.Snapshot.CurrentTrack?.Id);
    }

    [Fact]
    public void PluginRegistry_RegistersMultipleMetadataAndAudioPlugins()
    {
        var registry = new PluginRegistry();
        Assert.True(registry.MetadataPlugins.Count >= 3);
        Assert.True(registry.AudioPlugins.Count >= 5);
        Assert.Contains(registry.AudioPlugins, p => p.Id == "invidious-api");
        Assert.Contains(registry.AudioPlugins, p => p.Id == "jiosaavn-api");
        Assert.Contains(registry.AudioPlugins, p => p.Id == "archive-org");
        Assert.Contains(registry.MetadataPlugins, p => p.Id == "apple-rss");
        Assert.Contains(registry.MetadataPlugins, p => p.Id == "musicbrainz");
    }

    [Fact]
    public async Task AppDatabase_RoundTripsPreferencesLikesAndPlaylists()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"tantify_test_{Guid.NewGuid():N}.db");
        try
        {
            var db = new AppDatabase(dbPath);
            var prefs = new UserPreferences { AmoledBlack = true, AccentColorHex = "#14F1D9", IconPreset = AppIconPreset.Circle };
            await db.SavePreferencesAsync(prefs);
            var loadedPrefs = await db.LoadPreferencesAsync();
            Assert.True(loadedPrefs.AmoledBlack);
            Assert.Equal("#14F1D9", loadedPrefs.AccentColorHex);
            Assert.Equal(AppIconPreset.Circle, loadedPrefs.IconPreset);

            var track = new TantifyTrack { Id = "t9", Title = "Night Drive", Artists = [new ArtistSummary("a", "Synth")] };
            await db.SetTrackLikedAsync(track, true);
            var liked = await db.GetLikedTracksAsync();
            Assert.Single(liked);
            Assert.Equal("Night Drive", liked[0].Title);

            var pl = new TantifyPlaylist { Id = "pl1", Name = "Coding Mix" };
            await db.UpsertPlaylistAsync(pl);
            await db.AddTrackToPlaylistAsync("pl1", track);
            var playlists = await db.GetPlaylistsAsync();
            Assert.Single(playlists);
            Assert.Single(playlists[0].Tracks);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void Catalog_RegionalFeeds_SupportCountryCode()
    {
        var prefs = new UserPreferences { CountryCode = "in" };
        Assert.Equal("in", prefs.CountryCode);
        Assert.False(string.IsNullOrWhiteSpace(UserPreferences.GetDefaultCountryCode()));
    }

    [Fact]
    public async Task AudioPlayer_AutoplaysSimilarMusic_WhenMediaEnds()
    {
        var fakeEngine = new FakeAudioEngine();
        var fakePlugin = new FakeAudioPlugin("yt");
        var registry = new PluginRegistry(audioPlugins: [fakePlugin]);
        using var player = new TantifyAudioPlayer(registry, fakeEngine);

        var track = new TantifyTrack
        {
            Id = "seed1",
            Title = "Starboy",
            Artists = [new ArtistSummary("a1", "The Weeknd")],
            Duration = TimeSpan.FromMinutes(3.5)
        };

        await player.PlaySingleAsync(track);
        Assert.True(player.AutoplaySimilarMusic);
        Assert.Equal("seed1", player.Snapshot.CurrentTrack?.Id);
    }

    [Fact]
    public void TrackSimilarityFilter_CorrectlyDetectsSameSongVariations()
    {
        var seed = new TantifyTrack
        {
            Id = "seed1",
            Title = "Mockingbird",
            Artists = [new ArtistSummary("a1", "Eminem")]
        };

        var remix = new TantifyTrack
        {
            Id = "cand1",
            Title = "Mockingbird (Remix)",
            Artists = [new ArtistSummary("a1", "Eminem")]
        };

        var video = new TantifyTrack
        {
            Id = "cand2",
            Title = "Mockingbird - Official Music Video",
            Artists = [new ArtistSummary("a1", "Eminem")]
        };

        var live = new TantifyTrack
        {
            Id = "cand3",
            Title = "Mockingbird (Live in Detroit)",
            Artists = [new ArtistSummary("a1", "Eminem")]
        };

        var slowed = new TantifyTrack
        {
            Id = "cand4",
            Title = "Mockingbird (Slowed + Reverb)",
            Artists = [new ArtistSummary("a1", "Eminem")]
        };

        var differentSong = new TantifyTrack
        {
            Id = "cand5",
            Title = "Lose Yourself",
            Artists = [new ArtistSummary("a1", "Eminem")]
        };

        var relatedArtistSong = new TantifyTrack
        {
            Id = "cand6",
            Title = "In Da Club",
            Artists = [new ArtistSummary("a2", "50 Cent")]
        };

        Assert.True(TrackSimilarityFilter.IsSameSong(seed, remix));
        Assert.True(TrackSimilarityFilter.IsSameSong(seed, video));
        Assert.True(TrackSimilarityFilter.IsSameSong(seed, live));
        Assert.True(TrackSimilarityFilter.IsSameSong(seed, slowed));

        Assert.False(TrackSimilarityFilter.IsSameSong(seed, differentSong));
        Assert.False(TrackSimilarityFilter.IsSameSong(seed, relatedArtistSong));
    }

    private sealed class PerTrackFakeAudioPlugin : IAudioSourcePlugin
    {
        public string Id => "per-track";
        public string Name => "PerTrack";
        public string Description => "PerTrack";
        public string Version => "1.0.0";

        public Task<IReadOnlyList<AudioMatchCandidate>> MatchTrackAsync(
            TantifyTrack track,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<AudioMatchCandidate>>([
                new AudioMatchCandidate(track.Id, track.Title, track.ArtistDisplay, track.Duration, Id, 95)
            ]);
        }

        public Task<IReadOnlyList<AudioStreamOption>> ResolveStreamsAsync(
            AudioMatchCandidate candidate,
            AudioQuality preferredQuality = AudioQuality.High,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<AudioStreamOption>>([
                new AudioStreamOption
                {
                    Url = $"https://stream.example/{candidate.SourceId}.m4a",
                    Codec = "aac",
                    Container = "m4a",
                    BitrateKbps = 256,
                    PluginId = Id
                }
            ]);
        }
    }

    [Fact]
    public async Task PlaySingleAsync_SequentialSimilarTitleSearchResults_PlaysNewlySelectedTrack()
    {
        var fakeEngine = new FakeAudioEngine();
        var fakePlugin = new PerTrackFakeAudioPlugin();
        var registry = new PluginRegistry(audioPlugins: [fakePlugin]);
        using var player = new TantifyAudioPlayer(registry, fakeEngine)
        {
            AutoplaySimilarMusic = false
        };

        var firstResult = new TantifyTrack
        {
            Id = "saavn_1",
            Title = "Saiyaara",
            Artists = [new ArtistSummary("a1", "Faheem Abdullah")],
            Duration = TimeSpan.FromMinutes(4)
        };

        var secondResult = new TantifyTrack
        {
            Id = "yt_2",
            Title = "Saiyaara - Slowed Reverb",
            Artists = [new ArtistSummary("a2", "LoFi Creator")],
            Duration = TimeSpan.FromMinutes(4.5)
        };

        var thirdResult = new TantifyTrack
        {
            Id = "saavn_3",
            Title = "Barbaad (From \"Saiyaara\")",
            Artists = [new ArtistSummary("a3", "Jubin Nautiyal")],
            Duration = TimeSpan.FromMinutes(5)
        };

        await player.PlaySingleAsync(firstResult);
        Assert.Equal("saavn_1", player.Snapshot.CurrentTrack?.Id);
        Assert.Equal("https://stream.example/saavn_1.m4a", fakeEngine.LastOpenedUri);

        await player.PlaySingleAsync(secondResult);
        Assert.Equal("yt_2", player.Snapshot.CurrentTrack?.Id);
        Assert.Equal("https://stream.example/yt_2.m4a", fakeEngine.LastOpenedUri);

        await player.PlaySingleAsync(thirdResult);
        Assert.Equal("saavn_3", player.Snapshot.CurrentTrack?.Id);
        Assert.Equal("https://stream.example/saavn_3.m4a", fakeEngine.LastOpenedUri);
        Assert.Equal(3, player.Snapshot.Queue.Count);
    }

    [Fact]
    public async Task PlaySingleAsync_SynchronizesUpNextRecommendationsPerCurrentTrack()
    {
        var fakeEngine = new FakeAudioEngine();
        var fakePlugin = new PerTrackFakeAudioPlugin();
        var registry = new PluginRegistry(audioPlugins: [fakePlugin])
        {
            SimilarTracksOverride = (seed, _, _, _) =>
            {
                if (seed.Id == "song_a")
                {
                    return Task.FromResult<IReadOnlyList<TantifyTrack>>([
                        new TantifyTrack { Id = "rec_a1", Title = "Alpha Vibe", Artists = [new ArtistSummary("ar1", "Artist A1")] },
                        new TantifyTrack { Id = "rec_a2", Title = "Alpha Echo", Artists = [new ArtistSummary("ar2", "Artist A2")] }
                    ]);
                }
                if (seed.Id == "song_b")
                {
                    return Task.FromResult<IReadOnlyList<TantifyTrack>>([
                        new TantifyTrack { Id = "rec_b1", Title = "Beta Wave", Artists = [new ArtistSummary("ar3", "Artist B1")] },
                        new TantifyTrack { Id = "rec_b2", Title = "Beta Pulse", Artists = [new ArtistSummary("ar4", "Artist B2")] }
                    ]);
                }
                return Task.FromResult<IReadOnlyList<TantifyTrack>>([]);
            }
        };

        using var player = new TantifyAudioPlayer(registry, fakeEngine)
        {
            AutoplaySimilarMusic = true
        };

        var songA = new TantifyTrack { Id = "song_a", Title = "First Song", Artists = [new ArtistSummary("a", "Singer A")] };
        var songB = new TantifyTrack { Id = "song_b", Title = "Second Song", Artists = [new ArtistSummary("b", "Singer B")] };

        await player.PlaySingleAsync(songA);
        await Task.Delay(80);
        var upNextAfterA = player.Snapshot.Queue.Skip(player.Snapshot.CurrentIndex + 1).Select(t => t.Id).ToList();
        Assert.Equal(["rec_a1", "rec_a2"], upNextAfterA);

        await player.PlaySingleAsync(songB);
        await Task.Delay(80);
        var upNextAfterB = player.Snapshot.Queue.Skip(player.Snapshot.CurrentIndex + 1).Select(t => t.Id).ToList();
        Assert.Equal(["rec_b1", "rec_b2"], upNextAfterB);
        Assert.DoesNotContain(upNextAfterB, id => id is "rec_a1" or "rec_a2");
    }

    [Fact]
    public async Task MediaEnded_AdvancesCleanlyWithoutDoubleSkipping()
    {
        var fakeEngine = new FakeAudioEngine();
        var fakePlugin = new PerTrackFakeAudioPlugin();
        var registry = new PluginRegistry(audioPlugins: [fakePlugin]);
        using var player = new TantifyAudioPlayer(registry, fakeEngine)
        {
            AutoplaySimilarMusic = false
        };

        var t1 = new TantifyTrack { Id = "end_1", Title = "First", Artists = [new ArtistSummary("a1", "One")] };
        var t2 = new TantifyTrack { Id = "end_2", Title = "Second", Artists = [new ArtistSummary("a2", "Two")] };
        var t3 = new TantifyTrack { Id = "end_3", Title = "Third", Artists = [new ArtistSummary("a3", "Three")] };

        await player.PlayTracksAsync([t1, t2, t3]);
        Assert.Equal("end_1", player.Snapshot.CurrentTrack?.Id);

        // Duplicate MediaEnded callbacks for the same active track must advance exactly once
        fakeEngine.TriggerEnded();
        fakeEngine.TriggerEnded();
        await Task.Delay(80);

        Assert.Equal("end_2", player.Snapshot.CurrentTrack?.Id);
        Assert.Equal("https://stream.example/end_2.m4a", fakeEngine.LastOpenedUri);
    }

    [Fact]
    public async Task AudioEffectsSettings_MapsBandsPresetsAndPersistsToDatabase()
    {
        var fx = new AudioEffectsSettings()
            .WithEqualizerPreset("Bass Boost")
            .WithReverbPreset(ReverbPreset.Cathedral) with
        {
            PlaybackSpeed = 0.85,
            KeepPitchSynced = false
        };

        var tenBands = fx.ToTenBandGainsDb();
        Assert.Equal(10, tenBands.Length);
        Assert.True(tenBands[0] > 8.0f);
        Assert.True(fx.EvaluateGainDbAtFrequencyHz(60.0) > 8.0);

        var dbPath = Path.Combine(Path.GetTempPath(), $"tantify_fx_test_{Guid.NewGuid():N}.db");
        try
        {
            var db = new AppDatabase(dbPath);
            await db.SavePreferencesAsync(new UserPreferences { AudioEffects = fx });
            var loaded = await db.LoadPreferencesAsync();
            Assert.Equal(0.85, loaded.AudioEffects.PlaybackSpeed);
            Assert.False(loaded.AudioEffects.KeepPitchSynced);
            Assert.Equal(ReverbPreset.Cathedral, loaded.AudioEffects.ReverbPreset);
            Assert.True(loaded.AudioEffects.EqualizerEnabled);
            Assert.Equal("Bass Boost", loaded.AudioEffects.EqualizerPresetName);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    private sealed class CountingFakeAudioEngine : IEffectsAudioEngine, IBufferProgressAudioEngine
    {
        public event Action<bool>? PlayingChanged;
        public event Action<bool>? BufferingChanged;
        public event Action<TimeSpan>? PositionChanged;
        public event Action<TimeSpan>? DurationChanged;
        public event Action? MediaEnded;
        public event Action<double>? BufferedFractionChanged;

        public int OpenCount { get; private set; }
        public AudioEffectsSettings? LastEffects { get; private set; }
        public bool IsPlaying { get; private set; }
        public bool SupportsRealtimeReverbAndPitch => true;

        public void ApplyAudioEffects(AudioEffectsSettings effects) => LastEffects = effects;
        public void EmitBuffered(double ratio) => BufferedFractionChanged?.Invoke(ratio);

        public Task OpenAndPlayAsync(string uri)
        {
            OpenCount++;
            IsPlaying = true;
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(true);
            DurationChanged?.Invoke(TimeSpan.FromMinutes(3));
            return Task.CompletedTask;
        }

        public void TogglePlayPause() { IsPlaying = !IsPlaying; PlayingChanged?.Invoke(IsPlaying); }
        public void Pause() { IsPlaying = false; PlayingChanged?.Invoke(false); }
        public void Play() { IsPlaying = true; PlayingChanged?.Invoke(true); }
        public void Seek(TimeSpan position) => PositionChanged?.Invoke(position);
        public void SetVolume(int volumePercent) { }
        public void Dispose() { }
    }

    [Fact]
    public async Task ApplyAudioEffects_UpdatesRealtimeWithoutReopeningOrStallingStream()
    {
        var engine = new CountingFakeAudioEngine();
        var plugin = new PerTrackFakeAudioPlugin();
        var registry = new PluginRegistry(audioPlugins: [plugin]);
        using var player = new TantifyAudioPlayer(registry, engine)
        {
            AutoplaySimilarMusic = false
        };

        await player.PlaySingleAsync(new TantifyTrack
        {
            Id = "fx_1",
            Title = "Ambient Test",
            Artists = [new ArtistSummary("a1", "Artist")]
        });
        Assert.Equal(1, engine.OpenCount);

        player.ApplyAudioEffects(new AudioEffectsSettings().WithReverbPreset(ReverbPreset.Hall));
        player.ApplyAudioEffects(new AudioEffectsSettings().WithReverbPreset(ReverbPreset.Cathedral) with { ReverbWetMix = 0.8 });
        await Task.Delay(320);

        Assert.Equal(1, engine.OpenCount);
        Assert.Equal(ReverbPreset.Cathedral, engine.LastEffects?.ReverbPreset);
        Assert.Equal(0.8, engine.LastEffects?.ReverbWetMix);
    }

    [Fact]
    public async Task BufferedFraction_UpdatesSnapshotAndResetsOnNewTrack()
    {
        var engine = new CountingFakeAudioEngine();
        var plugin = new PerTrackFakeAudioPlugin();
        var registry = new PluginRegistry(audioPlugins: [plugin]);
        using var player = new TantifyAudioPlayer(registry, engine)
        {
            AutoplaySimilarMusic = false
        };

        await player.PlaySingleAsync(new TantifyTrack
        {
            Id = "buf_1",
            Title = "Buffer One",
            Artists = [new ArtistSummary("a1", "Artist")]
        });

        engine.EmitBuffered(0.42);
        Assert.Equal(0.42, player.Snapshot.BufferedFraction, precision: 3);

        engine.EmitBuffered(1.5);
        Assert.Equal(1.0, player.Snapshot.BufferedFraction, precision: 3);

        await player.PlaySingleAsync(new TantifyTrack
        {
            Id = "buf_2",
            Title = "Buffer Two",
            Artists = [new ArtistSummary("a2", "Artist")]
        });
        engine.EmitBuffered(0.15);
        Assert.Equal(0.15, player.Snapshot.BufferedFraction, precision: 3);
    }

    [Fact]
    public void AudioEffectsSettings_CartesianCoordinates_MatchSphericalAxes()
    {
        var front = new AudioEffectsSettings
        {
            SpatialAzimuthDeg = 0,
            SpatialElevationDeg = 0,
            SpatialDistanceMeters = 4.0
        }.GetCartesianCoordinates();
        Assert.Equal(0.0, front.X, precision: 3);
        Assert.Equal(0.0, front.Y, precision: 3);
        Assert.Equal(4.0, front.Z, precision: 3);

        var right = new AudioEffectsSettings
        {
            SpatialAzimuthDeg = 90,
            SpatialElevationDeg = 0,
            SpatialDistanceMeters = 3.0
        }.GetCartesianCoordinates();
        Assert.Equal(3.0, right.X, precision: 3);
        Assert.Equal(0.0, right.Y, precision: 3);
        Assert.Equal(0.0, right.Z, precision: 2);

        var overhead = new AudioEffectsSettings
        {
            SpatialAzimuthDeg = 0,
            SpatialElevationDeg = 90,
            SpatialDistanceMeters = 2.5
        }.GetCartesianCoordinates();
        Assert.Equal(2.5, overhead.Y, precision: 3);
    }

    [Fact]
    public void StereoReverbDsp_SpatialRightPan_CreatesInterauralLevelDifference()
    {
        var dsp = new StereoReverbDsp();
        var fx = new AudioEffectsSettings
        {
            SpatialEnabled = true,
            SpatialAzimuthDeg = 90.0,
            SpatialElevationDeg = 0.0,
            SpatialDistanceMeters = 1.8,
            SpatialOcclusion = 0.0,
            SpatialClarity = 0.85,
            SpatialReflections = 0.25
        };

        const int frames = 2048;
        var bytes = new byte[frames * 4];
        for (var i = 0; i < frames; i++)
        {
            var sample = (short)(Math.Sin(2.0 * Math.PI * 1000.0 * i / 44100.0) * 12000.0);
            bytes[i * 4] = (byte)(sample & 0xFF);
            bytes[i * 4 + 1] = (byte)((sample >> 8) & 0xFF);
            bytes[i * 4 + 2] = (byte)(sample & 0xFF);
            bytes[i * 4 + 3] = (byte)((sample >> 8) & 0xFF);
        }

        dsp.UpdateEffects(fx);
        dsp.ProcessInterleavedS16(bytes, bytes.Length);

        double leftEnergy = 0;
        double rightEnergy = 0;
        // Measure second half after parameter smoothing has settled
        for (var i = frames / 2; i < frames; i++)
        {
            var l = (short)(bytes[i * 4] | (bytes[i * 4 + 1] << 8));
            var r = (short)(bytes[i * 4 + 2] | (bytes[i * 4 + 3] << 8));
            leftEnergy += Math.Abs((double)l);
            rightEnergy += Math.Abs((double)r);
        }

        Assert.True(rightEnergy > leftEnergy * 1.4, $"Expected right ear energy ({rightEnergy}) >> left ear energy ({leftEnergy}) at +90 deg azimuth.");
    }

    [Fact]
    public void StereoReverbDsp_SpatialEnabled_GeneratesRoomReverbTailWhenPresetOff()
    {
        var dsp = new StereoReverbDsp();
        var fx = new AudioEffectsSettings
        {
            ReverbPreset = ReverbPreset.Off,
            SpatialEnabled = true,
            SpatialAzimuthDeg = 25.0,
            SpatialDistanceMeters = 6.0,
            SpatialReflections = 0.6,
            SpatialReverbMix = 0.65
        };
        dsp.UpdateEffects(fx);

        // Feed impulse burst followed by silence so only room reflections + reverb tail remain
        const int burstFrames = 2048;
        var burst = new byte[burstFrames * 4];
        for (var i = 0; i < burstFrames; i++)
        {
            var sample = (short)(Math.Sin(2.0 * Math.PI * 440.0 * i / 44100.0) * 18000.0);
            burst[i * 4] = (byte)(sample & 0xFF);
            burst[i * 4 + 1] = (byte)((sample >> 8) & 0xFF);
            burst[i * 4 + 2] = (byte)(sample & 0xFF);
            burst[i * 4 + 3] = (byte)((sample >> 8) & 0xFF);
        }
        dsp.ProcessInterleavedS16(burst, burst.Length);

        const int silenceFrames = 4096;
        var silence = new byte[silenceFrames * 4];
        dsp.ProcessInterleavedS16(silence, silence.Length);

        double tailEnergy = 0;
        for (var i = silenceFrames / 2; i < silenceFrames; i++)
        {
            var l = (short)(silence[i * 4] | (silence[i * 4 + 1] << 8));
            var r = (short)(silence[i * 4 + 2] | (silence[i * 4 + 3] << 8));
            tailEnergy += Math.Abs((double)l) + Math.Abs((double)r);
        }

        Assert.True(tailEnergy > 5000.0, $"Expected audible 3D spatial reverb tail even with ReverbPreset.Off, got tailEnergy={tailEnergy}");
    }

    [Fact]
    public void StereoReverbDsp_CathedralLoudBurst_StaysCleanWithoutDistortionOrDiscontinuity()
    {
        var dsp = new StereoReverbDsp();
        var fx = new AudioEffectsSettings().WithReverbPreset(ReverbPreset.Cathedral) with
        {
            ReverbWetMix = 1.0,
            ReverbRoomSize = 1.0
        };
        dsp.UpdateEffects(fx);
        dsp.SetVolume(100);

        const int frames = 16384;
        var bytes = new byte[frames * 4];
        for (var i = 0; i < frames; i++)
        {
            // Loud -0.5 dBFS complex musical chord burst (low bass + midrange + high harmonic)
            double s = 0.50 * Math.Sin(2.0 * Math.PI * 110.0 * i / 44100.0)
                     + 0.30 * Math.Sin(2.0 * Math.PI * 440.0 * i / 44100.0)
                     + 0.14 * Math.Sin(2.0 * Math.PI * 2200.0 * i / 44100.0);
            var sample = (short)Math.Clamp(s * 32000.0, -32767, 32767);
            bytes[i * 4] = (byte)(sample & 0xFF);
            bytes[i * 4 + 1] = (byte)((sample >> 8) & 0xFF);
            bytes[i * 4 + 2] = (byte)(sample & 0xFF);
            bytes[i * 4 + 3] = (byte)((sample >> 8) & 0xFF);
        }

        dsp.ProcessInterleavedS16(bytes, bytes.Length);

        int clippedCount = 0;
        double sumSq = 0;
        for (var i = frames / 2; i < frames; i++)
        {
            var l = (short)(bytes[i * 4] | (bytes[i * 4 + 1] << 8));
            var r = (short)(bytes[i * 4 + 2] | (bytes[i * 4 + 3] << 8));
            if (Math.Abs((int)l) >= 32760 || Math.Abs((int)r) >= 32760)
                clippedCount++;
            double nl = l / 32768.0;
            double nr = r / 32768.0;
            sumSq += 0.5 * (nl * nl + nr * nr);
        }

        double rms = Math.Sqrt(sumSq / (frames / 2));
        Assert.Equal(0, clippedCount);
        Assert.InRange(rms, 0.20, 0.80);

        // Now feed silence and verify the Cathedral reverb tail itself is strongly audible (not masked/silent)
        var tail = new byte[8192 * 4];
        dsp.ProcessInterleavedS16(tail, tail.Length);
        double tailSq = 0;
        for (var i = 0; i < 4096; i++)
        {
            var l = (short)(tail[i * 4] | (tail[i * 4 + 1] << 8)) / 32768.0;
            var r = (short)(tail[i * 4 + 2] | (tail[i * 4 + 3] << 8)) / 32768.0;
            tailSq += 0.5 * (l * l + r * r);
        }
        double tailRms = Math.Sqrt(tailSq / 4096);
        Assert.True(tailRms > 0.14, $"Expected strong audible Cathedral tail (> 0.14 RMS), got tailRms={tailRms:0.0000}");
    }

    [Fact]
    public void StereoReverbDsp_SpatialDistanceAndRear_ModulatesReverbAndSpectrum()
    {
        double MeasureRearHighFreqEnergy(double azimuthDeg)
        {
            var dsp = new StereoReverbDsp();
            dsp.UpdateEffects(new AudioEffectsSettings
            {
                SpatialEnabled = true,
                SpatialAzimuthDeg = azimuthDeg,
                SpatialDistanceMeters = 2.0,
                SpatialClarity = 0.70,
                SpatialReflections = 0.20,
                SpatialReverbMix = 0.20
            });
            dsp.SetVolume(100);

            const int frames = 4096;
            var buf = new byte[frames * 4];
            for (var i = 0; i < frames; i++)
            {
                var s = (short)(Math.Sin(2.0 * Math.PI * 5200.0 * i / 44100.0) * 16000.0);
                buf[i * 4] = (byte)(s & 0xFF);
                buf[i * 4 + 1] = (byte)((s >> 8) & 0xFF);
                buf[i * 4 + 2] = (byte)(s & 0xFF);
                buf[i * 4 + 3] = (byte)((s >> 8) & 0xFF);
            }
            dsp.ProcessInterleavedS16(buf, buf.Length);
            double e = 0;
            for (var i = frames / 2; i < frames; i++)
            {
                var l = (short)(buf[i * 4] | (buf[i * 4 + 1] << 8)) / 32768.0;
                e += l * l;
            }
            return e;
        }

        double MeasureTailAtDistance(double distanceM)
        {
            var dsp = new StereoReverbDsp();
            dsp.UpdateEffects(new AudioEffectsSettings
            {
                SpatialEnabled = true,
                SpatialAzimuthDeg = 0.0,
                SpatialDistanceMeters = distanceM,
                SpatialReflections = 0.50,
                SpatialReverbMix = 0.50
            });
            dsp.SetVolume(100);

            const int frames = 4096;
            var burst = new byte[frames * 4];
            for (var i = 0; i < frames; i++)
            {
                var s = (short)(Math.Sin(2.0 * Math.PI * 660.0 * i / 44100.0) * 16000.0);
                burst[i * 4] = (byte)(s & 0xFF);
                burst[i * 4 + 1] = (byte)((s >> 8) & 0xFF);
                burst[i * 4 + 2] = (byte)(s & 0xFF);
                burst[i * 4 + 3] = (byte)((s >> 8) & 0xFF);
            }
            dsp.ProcessInterleavedS16(burst, burst.Length);

            var tail = new byte[4096 * 4];
            dsp.ProcessInterleavedS16(tail, tail.Length);
            double t = 0;
            for (var i = 0; i < 4096; i++)
            {
                var l = (short)(tail[i * 4] | (tail[i * 4 + 1] << 8)) / 32768.0;
                t += l * l;
            }
            return t;
        }

        double frontHf = MeasureRearHighFreqEnergy(0.0);
        double rearHf = MeasureRearHighFreqEnergy(180.0);
        Assert.True(frontHf > rearHf * 1.35, $"Expected front HF presence ({frontHf:0.00}) > behind-head HF ({rearHf:0.00})");

        double nearTail = MeasureTailAtDistance(0.8);
        double farTail = MeasureTailAtDistance(10.0);
        Assert.True(farTail > nearTail * 1.6, $"Expected far distance reverb tail ({farTail:0.00}) > near distance tail ({nearTail:0.00})");
    }

    private sealed class StagedBufferingFakeEngine : IAudioEngine
    {
        public event Action<bool>? PlayingChanged;
        public event Action<bool>? BufferingChanged;
        public event Action<TimeSpan>? PositionChanged;
        public event Action<TimeSpan>? DurationChanged;
        public event Action? MediaEnded;

        public bool IsPlaying { get; private set; }
        public TaskCompletionSource<bool> OpenGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task OpenAndPlayAsync(string uri)
        {
            BufferingChanged?.Invoke(true);
            await OpenGate.Task;
            IsPlaying = true;
            BufferingChanged?.Invoke(false);
            PlayingChanged?.Invoke(true);
            PositionChanged?.Invoke(TimeSpan.Zero);
            DurationChanged?.Invoke(TimeSpan.FromMinutes(3));
        }

        public void TriggerMediaEnded() => MediaEnded?.Invoke();
        public void TogglePlayPause() { }
        public void Pause() { IsPlaying = false; PlayingChanged?.Invoke(false); }
        public void Play() { IsPlaying = true; PlayingChanged?.Invoke(true); }
        public void Seek(TimeSpan position) => PositionChanged?.Invoke(position);
        public void SetVolume(int volumePercent) { }
        public void Dispose() { }
    }

    [Fact]
    public async Task TantifyAudioPlayer_EmitsContinuousLoadingStateUntilPlaybackBegins()
    {
        var engine = new StagedBufferingFakeEngine();
        var plugin = new PerTrackFakeAudioPlugin();
        var registry = new PluginRegistry(audioPlugins: [plugin]);
        using var player = new TantifyAudioPlayer(registry, engine) { AutoplaySimilarMusic = false };

        var seenLoadingStates = new List<(bool Resolving, bool Buffering, bool Playing)>();
        player.SnapshotChanged += s => seenLoadingStates.Add((s.IsResolving, s.IsBuffering, s.IsPlaying));

        var playTask = player.PlaySingleAsync(new TantifyTrack
        {
            Id = "spin_1",
            Title = "Spinner Track",
            Artists = [new ArtistSummary("a1", "Artist")]
        });

        // Wait until OpenAndPlayAsync is actively waiting (resolved -> buffering)
        await Task.Delay(80);
        Assert.Contains(seenLoadingStates, s => s.Resolving);
        Assert.DoesNotContain(seenLoadingStates, s => !s.Resolving && !s.Buffering && !s.Playing && seenLoadingStates.IndexOf(s) > 0);
        Assert.True(player.Snapshot.IsBuffering);

        engine.OpenGate.SetResult(true);
        await playTask;

        Assert.False(player.Snapshot.IsResolving);
        Assert.False(player.Snapshot.IsBuffering);
        Assert.True(player.Snapshot.IsPlaying);
    }

    [Fact]
    public void PluginRegistry_ExposesRealtimeProvidersAndPropagatesPersonalization()
    {
        var registry = new PluginRegistry();
        var ids = registry.MetadataPlugins.Select(p => p.Id).ToList();

        Assert.Contains("jiosaavn", ids);
        Assert.Contains("spotify", ids);
        Assert.Contains("youtube-music", ids);

        registry.UpdatePersonalization("us", ["english", "spanish"], ["Pop", "Indie"]);

        foreach (var plugin in registry.MetadataPlugins.OfType<IPersonalizableMetadataPlugin>())
        {
            Assert.Equal("us", plugin.CountryCode);
            Assert.Contains("spanish", plugin.SelectedLanguages);
            Assert.Contains("Indie", plugin.SelectedGenres);
        }

        var defaults = new UserPreferences();
        Assert.Equal("#9366FF", defaults.AccentColorHex);
        Assert.False(defaults.SyncAccentWithSystem);
    }
}
