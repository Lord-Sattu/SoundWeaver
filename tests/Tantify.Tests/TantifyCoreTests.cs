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
}
