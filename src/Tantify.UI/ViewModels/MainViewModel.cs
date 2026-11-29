using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tantify.Core.Models;
using Tantify.Core.Services.AudioPlayer;
using Tantify.Core.Services.Database;
using Tantify.Core.Services.DownloadManager;
using Tantify.Core.Services.LocalLibrary;
using Tantify.Core.Services.Lyrics;
using Tantify.Core.Services.Plugins;
using Tantify.Core.Utilities;
using Tantify.UI.Services;

namespace Tantify.UI.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppDatabase _db;
    private readonly PluginRegistry _registry;
    private readonly LocalLibraryService _localLibrary;
    private readonly DownloadManagerService _downloadManager;
    private readonly LyricsService _lyricsService;
    private readonly TantifyAudioPlayer _player;
    private readonly IPlatformServices _platform;

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _homeSearchCts;
    private CancellationTokenSource? _lyricsCts;
    private string? _lastLyricsTrackId;
    private bool _isSeekingInternally;

    public MainViewModel(IPlatformServices? platform = null, AppDatabase? db = null)
    {
        _platform = platform ?? new NullPlatformServices();
        _db = db ?? new AppDatabase();
        _registry = new PluginRegistry();
        _localLibrary = new LocalLibraryService();
        _downloadManager = new DownloadManagerService(_registry);
        _lyricsService = new LyricsService();
        _player = new TantifyAudioPlayer(_registry);

        _player.SnapshotChanged += snap =>
        {
            Dispatcher.UIThread.Post(() => ApplyPlayerSnapshot(snap));
        };
        _player.TrackStarted += track =>
        {
            _ = RecordPlayAsync(track);
        };
    }

    public bool IsDesktop => _platform.IsDesktop;
    public IReadOnlyList<IMetadataPlugin> AvailableMetadataPlugins => _registry.MetadataPlugins;
    public IReadOnlyList<IAudioSourcePlugin> AvailableAudioPlugins => _registry.AudioPlugins;
    public IReadOnlyList<AudioQuality> QualityOptions { get; } = Enum.GetValues<AudioQuality>();
    public IReadOnlyList<AppThemeMode> ThemeModes { get; } = Enum.GetValues<AppThemeMode>();
    public IReadOnlyList<string> PresetAccents { get; } =
        ["#FF6161"];
    public IReadOnlyList<string> QuickSearchTags { get; } =
        ["Lo-fi Beats", "Synthwave", "Acoustic Chill", "Cyberpunk", "Jazzhop", "Deep Focus", "Indie Rock", "Piano"];

    // Navigation & Responsive Layout
    [ObservableProperty] private int _selectedNavIndex;
    [ObservableProperty] private bool _isCompactLayout;
    [ObservableProperty] private bool _isNowPlayingOpen;
    [ObservableProperty] private bool _isLyricsViewOpen;
    [ObservableProperty] private bool _isSidePanelOpen;
    [ObservableProperty] private int _sidePanelTabIndex; // 0 = Queue, 1 = Lyrics
    [ObservableProperty] private int _libraryTabIndex; // 0 = Playlists, 1 = Liked, 2 = Local, 3 = Downloads
    [ObservableProperty] private string _statusBanner = string.Empty;

    // Preferences
    [ObservableProperty] private UserPreferences _preferences = new();
    [ObservableProperty] private string _pipedInstanceInput = "https://pipedapi.kavin.rocks";
    [ObservableProperty] private string _invidiousInstanceInput = "https://inv.nadeko.net";
    [ObservableProperty] private IBrush _heroBackgroundBrush = new SolidColorBrush(Color.Parse("#241DB954"));
    [ObservableProperty] private Color _glassTintColor = Color.Parse("#090C12");
    [ObservableProperty] private bool _isLightMode;

    // Player State
    [ObservableProperty] private TantifyTrack? _currentTrack;
    [ObservableProperty] private SourcedTrack? _currentSourcedTrack;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private bool _isBuffering;
    [ObservableProperty] private bool _isResolving;
    [ObservableProperty] private double _positionSeconds;
    [ObservableProperty] private double _durationSeconds = 1;
    [ObservableProperty] private string _positionText = "0:00";
    [ObservableProperty] private string _durationText = "0:00";
    [ObservableProperty] private double _volume = 0.85;
    [ObservableProperty] private bool _isMuted;
    [ObservableProperty] private bool _shuffle;
    [ObservableProperty] private PlaybackRepeatMode _repeatMode = PlaybackRepeatMode.None;
    [ObservableProperty] private string _qualityBadge = string.Empty;
    [ObservableProperty] private string? _playerError;
    [ObservableProperty] private bool _isCurrentTrackLiked;
    [ObservableProperty] private bool _isCurrentTrackOnline;
    [ObservableProperty] private bool _isCurrentTrackDownloaded;

    // Catalog, Search & Region
    [ObservableProperty] private bool _isLoadingCatalog = true;
    [ObservableProperty] private string? _catalogError;
    [ObservableProperty] private string _homeSearchInput = string.Empty;
    [ObservableProperty] private bool _isHomeSearchOpen;
    [ObservableProperty] private bool _isHomeSearching;
    public ObservableCollection<TrackItemViewModel> HomeSearchResults { get; } = [];
    public bool HasHomeSearchResults => HomeSearchResults.Count > 0;
    public bool ShowHomeSearchEmpty => !IsHomeSearching && HomeSearchResults.Count == 0 && !string.IsNullOrWhiteSpace(HomeSearchInput);
    public string HomeSearchResultsCountDisplay => $"{HomeSearchResults.Count} {(HomeSearchResults.Count == 1 ? "track" : "tracks")}";
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private int _searchScopeIndex; // 0=All, 1=Online, 2=Local

    public IReadOnlyList<RegionOption> AvailableRegions { get; } =
    [
        new("in", "India (IN)"),
        new("us", "United States (US)"),
        new("gb", "United Kingdom (GB)"),
        new("ca", "Canada (CA)"),
        new("au", "Australia (AU)"),
        new("de", "Germany (DE)"),
        new("fr", "France (FR)"),
        new("jp", "Japan (JP)"),
        new("br", "Brazil (BR)")
    ];

    public IReadOnlyList<string> AllSupportedLanguages { get; } =
        ["Hindi", "English", "Punjabi", "Tamil", "Telugu", "Malayalam", "Kannada", "Bengali", "Bhojpuri", "Spanish", "Korean"];

    public IReadOnlyList<string> AllSupportedGenres { get; } =
        ["Bollywood", "Pop", "Hip-Hop", "Punjabi Wave", "Indie & Chill", "Lo-Fi & Study", "Electronic / EDM", "Rock", "Classical", "Devotional / Bhakti"];

    public ObservableCollection<PreferenceItemOption> LanguageOptions { get; } = [];
    public ObservableCollection<PreferenceItemOption> GenreOptions { get; } = [];

    // Playlists & Add-to-Playlist Picker
    [ObservableProperty] private string _newPlaylistName = string.Empty;
    [ObservableProperty] private PlaylistViewModel? _selectedPlaylist;
    [ObservableProperty] private TantifyTrack? _playlistPickerTrack;
    [ObservableProperty] private bool _isPlaylistPickerOpen;

    // Lyrics
    [ObservableProperty] private bool _isLoadingLyrics;
    [ObservableProperty] private string? _plainLyrics;
    [ObservableProperty] private string _lyricsStatus = "Play a track to load lyrics.";
    [ObservableProperty] private int _activeLyricIndex = -1;

    // Collections
    public ObservableCollection<CatalogSectionViewModel> CatalogSections { get; } = [];
    public ObservableCollection<TrackItemViewModel> QuickPickTracks { get; } = [];
    public ObservableCollection<TrackItemViewModel> FeaturedTopTracks { get; } = [];
    public ObservableCollection<TrackItemViewModel> PlayHistory { get; } = [];
    public ObservableCollection<TrackItemViewModel> SearchOnlineTracks { get; } = [];
    public ObservableCollection<TrackItemViewModel> SearchLocalTracks { get; } = [];
    public ObservableCollection<PlaylistViewModel> Playlists { get; } = [];
    public ObservableCollection<TrackItemViewModel> LikedTracks { get; } = [];
    public ObservableCollection<TrackItemViewModel> LocalTracks { get; } = [];
    public ObservableCollection<TrackItemViewModel> DownloadedTracks { get; } = [];
    public ObservableCollection<DownloadTaskViewModel> DownloadQueue { get; } = [];
    public ObservableCollection<TrackItemViewModel> QueueItems { get; } = [];
    public ObservableCollection<AudioStreamOption> AvailableStreamOptions { get; } = [];
    public ObservableCollection<LyricLineViewModel> SyncedLyrics { get; } = [];
    public ObservableCollection<string> LocalFolders { get; } = [];

    public bool HasCurrentTrack => CurrentTrack is not null;
    public bool HasPlayHistory => PlayHistory.Count > 0;
    public bool HasQuickPicks => QuickPickTracks.Count > 0;
    public bool HasFeaturedTopTracks => FeaturedTopTracks.Count > 0;
    public bool HasDownloadQueue => DownloadQueue.Count > 0;
    public bool ShowQueueTab => SidePanelTabIndex == 0;
    public bool ShowLyricsTab => SidePanelTabIndex == 1;
    public bool IsDarkTheme => Preferences.ThemeMode != AppThemeMode.Light;
    public bool IsLightTheme => Preferences.ThemeMode == AppThemeMode.Light;
    public bool IsHomeNav => SelectedNavIndex == 0;
    public bool IsSearchNav => SelectedNavIndex == 1;
    public bool IsLibraryNav => SelectedNavIndex == 2;
    public bool IsSettingsNav => SelectedNavIndex == 3;
    public bool IsScopeAll => SearchScopeIndex == 0;
    public bool IsScopeOnline => SearchScopeIndex == 1;
    public bool IsScopeLocal => SearchScopeIndex == 2;
    public bool IsLibPlaylists => LibraryTabIndex == 0;
    public bool IsLibLiked => LibraryTabIndex == 1;
    public bool IsLibLocal => LibraryTabIndex == 2;
    public bool IsLibDownloads => LibraryTabIndex == 3;

    partial void OnSelectedNavIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsHomeNav));
        OnPropertyChanged(nameof(IsSearchNav));
        OnPropertyChanged(nameof(IsLibraryNav));
        OnPropertyChanged(nameof(IsSettingsNav));
    }

    partial void OnSearchScopeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsScopeAll));
        OnPropertyChanged(nameof(IsScopeOnline));
        OnPropertyChanged(nameof(IsScopeLocal));
    }

    partial void OnLibraryTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsLibPlaylists));
        OnPropertyChanged(nameof(IsLibLiked));
        OnPropertyChanged(nameof(IsLibLocal));
        OnPropertyChanged(nameof(IsLibDownloads));
    }
    public string GreetingText
    {
        get
        {
            var hour = DateTime.Now.Hour;
            return hour switch
            {
                < 12 => "Good morning",
                < 17 => "Good afternoon",
                _ => "Good evening"
            };
        }
    }
    public string PlayPauseIcon => IsPlaying ? "⏸" : "▶";
    public string RepeatLabel => RepeatMode switch
    {
        PlaybackRepeatMode.One => "1",
        PlaybackRepeatMode.All => "ALL",
        _ => ""
    };

    public bool IsRepeatActive => RepeatMode != PlaybackRepeatMode.None;

    partial void OnSidePanelTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ShowQueueTab));
        OnPropertyChanged(nameof(ShowLyricsTab));
    }

    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayPauseIcon));
    partial void OnRepeatModeChanged(PlaybackRepeatMode value)
    {
        OnPropertyChanged(nameof(RepeatLabel));
        OnPropertyChanged(nameof(IsRepeatActive));
    }
    partial void OnPreferencesChanged(UserPreferences value)
    {
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        RefreshPersonalizationOptions();
    }
    partial void OnCurrentTrackChanged(TantifyTrack? value)
    {
        OnPropertyChanged(nameof(HasCurrentTrack));
        UpdateCurrentTrackFlags();
    }

    partial void OnHomeSearchInputChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            IsHomeSearchOpen = false;
            HomeSearchResults.Clear();
            _homeSearchCts?.Cancel();
            IsHomeSearching = false;
            OnPropertyChanged(nameof(HasHomeSearchResults));
            OnPropertyChanged(nameof(ShowHomeSearchEmpty));
            OnPropertyChanged(nameof(HomeSearchResultsCountDisplay));
        }
        else
        {
            IsHomeSearchOpen = true;
            _ = DebouncedHomeSearchAsync(value);
        }
    }

    partial void OnSearchQueryChanged(string value)
    {
        _ = DebouncedSearchAsync(value);
    }

    partial void OnVolumeChanged(double value) => _player.SetVolume(value);

    public async Task InitializeAsync()
    {
        Preferences = await _db.LoadPreferencesAsync();
        if (string.IsNullOrWhiteSpace(Preferences.AccentColorHex) || Preferences.AccentColorHex.Equals("#1DB954", StringComparison.OrdinalIgnoreCase))
        {
            Preferences = Preferences with { AccentColorHex = "#FF6161" };
            await _db.SavePreferencesAsync(Preferences);
        }
        PipedInstanceInput = Preferences.PipedInstanceUrl;
        InvidiousInstanceInput = Preferences.InvidiousInstanceUrl;
        Volume = Preferences.Volume;
        _registry.UpdatePipedInstance(Preferences.PipedInstanceUrl);
        _registry.UpdateInvidiousInstance(Preferences.InvidiousInstanceUrl);
        _registry.UpdatePersonalization(Preferences.CountryCode, Preferences.SelectedLanguages, Preferences.SelectedGenres);
        ApplyTheme(Preferences);
        SyncFolderCollection();
        RefreshPersonalizationOptions();

        await LoadLibraryDataAsync();
        _ = LoadHomeCatalogAsync();

        PushPlayerConfig();
    }

    private async Task LoadLibraryDataAsync()
    {
        var liked = await _db.GetLikedTracksAsync();
        var history = await _db.GetPlayHistoryAsync();
        var downloaded = await _db.GetDownloadedTracksAsync();
        var local = await _db.GetLocalTracksAsync();
        var playlists = await _db.GetPlaylistsAsync();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ReplaceItems(LikedTracks, liked);
            ReplaceItems(PlayHistory, history);
            ReplaceItems(DownloadedTracks, downloaded);
            ReplaceItems(LocalTracks, local);

            Playlists.Clear();
            foreach (var pl in playlists)
                Playlists.Add(new PlaylistViewModel(pl, pl.Tracks.Select(WrapTrack).ToList()));

            OnPropertyChanged(nameof(HasPlayHistory));
            RefreshAllTrackStates();
            RebuildHomeFeedHighlights();
        });

        if (local.Count == 0)
        {
            _ = Task.Run(RescanLocalAsync);
        }
    }

    [RelayCommand]
    public async Task LoadHomeCatalogAsync()
    {
        var cacheKey = $"catalog_{Preferences.ActiveMetadataPluginId}_{Preferences.CountryCode}";
        CatalogError = null;

        // 1. Instant offline display from DB cache (0ms lag on app startup)
        var cached = await _db.GetCachedCatalogAsync(cacheKey);
        if (cached is not null && cached.Count > 0)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                CatalogSections.Clear();
                foreach (var sec in cached)
                {
                    CatalogSections.Add(new CatalogSectionViewModel(
                        sec.Id,
                        sec.Title,
                        sec.Subtitle,
                        sec.Tracks.Select(WrapTrack).ToList()));
                }
                RebuildHomeFeedHighlights();
            });
        }
        else
        {
            IsLoadingCatalog = true;
        }

        // 2. Fetch fresh catalog in background without blocking UI
        try
        {
            var plugin = _registry.GetMetadataPlugin(Preferences.ActiveMetadataPluginId);
            var sections = await plugin.GetHomeSectionsAsync(Preferences.CountryCode);

            if (sections.Count > 0)
            {
                await _db.SaveCachedCatalogAsync(cacheKey, sections);

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    CatalogSections.Clear();
                    foreach (var sec in sections)
                    {
                        CatalogSections.Add(new CatalogSectionViewModel(
                            sec.Id,
                            sec.Title,
                            sec.Subtitle,
                            sec.Tracks.Select(WrapTrack).ToList()));
                    }

                    RebuildHomeFeedHighlights();
                });
            }
            else if (CatalogSections.Count == 0)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    CatalogError = "Online catalog is unreachable. Local & downloaded music remains available.";
                });
            }
        }
        catch (Exception ex)
        {
            if (CatalogSections.Count == 0)
                CatalogError = ex.Message;
        }
        finally
        {
            IsLoadingCatalog = false;
        }
    }

    private async Task DebouncedSearchAsync(string query)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            SearchOnlineTracks.Clear();
            SearchLocalTracks.Clear();
            IsSearching = false;
            return;
        }

        try
        {
            await Task.Delay(380, cts.Token);
            IsSearching = true;

            var localMatches = DownloadedTracks.Select(t => t.Track)
                .Concat(LocalTracks.Select(t => t.Track))
                .Where(t =>
                    t.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    t.ArtistDisplay.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    (t.Album?.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false))
                .GroupBy(t => t.Id)
                .Select(g => g.First())
                .ToList();

            SearchLocalTracks.Clear();
            foreach (var t in localMatches) SearchLocalTracks.Add(WrapTrack(t));

            var online = await _registry.MultiSourceSearchAsync(trimmed, Preferences.ActiveMetadataPluginId, 25, cts.Token);

            if (cts.IsCancellationRequested) return;
            SearchOnlineTracks.Clear();
            foreach (var t in online) SearchOnlineTracks.Add(WrapTrack(t));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusBanner = $"Search error: {ex.Message}";
        }
        finally
        {
            if (!cts.IsCancellationRequested) IsSearching = false;
        }
    }

    private async Task DebouncedHomeSearchAsync(string query)
    {
        _homeSearchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _homeSearchCts = cts;

        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                HomeSearchResults.Clear();
                IsHomeSearching = false;
                IsHomeSearchOpen = false;
                OnPropertyChanged(nameof(HasHomeSearchResults));
                OnPropertyChanged(nameof(ShowHomeSearchEmpty));
                OnPropertyChanged(nameof(HomeSearchResultsCountDisplay));
            });
            return;
        }

        try
        {
            await Task.Delay(350, cts.Token);
            await ExecuteHomeSearchCoreAsync(trimmed, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsHomeSearching = false;
                OnPropertyChanged(nameof(ShowHomeSearchEmpty));
            });
        }
    }

    private async Task ExecuteHomeSearchCoreAsync(string query, CancellationToken cancellationToken)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            IsHomeSearching = true;
            IsHomeSearchOpen = true;
        });

        var localMatches = DownloadedTracks.Select(t => t.Track)
            .Concat(LocalTracks.Select(t => t.Track))
            .Where(t =>
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.ArtistDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (t.Album?.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            .DistinctBy(t => t.Id)
            .Take(8)
            .ToList();

        IReadOnlyList<TantifyTrack> onlineMatches = [];
        try
        {
            onlineMatches = await _registry.MultiSourceSearchAsync(query, Preferences.ActiveMetadataPluginId, 25, cancellationToken);
        }
        catch { }

        var combined = localMatches
            .Concat(onlineMatches.Where(o => localMatches.All(l => l.Id != o.Id)))
            .ToList();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ReplaceItems(HomeSearchResults, combined);
            RefreshAllTrackStates();
            IsHomeSearching = false;
            OnPropertyChanged(nameof(HasHomeSearchResults));
            OnPropertyChanged(nameof(ShowHomeSearchEmpty));
            OnPropertyChanged(nameof(HomeSearchResultsCountDisplay));
        });
    }

    [RelayCommand]
    private void QuickSearch(string tag) => SearchQuery = tag;

    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    [RelayCommand]
    private Task PlayTrack(TrackItemViewModel? item)
        => item is null ? Task.CompletedTask : _player.PlaySingleAsync(item.Track);

    [RelayCommand]
    private Task PlaySection(CatalogSectionViewModel? section)
        => section is null ? Task.CompletedTask : _player.PlayTracksAsync(section.RawTracks);

    [RelayCommand]
    private Task PlayAllLocal()
        => _player.PlayTracksAsync(LocalTracks.Select(t => t.Track).ToList());

    [RelayCommand]
    private Task PlayAllLiked()
        => _player.PlayTracksAsync(LikedTracks.Select(t => t.Track).ToList());

    [RelayCommand]
    private Task PlayAllDownloads()
        => _player.PlayTracksAsync(DownloadedTracks.Select(t => t.Track).ToList());

    [RelayCommand]
    private Task PlayPlaylist(PlaylistViewModel? playlist)
        => playlist is null ? Task.CompletedTask : _player.PlayTracksAsync(playlist.RawTracks);

    [RelayCommand]
    private Task JumpToQueueIndex(TrackItemViewModel? item)
    {
        if (item is null) return Task.CompletedTask;
        var idx = QueueItems.IndexOf(item);
        return idx >= 0 ? _player.JumpToQueueIndexAsync(idx) : Task.CompletedTask;
    }

    [RelayCommand]
    private void RemoveFromQueue(TrackItemViewModel? item)
    {
        if (item is null) return;
        var idx = QueueItems.IndexOf(item);
        if (idx >= 0) _player.RemoveFromQueue(idx);
    }

    [RelayCommand]
    private void PlayNextInQueue(TrackItemViewModel? item)
    {
        if (item is not null) _player.PlayNext(item.Track);
    }

    [RelayCommand]
    private void AddToQueue(TrackItemViewModel? item)
    {
        if (item is not null) _player.AddToQueue(item.Track);
    }

    [RelayCommand]
    private void TogglePlayPause() => _player.TogglePlayPause();

    [RelayCommand]
    private Task Next() => _player.NextAsync();

    [RelayCommand]
    private Task Previous() => _player.PreviousAsync();

    [RelayCommand]
    private void ToggleShuffle() => _player.ToggleShuffle();

    [RelayCommand]
    private void CycleRepeat() => _player.CycleRepeatMode();

    [RelayCommand]
    private void ToggleMute() => _player.ToggleMute();

    [RelayCommand]
    private void ToggleSidePanel() => IsSidePanelOpen = !IsSidePanelOpen;

    [RelayCommand]
    private async Task SearchFromHomeAsync()
    {
        var trimmed = HomeSearchInput.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return;

        _homeSearchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _homeSearchCts = cts;

        try
        {
            await ExecuteHomeSearchCoreAsync(trimmed, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    [RelayCommand]
    private void CloseHomeSearch()
    {
        IsHomeSearchOpen = false;
    }

    [RelayCommand]
    private void ClearHomeSearch()
    {
        HomeSearchInput = string.Empty;
        HomeSearchResults.Clear();
        IsHomeSearchOpen = false;
        _homeSearchCts?.Cancel();
        IsHomeSearching = false;
        OnPropertyChanged(nameof(HasHomeSearchResults));
        OnPropertyChanged(nameof(ShowHomeSearchEmpty));
        OnPropertyChanged(nameof(HomeSearchResultsCountDisplay));
    }

    [RelayCommand]
    public async Task SetRegion(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        await UpdatePreferencesAsync(p => p with { CountryCode = code.Trim().ToLowerInvariant() });
        await LoadHomeCatalogAsync();
    }

    public void RefreshPersonalizationOptions()
    {
        LanguageOptions.Clear();
        foreach (var lang in AllSupportedLanguages)
        {
            var isSelected = Preferences.SelectedLanguages.Contains(lang.ToLowerInvariant());
            LanguageOptions.Add(new PreferenceItemOption(lang, lang, isSelected));
        }

        GenreOptions.Clear();
        foreach (var genre in AllSupportedGenres)
        {
            var isSelected = Preferences.SelectedGenres.Contains(genre);
            GenreOptions.Add(new PreferenceItemOption(genre, genre, isSelected));
        }
    }

    [RelayCommand]
    public async Task ToggleLanguage(PreferenceItemOption? item)
    {
        if (item is null) return;
        var lower = item.Key.ToLowerInvariant();
        var current = Preferences.SelectedLanguages.ToList();
        if (current.Contains(lower))
        {
            if (current.Count > 1) current.Remove(lower);
        }
        else
        {
            current.Add(lower);
        }
        await UpdatePreferencesAsync(p => p with { SelectedLanguages = current });
        RefreshPersonalizationOptions();
        await LoadHomeCatalogAsync();
    }

    [RelayCommand]
    public async Task ToggleGenre(PreferenceItemOption? item)
    {
        if (item is null) return;
        var current = Preferences.SelectedGenres.ToList();
        if (current.Contains(item.Key))
        {
            if (current.Count > 1) current.Remove(item.Key);
        }
        else
        {
            current.Add(item.Key);
        }
        await UpdatePreferencesAsync(p => p with { SelectedGenres = current });
        RefreshPersonalizationOptions();
        await LoadHomeCatalogAsync();
    }

    [RelayCommand]
    private void OpenNowPlaying()
    {
        IsNowPlayingOpen = true;
        SidePanelTabIndex = 1; // Open with Lyrics on modal!
    }

    [RelayCommand]
    private void CloseNowPlaying() => IsNowPlayingOpen = false;

    [RelayCommand]
    private void ToggleLyricsView()
    {
        IsNowPlayingOpen = true;
        SidePanelTabIndex = 1;
    }

    [RelayCommand]
    private void OpenLyricsView()
    {
        IsNowPlayingOpen = true;
        SidePanelTabIndex = 1;
    }

    [RelayCommand]
    private void CloseLyricsView() => IsNowPlayingOpen = false;

    [RelayCommand]
    private void SelectNav(int index)
    {
        SelectedNavIndex = index;
        IsNowPlayingOpen = false;
        IsLyricsViewOpen = false;
    }

    [RelayCommand]
    private Task SwitchStreamOption(AudioStreamOption? option)
        => option is null ? Task.CompletedTask : _player.SwitchStreamOptionAsync(option);

    public void SeekToSeconds(double seconds)
    {
        if (_isSeekingInternally) return;
        _player.Seek(TimeSpan.FromSeconds(Math.Max(0, seconds)));
    }

    [RelayCommand]
    private void SeekToLyric(LyricLineViewModel? line)
    {
        if (line is not null)
        {
            _player.Seek(line.Timestamp);
            var idx = SyncedLyrics.IndexOf(line);
            if (idx >= 0)
            {
                ActiveLyricIndex = idx;
                for (var i = 0; i < SyncedLyrics.Count; i++)
                    SyncedLyrics[i].IsActive = i == idx;
            }
        }
    }

    [RelayCommand]
    private async Task ToggleLike(TrackItemViewModel? item)
    {
        if (item is null) return;
        await ToggleLikeTrackAsync(item.Track);
    }

    [RelayCommand]
    private async Task ToggleLikeCurrent()
    {
        if (CurrentTrack is not null)
            await ToggleLikeTrackAsync(CurrentTrack);
    }

    private async Task ToggleLikeTrackAsync(TantifyTrack track)
    {
        var already = LikedTracks.Any(t => t.Id == track.Id);
        await _db.SetTrackLikedAsync(track, !already);
        if (already)
        {
            var existing = LikedTracks.FirstOrDefault(t => t.Id == track.Id);
            if (existing is not null) LikedTracks.Remove(existing);
        }
        else
        {
            LikedTracks.Insert(0, WrapTrack(track));
        }
        RefreshAllTrackStates();
    }

    [RelayCommand]
    private async Task EnqueueDownload(TrackItemViewModel? item)
    {
        if (item is not null) await EnqueueDownloadTrackAsync(item.Track);
    }

    [RelayCommand]
    private async Task EnqueueDownloadCurrent()
    {
        if (CurrentTrack is not null) await EnqueueDownloadTrackAsync(CurrentTrack);
    }

    private async Task EnqueueDownloadTrackAsync(TantifyTrack track)
    {
        if (DownloadQueue.Any(d => d.Task.Track.Id == track.Id && d.IsActive)) return;

        var task = new DownloadTask
        {
            Id = Guid.NewGuid().ToString("N"),
            Track = track,
            Status = DownloadStatus.Queued
        };
        var vm = new DownloadTaskViewModel(task);
        DownloadQueue.Insert(0, vm);
        OnPropertyChanged(nameof(HasDownloadQueue));
        RefreshAllTrackStates();

        await RunDownloadAsync(vm, task);
    }

    private async Task RunDownloadAsync(DownloadTaskViewModel vm, DownloadTask task)
    {
        try
        {
            var completed = await _downloadManager.DownloadTrackAsync(
                task,
                Preferences.ActiveAudioPluginId,
                Preferences.DownloadQuality,
                Preferences.DownloadDirectory,
                updated =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        vm.Update(updated);
                        RefreshDownloadProgress(updated.Track.Id, updated.Progress, updated.IsActive);
                    });
                });

            await _db.SaveDownloadedTrackAsync(completed);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var existing = DownloadedTracks.FirstOrDefault(t => t.Id == completed.Id);
                if (existing is not null) DownloadedTracks.Remove(existing);
                DownloadedTracks.Insert(0, WrapTrack(completed));
                PushPlayerConfig();
                RefreshAllTrackStates();
            });
        }
        catch (OperationCanceledException)
        {
            Dispatcher.UIThread.Post(() =>
            {
                vm.Update(task with { Status = DownloadStatus.Cancelled });
                RefreshAllTrackStates();
            });
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                vm.Update(task with { Status = DownloadStatus.Failed, ErrorMessage = ex.Message });
                RefreshAllTrackStates();
            });
        }
    }

    [RelayCommand]
    private void CancelDownload(DownloadTaskViewModel? vm)
    {
        if (vm is null) return;
        _downloadManager.Cancel(vm.Id);
    }

    [RelayCommand]
    private async Task RetryDownload(DownloadTaskViewModel? vm)
    {
        if (vm is null) return;
        var reset = vm.Task with { Status = DownloadStatus.Queued, Progress = 0, ErrorMessage = null };
        vm.Update(reset);
        await RunDownloadAsync(vm, reset);
    }

    [RelayCommand]
    private void ClearFinishedDownloads()
    {
        for (var i = DownloadQueue.Count - 1; i >= 0; i--)
        {
            if (!DownloadQueue[i].IsActive) DownloadQueue.RemoveAt(i);
        }
        OnPropertyChanged(nameof(HasDownloadQueue));
    }

    [RelayCommand]
    private async Task DeleteDownload(TrackItemViewModel? item)
    {
        if (item is null) return;
        if (!string.IsNullOrWhiteSpace(item.Track.LocalPath) && File.Exists(item.Track.LocalPath))
            File.Delete(item.Track.LocalPath);
        await _db.RemoveDownloadedTrackAsync(item.Id);
        DownloadedTracks.Remove(item);
        PushPlayerConfig();
        RefreshAllTrackStates();
    }

    // Playlists
    [RelayCommand]
    private async Task CreatePlaylist()
    {
        var name = NewPlaylistName.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var playlist = new TantifyPlaylist
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            CreatedAt = DateTimeOffset.UtcNow
        };
        await _db.UpsertPlaylistAsync(playlist);
        Playlists.Insert(0, new PlaylistViewModel(playlist, []));
        NewPlaylistName = string.Empty;
    }

    [RelayCommand]
    private async Task DeletePlaylist(PlaylistViewModel? vm)
    {
        if (vm is null) return;
        await _db.DeletePlaylistAsync(vm.Id);
        Playlists.Remove(vm);
        if (SelectedPlaylist?.Id == vm.Id) SelectedPlaylist = null;
    }

    [RelayCommand]
    private void OpenPlaylist(PlaylistViewModel? vm) => SelectedPlaylist = vm;

    [RelayCommand]
    private void ClosePlaylist() => SelectedPlaylist = null;

    [RelayCommand]
    private void OpenPlaylistPicker(TrackItemViewModel? item)
    {
        if (item is null) return;
        PlaylistPickerTrack = item.Track;
        IsPlaylistPickerOpen = true;
    }

    [RelayCommand]
    private void ClosePlaylistPicker()
    {
        IsPlaylistPickerOpen = false;
        PlaylistPickerTrack = null;
    }

    [RelayCommand]
    private async Task AddPickerTrackToPlaylist(PlaylistViewModel? playlist)
    {
        if (playlist is null || PlaylistPickerTrack is null) return;
        await _db.AddTrackToPlaylistAsync(playlist.Id, PlaylistPickerTrack);
        await ReloadPlaylistsAsync();
        ClosePlaylistPicker();
    }

    [RelayCommand]
    private async Task RemoveTrackFromSelectedPlaylist(TrackItemViewModel? item)
    {
        if (SelectedPlaylist is null || item is null) return;
        await _db.RemoveTrackFromPlaylistAsync(SelectedPlaylist.Id, item.Id);
        await ReloadPlaylistsAsync();
    }

    private async Task ReloadPlaylistsAsync()
    {
        var selectedId = SelectedPlaylist?.Id;
        var list = await _db.GetPlaylistsAsync();
        Playlists.Clear();
        foreach (var pl in list)
        {
            var vm = new PlaylistViewModel(pl, pl.Tracks.Select(WrapTrack).ToList());
            Playlists.Add(vm);
            if (pl.Id == selectedId) SelectedPlaylist = vm;
        }
    }

    // Local Library
    [RelayCommand]
    private async Task RescanLocalAsync()
    {
        var tracks = await _localLibrary.ScanFoldersAsync(Preferences.LocalMusicFolders);
        await _db.ReplaceLocalTracksAsync(tracks);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ReplaceItems(LocalTracks, tracks);
            RefreshAllTrackStates();
        });
    }

    [RelayCommand]
    private async Task AddLocalFolderAsync()
    {
        var dir = await _platform.PickFolderAsync("Select Local Music Folder");
        if (string.IsNullOrWhiteSpace(dir)) return;
        if (!Preferences.LocalMusicFolders.Contains(dir, StringComparer.OrdinalIgnoreCase))
        {
            await UpdatePreferencesAsync(p => p with
            {
                LocalMusicFolders = p.LocalMusicFolders.Append(dir).ToList()
            });
            SyncFolderCollection();
            await RescanLocalAsync();
        }
    }

    [RelayCommand]
    private async Task RemoveLocalFolderAsync(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;
        await UpdatePreferencesAsync(p => p with
        {
            LocalMusicFolders = p.LocalMusicFolders
                .Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase))
                .ToList()
        });
        SyncFolderCollection();
        await RescanLocalAsync();
    }

    [RelayCommand]
    private async Task ChangeDownloadDirectoryAsync()
    {
        var dir = await _platform.PickFolderAsync("Choose Download Directory");
        if (!string.IsNullOrWhiteSpace(dir))
            await UpdatePreferencesAsync(p => p with { DownloadDirectory = dir });
    }

    // Settings Commands
    [RelayCommand]
    private Task SetThemeMode(AppThemeMode mode)
        => UpdatePreferencesAsync(p => p with { ThemeMode = mode });

    [RelayCommand]
    private Task ToggleTheme()
        => UpdatePreferencesAsync(p => p with
        {
            ThemeMode = p.ThemeMode == AppThemeMode.Light
                ? AppThemeMode.Dark
                : AppThemeMode.Light
        });

    [RelayCommand]
    private Task SetAccentColor(string? hex)
        => string.IsNullOrWhiteSpace(hex) ? Task.CompletedTask : UpdatePreferencesAsync(p => p with { AccentColorHex = hex });

    [RelayCommand]
    private Task SavePipedUrl()
        => UpdatePreferencesAsync(p => p with { PipedInstanceUrl = PipedInstanceInput.Trim() });

    [RelayCommand]
    private Task SaveInvidiousUrl()
        => UpdatePreferencesAsync(p => p with { InvidiousInstanceUrl = InvidiousInstanceInput.Trim() });

    public async Task SetMetadataPluginAsync(string pluginId)
    {
        await UpdatePreferencesAsync(p => p with { ActiveMetadataPluginId = pluginId });
        await LoadHomeCatalogAsync();
    }

    public Task SetAudioPluginAsync(string pluginId)
    {
        _registry.ClearCache();
        return UpdatePreferencesAsync(p => p with { ActiveAudioPluginId = pluginId });
    }

    public Task SetStreamingQualityAsync(AudioQuality quality)
        => UpdatePreferencesAsync(p => p with { StreamingQuality = quality });

    public Task SetDownloadQualityAsync(AudioQuality quality)
        => UpdatePreferencesAsync(p => p with { DownloadQuality = quality });

    public Task SetPreferOfflineAsync(bool prefer)
        => UpdatePreferencesAsync(p => p with { PreferOfflineFiles = prefer });

    public Task SetAmoledBlackAsync(bool amoled)
        => UpdatePreferencesAsync(p => p with { AmoledBlack = amoled });

    // Window Controls (Windows Desktop)
    [RelayCommand] private void MinimizeWindow() => _platform.MinimizeWindow();
    [RelayCommand] private void ToggleMaximizeWindow() => _platform.ToggleMaximizeWindow();
    [RelayCommand] private void CloseWindow() => _platform.CloseWindow();

    private async Task UpdatePreferencesAsync(Func<UserPreferences, UserPreferences> transform)
    {
        Preferences = transform(Preferences);
        _registry.UpdatePipedInstance(Preferences.PipedInstanceUrl);
        _registry.UpdateInvidiousInstance(Preferences.InvidiousInstanceUrl);
        _registry.UpdatePersonalization(Preferences.CountryCode, Preferences.SelectedLanguages, Preferences.SelectedGenres);
        ApplyTheme(Preferences);
        PushPlayerConfig();
        await _db.SavePreferencesAsync(Preferences);
    }

    private void PushPlayerConfig()
    {
        var map = DownloadedTracks
            .Where(t => !string.IsNullOrWhiteSpace(t.Track.LocalPath))
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.First().Track.LocalPath!);

        _player.UpdateConfig(
            Preferences.ActiveAudioPluginId,
            Preferences.StreamingQuality,
            Preferences.PreferOfflineFiles,
            map);
    }

    private void ApplyTheme(UserPreferences prefs)
    {
        if (Application.Current is null) return;
        Application.Current.RequestedThemeVariant = prefs.ThemeMode switch
        {
            AppThemeMode.Light => ThemeVariant.Light,
            AppThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };

        IsLightMode = prefs.ThemeMode == AppThemeMode.Light;
        GlassTintColor = IsLightMode
            ? Color.Parse("#FFFFFF")
            : (prefs.AmoledBlack ? Colors.Black : Color.Parse("#090C12"));

        if (Color.TryParse(prefs.AccentColorHex, out var accent))
        {
            var soft = Color.FromArgb(IsLightMode ? (byte)36 : (byte)44, accent.R, accent.G, accent.B);
            var glow = Color.FromArgb(IsLightMode ? (byte)56 : (byte)72, accent.R, accent.G, accent.B);
            var luminance = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255.0;
            var onAccent = luminance > 0.62 ? Color.Parse("#07120A") : Colors.White;

            var hover = Color.FromArgb(255, (byte)Math.Min(255, accent.R + 25), (byte)Math.Min(255, accent.G + 25), (byte)Math.Min(255, accent.B + 25));
            var gradientEnd = Color.FromArgb(255, (byte)Math.Min(255, accent.R + 10), (byte)Math.Min(255, accent.G + 60), (byte)Math.Min(255, accent.B + 30));

            Application.Current.Resources["TantifyAccent"] = accent;
            Application.Current.Resources["TantifyAccentBrush"] = new SolidColorBrush(accent);
            Application.Current.Resources["TantifyAccentHoverBrush"] = new SolidColorBrush(hover);
            Application.Current.Resources["TantifyAccentSoftBrush"] = new SolidColorBrush(soft);
            Application.Current.Resources["TantifyAccentGlowBrush"] = new SolidColorBrush(glow);
            Application.Current.Resources["TantifyAccentOnBrush"] = new SolidColorBrush(onAccent);
            Application.Current.Resources["SystemAccentColor"] = accent;
            Application.Current.Resources["TantifyProgressGradient"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(accent, 0),
                    new GradientStop(gradientEnd, 1)
                }
            };

            // Ambient Accent Orb: synchronizes dynamically with chosen accent
            var orbAlpha = (byte)(IsLightMode ? 42 : 56);
            Application.Current.Resources["TantifyOrb1Color"] = Color.FromArgb(orbAlpha, accent.R, accent.G, accent.B);

            // Banner Hero Luminous Gradient Brush (THE ONLY ACCENT TINTED COMPONENT)
            HeroBackgroundBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(IsLightMode ? (byte)44 : (byte)58, accent.R, accent.G, accent.B), 0),
                    new GradientStop(Color.FromArgb(IsLightMode ? (byte)10 : (byte)14, accent.R, accent.G, accent.B), 1)
                }
            };

            // Remove any old gradient overrides so all UI components use clean solid black/white theme brushes
            Application.Current.Resources.Remove("TantifyCardBrush");
            Application.Current.Resources.Remove("TantifyCardHoverBrush");
            Application.Current.Resources.Remove("TantifySidebarBrush");
            Application.Current.Resources.Remove("TantifyPlayerBarBrush");

            if (Application.Current.Styles.OfType<FluentTheme>().FirstOrDefault() is { } fluent)
            {
                if (fluent.Palettes.TryGetValue(ThemeVariant.Dark, out var darkPalette))
                    darkPalette.Accent = accent;
                if (fluent.Palettes.TryGetValue(ThemeVariant.Light, out var lightPalette))
                    lightPalette.Accent = accent;
            }
        }

        if (prefs.ThemeMode == AppThemeMode.Dark && prefs.AmoledBlack)
        {
            Application.Current.Resources["TantifyBgBrush"] = new SolidColorBrush(Colors.Black);
            Application.Current.Resources["TantifySidebarBrush"] = new SolidColorBrush(Color.Parse("#B3000000"));
            Application.Current.Resources["TantifyCardBrush"] = new SolidColorBrush(Color.Parse("#4D080808"));
            Application.Current.Resources["TantifyPlayerBarBrush"] = new SolidColorBrush(Color.Parse("#E0000000"));
        }
        else
        {
            Application.Current.Resources.Remove("TantifyBgBrush");
        }
    }

    private void RebuildHomeFeedHighlights()
    {
        QuickPickTracks.Clear();
        var picks = PlayHistory.Select(t => t.Track)
            .Concat(DownloadedTracks.Select(t => t.Track))
            .Concat(CatalogSections.SelectMany(s => s.RawTracks))
            .GroupBy(t => t.Id)
            .Select(g => g.First())
            .Take(6);

        foreach (var t in picks)
            QuickPickTracks.Add(WrapTrack(t));

        FeaturedTopTracks.Clear();
        var top = CatalogSections.FirstOrDefault()?.RawTracks.Take(5) ?? [];
        foreach (var t in top)
            FeaturedTopTracks.Add(WrapTrack(t));

        OnPropertyChanged(nameof(HasQuickPicks));
        OnPropertyChanged(nameof(HasFeaturedTopTracks));
    }

    private void ApplyPlayerSnapshot(PlayerSnapshot snap)
    {
        _isSeekingInternally = true;
        try
        {
            CurrentTrack = snap.CurrentTrack;
            CurrentSourcedTrack = snap.CurrentSourcedTrack;
            IsPlaying = snap.IsPlaying;
            IsBuffering = snap.IsBuffering;
            IsResolving = snap.IsResolving;
            PositionSeconds = snap.Position.TotalSeconds;
            DurationSeconds = Math.Max(1, snap.Duration.TotalSeconds);
            PositionText = Formatters.FormatDuration(snap.Position);
            DurationText = Formatters.FormatDuration(snap.Duration);
            IsMuted = snap.IsMuted;
            Shuffle = snap.Shuffle;
            RepeatMode = snap.RepeatMode;
            QualityBadge = snap.CurrentSourcedTrack?.QualityBadge ?? string.Empty;
            PlayerError = snap.ErrorMessage;

            if (snap.Queue.Count != QueueItems.Count ||
                !snap.Queue.Select(t => t.Id).SequenceEqual(QueueItems.Select(q => q.Id)))
            {
                ReplaceItems(QueueItems, snap.Queue);
            }

            AvailableStreamOptions.Clear();
            if (snap.CurrentSourcedTrack is not null)
            {
                foreach (var opt in snap.CurrentSourcedTrack.Sources)
                    AvailableStreamOptions.Add(opt);
            }

            UpdateActiveLyricLine(snap.Position);
            RefreshAllTrackStates();

            if (snap.CurrentTrack is not null && snap.CurrentTrack.Id != _lastLyricsTrackId)
            {
                _lastLyricsTrackId = snap.CurrentTrack.Id;
                _ = LoadLyricsAsync(snap.CurrentTrack);
            }
        }
        finally
        {
            _isSeekingInternally = false;
        }
    }

    private async Task LoadLyricsAsync(TantifyTrack track)
    {
        _lyricsCts?.Cancel();
        var cts = new CancellationTokenSource();
        _lyricsCts = cts;

        IsLoadingLyrics = true;
        LyricsStatus = "Fetching lyrics...";
        SyncedLyrics.Clear();
        PlainLyrics = null;

        try
        {
            var data = await _lyricsService.FetchLyricsAsync(track, cts.Token);
            if (cts.IsCancellationRequested) return;

            if (data is null || !data.HasAny)
            {
                LyricsStatus = $"No lyrics found for \"{track.Title}\".";
                return;
            }

            if (data.HasSynced)
            {
                foreach (var line in data.SyncedLines)
                    SyncedLyrics.Add(new LyricLineViewModel(line));
                LyricsStatus = string.Empty;
            }
            else
            {
                PlainLyrics = data.PlainLyrics;
                LyricsStatus = string.Empty;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!cts.IsCancellationRequested) IsLoadingLyrics = false;
        }
    }

    private void UpdateActiveLyricLine(TimeSpan position)
    {
        if (SyncedLyrics.Count == 0) return;
        var activeIdx = 0;
        for (var i = 0; i < SyncedLyrics.Count; i++)
        {
            if (SyncedLyrics[i].Timestamp <= position) activeIdx = i;
            else break;
        }
        if (ActiveLyricIndex != activeIdx)
        {
            ActiveLyricIndex = activeIdx;
            for (var i = 0; i < SyncedLyrics.Count; i++)
                SyncedLyrics[i].IsActive = i == activeIdx;
        }
    }

    private async Task RecordPlayAsync(TantifyTrack track)
    {
        await _db.RecordPlayAsync(track);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var existing = PlayHistory.FirstOrDefault(t => t.Id == track.Id);
            if (existing is not null) PlayHistory.Remove(existing);
            PlayHistory.Insert(0, WrapTrack(track));
            while (PlayHistory.Count > 30) PlayHistory.RemoveAt(PlayHistory.Count - 1);
            OnPropertyChanged(nameof(HasPlayHistory));
        });
    }

    private void SyncFolderCollection()
    {
        LocalFolders.Clear();
        foreach (var f in Preferences.LocalMusicFolders) LocalFolders.Add(f);
    }

    private void ReplaceItems(ObservableCollection<TrackItemViewModel> target, IReadOnlyList<TantifyTrack> source)
    {
        target.Clear();
        foreach (var t in source) target.Add(WrapTrack(t));
    }

    private TrackItemViewModel WrapTrack(TantifyTrack track)
    {
        var vm = new TrackItemViewModel(track);
        ApplyStateToItem(vm);
        return vm;
    }

    private void RefreshAllTrackStates()
    {
        UpdateCurrentTrackFlags();
        foreach (var sec in CatalogSections)
            foreach (var item in sec.Tracks) ApplyStateToItem(item);
        foreach (var item in PlayHistory) ApplyStateToItem(item);
        foreach (var item in SearchOnlineTracks) ApplyStateToItem(item);
        foreach (var item in SearchLocalTracks) ApplyStateToItem(item);
        foreach (var item in HomeSearchResults) ApplyStateToItem(item);
        foreach (var item in LikedTracks) ApplyStateToItem(item);
        foreach (var item in LocalTracks) ApplyStateToItem(item);
        foreach (var item in DownloadedTracks) ApplyStateToItem(item);
        foreach (var item in QueueItems) ApplyStateToItem(item);
        foreach (var pl in Playlists)
            foreach (var item in pl.Tracks) ApplyStateToItem(item);
    }

    private void RefreshDownloadProgress(string trackId, double progress, bool isActive)
    {
        foreach (var item in EnumerateAllItems().Where(i => i.Id == trackId))
        {
            item.IsDownloading = isActive;
            item.DownloadProgress = progress * 100.0;
        }
    }

    private IEnumerable<TrackItemViewModel> EnumerateAllItems()
    {
        foreach (var sec in CatalogSections)
            foreach (var i in sec.Tracks) yield return i;
        foreach (var i in SearchOnlineTracks) yield return i;
        foreach (var i in HomeSearchResults) yield return i;
        foreach (var i in PlayHistory) yield return i;
        foreach (var i in LikedTracks) yield return i;
    }

    private void ApplyStateToItem(TrackItemViewModel item)
    {
        item.IsLiked = LikedTracks.Any(l => l.Id == item.Id);
        item.IsDownloaded = DownloadedTracks.Any(d => d.Id == item.Id) ||
                            item.Track.SourceKind == TrackSourceKind.Downloaded;
        var activeDl = DownloadQueue.FirstOrDefault(d => d.Task.Track.Id == item.Id && d.IsActive);
        item.IsDownloading = activeDl is not null;
        item.DownloadProgress = activeDl?.Progress ?? 0;
        item.IsCurrent = CurrentTrack?.Id == item.Id;
        item.IsPlaying = item.IsCurrent && IsPlaying;
    }

    private void UpdateCurrentTrackFlags()
    {
        var track = CurrentTrack;
        IsCurrentTrackOnline = track?.SourceKind == TrackSourceKind.Online;
        IsCurrentTrackLiked = track is not null && LikedTracks.Any(l => l.Id == track.Id);
        IsCurrentTrackDownloaded = track is not null &&
            (DownloadedTracks.Any(d => d.Id == track.Id) || track.SourceKind == TrackSourceKind.Downloaded);
    }

    public void Dispose()
    {
        _searchCts?.Cancel();
        _homeSearchCts?.Cancel();
        _lyricsCts?.Cancel();
        _player.Dispose();
    }
}

public sealed record RegionOption(string Code, string Name);
public sealed record PreferenceItemOption(string Key, string DisplayName, bool IsSelected);
