using System.Collections.Concurrent;
using Tantify.Core.Models;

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
        foreach (var plugin in _metadataPlugins.OfType<JioSaavnMetadataPlugin>())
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

        if (!string.IsNullOrWhiteSpace(localFile) && File.Exists(localFile))
        {
            var ext = Path.GetExtension(localFile).TrimStart('.').ToLowerInvariant();
            if (string.IsNullOrEmpty(ext)) ext = "audio";
            var localOption = new AudioStreamOption
            {
                Url = new Uri(localFile).AbsoluteUri,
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
        var ordered = new List<IAudioSourcePlugin> { primary };
        ordered.AddRange(_audioPlugins.Where(p => p.Id != primary.Id));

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

    public void ClearCache() => _streamCache.Clear();
}
