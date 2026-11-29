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
            var prefs = new UserPreferences { AmoledBlack = true, AccentColorHex = "#14F1D9" };
            await db.SavePreferencesAsync(prefs);
            var loadedPrefs = await db.LoadPreferencesAsync();
            Assert.True(loadedPrefs.AmoledBlack);
            Assert.Equal("#14F1D9", loadedPrefs.AccentColorHex);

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
}
