using System.Collections.Concurrent;
using Tantify.Core.Models;
using Tantify.Core.Services.AudioPlayer;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Central Spotube-style plugin registry coordinating catalog metadata providers,
/// audio source plugins, stream caching, fallback chains, and offline-first local playback.
/// </summary>
public sealed class PluginRegistry
{
    private readonly List<IMetadataPlugin> _metadataPlugins;
    private readonly List<IAudioSourcePlugin> _audioPlugins;
    private readonly ConcurrentDictionary<string, SourcedTrack> _streamCache = new();

    public PluginRegistry(
        IMetadataPlugin? defaultMetadata = null,
        IEnumerable<IAudioSourcePlugin>? audioPlugins = null)
    {
        _metadataPlugins =
        [
            defaultMetadata ?? new JioSaavnMetadataPlugin(),
            new SpotifyChartsMetadataPlugin(),
            new YouTubeMusicMetadataPlugin(),
            new ItunesDeezerMetadataPlugin(),
            new AppleRssMetadataPlugin(),
            new MusicBrainzMetadataPlugin()
        ];
        _audioPlugins = audioPlugins?.ToList() ??
        [
            new YouTubeAudioPlugin(),
            new PipedAudioPlugin(),
            new InvidiousAudioPlugin(),
            new JioSaavnAudioPlugin(),
            new ArchiveOrgAudioPlugin()
        ];
    }

    public IReadOnlyList<IMetadataPlugin> MetadataPlugins => _metadataPlugins;
    public IReadOnlyList<IAudioSourcePlugin> AudioPlugins => _audioPlugins;
    public Func<TantifyTrack, string, int, CancellationToken, Task<IReadOnlyList<TantifyTrack>>>? SimilarTracksOverride { get; set; }

    public IMetadataPlugin GetMetadataPlugin(string id)
        => _metadataPlugins.FirstOrDefault(p => p.Id == id) ?? _metadataPlugins[0];

    public IAudioSourcePlugin GetAudioPlugin(string id)
        => _audioPlugins.FirstOrDefault(p => p.Id == id) ?? _audioPlugins[0];

    public async Task<IReadOnlyList<TantifyTrack>> MultiSourceSearchAsync(
        string query,
        string activeMetadataId,
        int limit = 25,
        CancellationToken cancellationToken = default)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed)) return [];

        var results = new List<TantifyTrack>();

        // 1. JioSaavn search (top Bollywood, Indian, and regional music)
        try
        {
            var saavnPlugin = _metadataPlugins.OfType<JioSaavnMetadataPlugin>().FirstOrDefault() ?? new JioSaavnMetadataPlugin();
            var saavnRes = await saavnPlugin.SearchAsync(trimmed, 15, cancellationToken);
            results.AddRange(saavnRes.Tracks);
        }
        catch { }

        // 2. YouTube direct video search (top global music & videos)
        try
        {
            var ytPlugin = _audioPlugins.OfType<YouTubeAudioPlugin>().FirstOrDefault();
            if (ytPlugin is not null)
            {
                var ytTracks = await ytPlugin.SearchTracksAsync(trimmed, 10, cancellationToken);
                results.AddRange(ytTracks);
            }
        }
        catch { }

        // 3. Active catalog plugin (if different from JioSaavn)
        try
        {
            var activePlugin = GetMetadataPlugin(activeMetadataId);
            if (activePlugin is not JioSaavnMetadataPlugin)
            {
                var catRes = await activePlugin.SearchAsync(trimmed, 10, cancellationToken);
                results.AddRange(catRes.Tracks);
            }
        }
        catch { }

        // Deduplicate while preserving order
        return results
            .DistinctBy(t => $"{t.Title.ToLowerInvariant()}|{t.ArtistDisplay.ToLowerInvariant()}")
            .Take(limit)
            .ToList();
    }

    /// <summary>
    /// Searches ONLY curated music catalog providers (JioSaavn, Deezer/iTunes, Spotify fallback)
    /// without including generic YouTube video/Shorts results. Used for music recommendations.
    /// </summary>
    public async Task<IReadOnlyList<TantifyTrack>> SearchMusicCatalogsAsync(
        string query,
        string activeMetadataId,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed)) return [];

        var results = new List<TantifyTrack>();

        try
        {
            var activePlugin = GetMetadataPlugin(activeMetadataId);
            if (activePlugin is JioSaavnMetadataPlugin or ItunesDeezerMetadataPlugin or SpotifyChartsMetadataPlugin)
            {
                var activeRes = await activePlugin.SearchAsync(trimmed, Math.Min(15, limit), cancellationToken);
                results.AddRange(activeRes.Tracks);
            }
        }
        catch { }

        if (results.Count < limit)
        {
            try
            {
                var deezer = _metadataPlugins.OfType<ItunesDeezerMetadataPlugin>().FirstOrDefault();
                if (deezer is not null && !string.Equals(deezer.Id, activeMetadataId, StringComparison.Ordinal))
                {
                    var dzRes = await deezer.SearchAsync(trimmed, Math.Min(15, limit), cancellationToken);
                    results.AddRange(dzRes.Tracks);
                }
            }
            catch { }
        }

        if (results.Count < limit)
        {
            try
            {
                var saavn = _metadataPlugins.OfType<JioSaavnMetadataPlugin>().FirstOrDefault();
                if (saavn is not null && !string.Equals(saavn.Id, activeMetadataId, StringComparison.Ordinal))
                {
                    var svRes = await saavn.SearchAsync(trimmed, Math.Min(12, limit), cancellationToken);
                    results.AddRange(svRes.Tracks);
                }
            }
            catch { }
        }

        return results
            .DistinctBy(t => $"{TrackSimilarityFilter.NormalizeTitle(t.Title)}|{t.ArtistDisplay.ToLowerInvariant()}")
            .Take(limit)
            .ToList();
    }

    /// <summary>
    /// Discovers similar songs and recommendations based on the currently playing track's
    /// genre, language, and artist graph (never YouTube general video/Shorts search).
    /// </summary>
    public async Task<IReadOnlyList<TantifyTrack>> GetSimilarTracksAsync(
        TantifyTrack track,
        string activeMetadataId,
        int limit = 15,
        CancellationToken cancellationToken = default)
    {
        if (SimilarTracksOverride is not null)
            return await SimilarTracksOverride(track, activeMetadataId, limit, cancellationToken);

        var candidates = new List<TantifyTrack>();

        // Extract individual normalized artist names (e.g. "The Rish, Jubin Nautiyal" -> ["The Rish", "Jubin Nautiyal"])
        var artistNames = track.Artists
            .SelectMany(a => a.Name.Split([",", "&", " feat. ", " ft. ", " x ", " X "], StringSplitOptions.RemoveEmptyEntries))
            .Select(a => a.Trim())
            .Where(a => !string.IsNullOrWhiteSpace(a) &&
                        !a.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase) &&
                        !a.Equals("Spotify Artist", StringComparison.OrdinalIgnoreCase) &&
                        !a.Equals("Local Artist", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var primaryArtist = artistNames.FirstOrDefault() ?? string.Empty;
        var cleanTitle = TrackSimilarityFilter.NormalizeTitle(track.Title);
        if (string.IsNullOrWhiteSpace(cleanTitle)) cleanTitle = track.Title;

        // 1. Discover similar artists & artist similarity radio on Deezer (checking each credited artist)
        string? detectedGenre = null;
        var relatedArtists = new List<ArtistSummary>();
        var itunesDeezer = _metadataPlugins.OfType<ItunesDeezerMetadataPlugin>().FirstOrDefault();

        if (itunesDeezer is not null)
        {
            foreach (var artistName in artistNames.Take(3))
            {
                try
                {
                    var radioTracks = await itunesDeezer.GetArtistRadioTracksAsync(artistName, limit: 20, cancellationToken);
                    if (radioTracks.Count > 0)
                    {
                        candidates.AddRange(radioTracks);
                        var rel = await itunesDeezer.GetRelatedArtistsAsync(artistName, limit: 6, cancellationToken);
                        relatedArtists.AddRange(rel);
                        if (candidates.Count >= limit) break;
                    }
                }
                catch { }
            }

            // Detect real musical genre from iTunes using cleaned song title + artist
            foreach (var artistName in artistNames.DefaultIfEmpty(string.Empty).Take(2))
            {
                try
                {
                    detectedGenre = await itunesDeezer.GetTrackGenreAsync(cleanTitle, artistName, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(detectedGenre)) break;
                }
                catch { }
            }
        }

        // 2. Query Top Tracks of Related Artists directly from Deezer / JioSaavn music catalogs (never YouTube videos)
        if (relatedArtists.Count > 0)
        {
            foreach (var relArtist in relatedArtists.Take(4))
            {
                try
                {
                    if (itunesDeezer is not null && relArtist.Id.StartsWith("dz-artist-", StringComparison.Ordinal))
                    {
                        var relTop = await itunesDeezer.GetArtistTopTracksAsync(relArtist, cancellationToken);
                        candidates.AddRange(relTop.Take(5));
                    }
                    else
                    {
                        var relTracks = await SearchMusicCatalogsAsync(relArtist.Name, activeMetadataId, 5, cancellationToken);
                        candidates.AddRange(relTracks);
                    }
                }
                catch { }
            }
        }

        // 3. Query genre/language-matched music catalogs (never literal "radio", never YouTube Shorts/vlogs)
        var effectiveGenre = !string.IsNullOrWhiteSpace(detectedGenre) ? detectedGenre : track.Genre;
        if (!string.IsNullOrWhiteSpace(effectiveGenre) && candidates.Count < limit)
        {
            try
            {
                var languageHint = track.Genre is "hindi" or "punjabi" or "tamil" or "telugu" or "bengali"
                    ? $"{track.Genre} "
                    : string.Empty;
                var genreQuery = string.Equals(effectiveGenre, track.Genre, StringComparison.OrdinalIgnoreCase)
                    ? $"{effectiveGenre} top hits"
                    : $"{languageHint}{effectiveGenre} top songs";
                var genreTracks = await SearchMusicCatalogsAsync(genreQuery.Trim(), activeMetadataId, 14, cancellationToken);
                candidates.AddRange(genreTracks);
            }
            catch { }
        }

        // 4. Fallback via JioSaavn / Deezer artist & language style mix (strictly music catalogs)
        if (candidates.Count < limit)
        {
            try
            {
                var saavn = _metadataPlugins.OfType<JioSaavnMetadataPlugin>().FirstOrDefault();
                var lang = track.Genre is "hindi" or "punjabi" or "tamil" or "telugu"
                    ? track.Genre
                    : (saavn?.SelectedLanguages.FirstOrDefault() ?? "hindi");
                var fallbackQuery = !string.IsNullOrWhiteSpace(primaryArtist)
                    ? $"{primaryArtist} hits"
                    : $"{lang} top songs";
                var mixTracks = await SearchMusicCatalogsAsync(fallbackQuery, activeMetadataId, limit, cancellationToken);
                candidates.AddRange(mixTracks);
            }
            catch { }
        }

        // 5. Strict Quality, Anti-Spam, Anti-Genre-Mismatch, Duplicate & Diversity Filter
        var filtered = new List<TantifyTrack>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seedHasRadioWord = track.Title.Contains("radio", StringComparison.OrdinalIgnoreCase);
        var seedIsDevotional = IsDevotionalText(track.Title) || IsDevotionalText(track.ArtistDisplay) ||
                               string.Equals(effectiveGenre, "Devotional", StringComparison.OrdinalIgnoreCase);
        int sameArtistCount = 0;

        foreach (var c in candidates)
        {
            // Skip clips/Shorts (< 45s) and long podcasts/mixes (> 11 min) when duration is known
            if (c.Duration > TimeSpan.Zero && (c.Duration.TotalSeconds < 45 || c.Duration.TotalMinutes > 11))
                continue;

            // Skip literal "radio" matches unless seed itself had it
            if (!seedHasRadioWord && c.Title.Contains("radio", StringComparison.OrdinalIgnoreCase))
                continue;

            // Prevent devotional / bhakti tracks from sneaking into non-devotional pop/romantic/electronic playback
            if (!seedIsDevotional && (IsDevotionalText(c.Title) || IsDevotionalText(c.ArtistDisplay)))
                continue;

            // Skip non-music spam/vlog/review keywords
            if (IsNonMusicSpam(c.Title))
                continue;

            if (TrackSimilarityFilter.IsSameSong(track, c)) continue;

            var normTitle = TrackSimilarityFilter.NormalizeTitle(c.Title);
            var key = $"{normTitle}|{c.ArtistDisplay.ToLowerInvariant()}";
            if (!seenKeys.Add(key)) continue;

            bool isSeedArtist = !string.IsNullOrWhiteSpace(primaryArtist) &&
                                c.ArtistDisplay.Contains(primaryArtist, StringComparison.OrdinalIgnoreCase);
            if (isSeedArtist)
            {
                if (sameArtistCount >= 2) continue;
                sameArtistCount++;
            }

            filtered.Add(c);
            if (filtered.Count >= limit * 2) break;
        }

        return filtered.Take(limit).ToList();
    }

    private static bool IsDevotionalText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return text.Contains("bhajan", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("chalisa", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("aarti", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("hanuman", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("ganpati", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("mantra", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("bhakti", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNonMusicSpam(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return true;
        return title.Contains("tutorial", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("unboxing", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("turbo", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("engine", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("vlog", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("#shorts", StringComparison.OrdinalIgnoreCase);
    }

    public void UpdatePipedInstance(string url)
    {
        foreach (var plugin in _audioPlugins.OfType<PipedAudioPlugin>())
        {
            plugin.UpdateInstanceUrl(url);
        }
    }

    public void UpdateInvidiousInstance(string url)
    {
        foreach (var plugin in _audioPlugins.OfType<InvidiousAudioPlugin>())
        {
            plugin.UpdateInstanceUrl(url);
        }
    }

    public void UpdatePersonalization(string countryCode, IReadOnlyList<string> languages, IReadOnlyList<string> genres)
    {
        foreach (var plugin in _metadataPlugins.OfType<IPersonalizableMetadataPlugin>())
        {
            plugin.CountryCode = countryCode;
            plugin.SelectedLanguages = languages;
            plugin.SelectedGenres = genres;
        }
    }

    public async Task<SourcedTrack> ResolveTrackAsync(
        TantifyTrack track,
        string activeAudioPluginId,
        AudioQuality preferredQuality = AudioQuality.High,
        bool preferOffline = true,
        string? offlineMatchPath = null,
        CancellationToken cancellationToken = default)
    {
        var localFile = !string.IsNullOrWhiteSpace(track.LocalPath)
            ? track.LocalPath
            : (preferOffline ? offlineMatchPath : null);

        var isContentUri = !string.IsNullOrWhiteSpace(localFile) &&
            localFile.StartsWith("content://", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(localFile) && (isContentUri || File.Exists(localFile)))
        {
            var ext = isContentUri ? "audio" : Path.GetExtension(localFile).TrimStart('.').ToLowerInvariant();
            if (string.IsNullOrEmpty(ext)) ext = "audio";
            var localOption = new AudioStreamOption
            {
                Url = isContentUri ? localFile : new Uri(localFile).AbsoluteUri,
                Codec = ext,
                Container = ext,
                BitrateKbps = 0,
                PluginId = "local-filesystem",
                IsLocalFile = true
            };
            return new SourcedTrack(
                track with { LocalPath = localFile },
                [localOption],
                localOption,
                ResolvedAt: DateTimeOffset.UtcNow);
        }

        var cacheKey = $"{track.Id}:{preferredQuality}:{activeAudioPluginId}";
        if (_streamCache.TryGetValue(cacheKey, out var cached) && !cached.SelectedSource.IsExpired)
            return cached;

        var primary = GetAudioPlugin(activeAudioPluginId);
        // Tracks resolved from JioSaavn already carry a decrypted CDN ExternalAudioId (or native saavn ID).
        // Prefer jiosaavn-api before YouTube search/cipher when using the default YouTube plugin so playback starts immediately.
        var ordered = new List<IAudioSourcePlugin>();
        if (track.Id.StartsWith("saavn_", StringComparison.OrdinalIgnoreCase) &&
            (activeAudioPluginId == "youtube-explode" || activeAudioPluginId == "jiosaavn-api"))
        {
            var saavnPlugin = _audioPlugins.FirstOrDefault(p => p.Id == "jiosaavn-api");
            if (saavnPlugin is not null)
                ordered.Add(saavnPlugin);
        }
        if (!ordered.Contains(primary))
            ordered.Add(primary);
        ordered.AddRange(_audioPlugins.Where(p => !ordered.Contains(p)));

        Exception? lastError = null;
        foreach (var plugin in ordered)
        {
            try
            {
                var candidates = await plugin.MatchTrackAsync(track, cancellationToken);
                foreach (var candidate in candidates.Take(2))
                {
                    var streams = await plugin.ResolveStreamsAsync(candidate, preferredQuality, cancellationToken);
                    if (streams.Count > 0)
                    {
                        var sourced = new SourcedTrack(
                            track with { ExternalAudioId = candidate.SourceId },
                            streams,
                            streams[0],
                            candidate,
                            DateTimeOffset.UtcNow);
                        _streamCache[cacheKey] = sourced;
                        return sourced;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { lastError = ex; }
        }

        throw new InvalidOperationException(
            $"Unable to resolve audio stream for \"{track.Title}\": {lastError?.Message ?? "No matching stream found"}",
            lastError);
    }

    public void ClearCache()
    {
        _streamCache.Clear();
        foreach (var plugin in _metadataPlugins)
        {
            try
            {
                plugin.ClearCache();
            }
            catch { }
        }
    }
}
