using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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
    public static event Action<TantifyTrack?, bool>? PlaybackStateChanged;
    public static Action<string>? ShowToastAction;

    private readonly AppDatabase _db;
    private readonly PluginRegistry _registry;
    private readonly LocalLibraryService _localLibrary;
    private readonly DownloadManagerService _downloadManager;
    private readonly LyricsService _lyricsService;
    private readonly TantifyAudioPlayer _player;
    private readonly IPlatformServices _platform;
    private readonly SemaphoreSlim _localScanLock = new(1, 1);

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _homeSearchCts;
    private CancellationTokenSource? _lyricsCts;
    private string? _lastLyricsTrackId;
    private CancellationTokenSource? _ambientCts;
    private string? _lastAmbientTrackId;
    private CancellationTokenSource? _fxSaveCts;
    private DispatcherTimer? _spatialOrbitTimer;
    private bool _isSpatialOrbitTick;
    private bool _suppressEffectsSync;
    private Color _ambientPrimaryColor = Color.Parse("#9366FF");
    private Color _ambientSecondaryColor = Color.Parse("#4B2D9F");
    private SourcedTrack? _lastSourcedTrack;
    private int _currentQueueOffset;
    private bool _isSeekingInternally;
    private bool _isUserScrubbing;
    private DateTime _lastBackPressUtc = DateTime.MinValue;
    private readonly Stack<int> _homeTabHistory = new();
    private bool _suppressTabHistory;

    public MainViewModel(IPlatformServices? platform = null, AppDatabase? db = null)
    {
        _platform = platform ?? new NullPlatformServices();
        _db = db ?? new AppDatabase();
        _registry = new PluginRegistry();
        _localLibrary = new LocalLibraryService();
        _downloadManager = new DownloadManagerService(_registry);
        _lyricsService = new LyricsService();
        _player = new TantifyAudioPlayer(_registry);
        _player.AutoplaySimilarMusic = true;

        _player.SnapshotChanged += snap =>
        {
            Dispatcher.UIThread.Post(() => ApplyPlayerSnapshot(snap));
        };
        _player.TrackStarted += track =>
        {
            _player.SeedPlayedHistory([track]);
            _ = RecordPlayAsync(track);
        };
        _platform.SystemAccentChanged += OnPlatformSystemAccentChanged;
        RebuildDesktopAmbientBrushes();
    }

    private void OnPlatformSystemAccentChanged(string? _)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (Preferences.SyncAccentWithSystem)
            {
                ApplyTheme(Preferences);
                CustomAccentInput = EffectiveAccentHex;
            }
        });
    }

    public bool IsDesktop => _platform.IsDesktop;
    public IReadOnlyList<IMetadataPlugin> AvailableMetadataPlugins => _registry.MetadataPlugins;
    public IReadOnlyList<IAudioSourcePlugin> AvailableAudioPlugins => _registry.AudioPlugins;
    public IReadOnlyList<AudioQuality> QualityOptions { get; } = Enum.GetValues<AudioQuality>();
    public IReadOnlyList<AppThemeMode> ThemeModes { get; } = Enum.GetValues<AppThemeMode>();
    public IReadOnlyList<string> PresetAccents { get; } =
        ["#9366FF", "#1DB954", "#3B82F6", "#EC4899", "#F59E0B", "#EF4444", "#06B6D4", "#84CC16"];
    public ObservableCollection<AccentOptionItem> AccentOptions { get; } = [];
    public IReadOnlyList<string> QuickSearchTags { get; } =
        ["Lo-fi Beats", "Synthwave", "Acoustic Chill", "Cyberpunk", "Jazzhop", "Deep Focus", "Indie Rock", "Piano"];

    // Navigation & Responsive Layout
    [ObservableProperty] private int _selectedNavIndex;
    [ObservableProperty] private bool _isCompactLayout = OperatingSystem.IsAndroid();
    [ObservableProperty] private bool _isDesktopMiniPlayer;
    [ObservableProperty] private bool _isNowPlayingOpen;
    [ObservableProperty] private bool _isLyricsViewOpen;
    [ObservableProperty] private bool _isSidePanelOpen;
    [ObservableProperty] private int _sidePanelTabIndex = 1; // 0 = Up Next Queue, 1 = Lyrics, 2 = Equalizer & Effects
    [ObservableProperty] private int _nowPlayingMobileTab; // 0 = Player, 1 = Lyrics, 2 = Up Next, 3 = Equalizer & Effects
    [ObservableProperty] private int _libraryTabIndex; // 0 = Playlists, 1 = Liked, 2 = Local, 3 = Downloads
    [ObservableProperty] private string _statusBanner = string.Empty;

    // Preferences
    [ObservableProperty] private UserPreferences _preferences = new();
    [ObservableProperty] private string _pipedInstanceInput = "https://pipedapi.kavin.rocks";
    [ObservableProperty] private string _invidiousInstanceInput = "https://inv.nadeko.net";
    [ObservableProperty] private string _customAccentInput = "#9366FF";
    [ObservableProperty] private IBrush _heroBackgroundBrush = new SolidColorBrush(Color.Parse("#249366FF"));
    [ObservableProperty] private Color _glassTintColor = Color.Parse("#090C12");
    [ObservableProperty] private bool _isLightMode;

    // Desktop YouTube-Style Adaptive Ambient Mode (Now Playing Page)
    [ObservableProperty] private bool _isDesktopAmbientEnabled = true;
    [ObservableProperty] private Bitmap? _ambientBlurredBitmap;
    [ObservableProperty] private IBrush _ambientBaseBrush = new SolidColorBrush(Color.Parse("#0B0A12"));
    [ObservableProperty] private IBrush _ambientPrimaryGlowBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _ambientSecondaryGlowBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _ambientThumbHaloBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _ambientScrimBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _ambientGlassPanelBrush = new SolidColorBrush(Color.Parse("#40101018"));
    [ObservableProperty] private IBrush _ambientGlassBorderBrush = new SolidColorBrush(Color.Parse("#26FFFFFF"));
    [ObservableProperty] private IBrush _ambientQueueCardBrush = new SolidColorBrush(Color.Parse("#18FFFFFF"));

    public double AmbientBlurOpacity => IsDesktop && IsDesktopAmbientEnabled && AmbientBlurredBitmap is not null
        ? (IsLightMode ? 0.30 : 0.54)
        : 0.0;
    public double AmbientGlowOpacity => IsDesktop && IsDesktopAmbientEnabled ? 1.0 : 0.0;
    public string AmbientToggleLabel => IsDesktopAmbientEnabled ? "Ambient On" : "Ambient Off";

    // Realtime Sound Effects (Playback Speed, Reverb, 5-Band Equalizer)
    [ObservableProperty] private double _playbackSpeed = 1.0;
    [ObservableProperty] private bool _keepPitchSynced = true;
    [ObservableProperty] private ReverbPreset _selectedReverbPreset = ReverbPreset.Off;
    [ObservableProperty] private double _reverbWetPercent;
    [ObservableProperty] private double _reverbRoomSizePercent = 72.0;
    [ObservableProperty] private double _reverbDampingPercent = 45.0;
    [ObservableProperty] private bool _equalizerEnabled;
    [ObservableProperty] private string _selectedEqPreset = "Flat";
    [ObservableProperty] private double _band60HzDb;
    [ObservableProperty] private double _band230HzDb;
    [ObservableProperty] private double _band910HzDb;
    [ObservableProperty] private double _band3600HzDb;
    [ObservableProperty] private double _band14000HzDb;
    [ObservableProperty] private double _bassBoostDb;
    [ObservableProperty] private bool _spatialEnabled;
    [ObservableProperty] private double _spatialAzimuthDeg;
    [ObservableProperty] private double _spatialElevationDeg;
    [ObservableProperty] private double _spatialDistanceMeters = 2.4;
    [ObservableProperty] private double _spatialOcclusionPercent;
    [ObservableProperty] private double _spatialClarityPercent = 72.0;
    [ObservableProperty] private double _spatialReflectionsPercent = 45.0;
    [ObservableProperty] private double _spatialReverbPercent = 45.0;
    [ObservableProperty] private SpatialViewPlane _spatialViewPlane = SpatialViewPlane.TopXZ;
    [ObservableProperty] private bool _isSpatialOrbitEnabled;

    public IReadOnlyList<string> EqPresetNames => AudioEffectsSettings.EqualizerPresetNames;
    public IReadOnlyList<ReverbPreset> ReverbPresets => AudioEffectsSettings.ReverbPresets;
    public string PlaybackSpeedText => $"{PlaybackSpeed:0.00}x";
    public string ReverbWetText => $"{Math.Round(ReverbWetPercent)}%";
    public string ReverbRoomSizeText => $"{Math.Round(ReverbRoomSizePercent)}%";
    public string ReverbDampingText => $"{Math.Round(ReverbDampingPercent)}%";
    public string BassBoostText => $"+{BassBoostDb:0.0} dB";
    public string Band60HzText => FormatDb(Band60HzDb);
    public string Band230HzText => FormatDb(Band230HzDb);
    public string Band910HzText => FormatDb(Band910HzDb);
    public string Band3600HzText => FormatDb(Band3600HzDb);
    public string Band14000HzText => FormatDb(Band14000HzDb);
    public string SpatialAzimuthText => $"{Math.Round(SpatialAzimuthDeg):+#;-#;0}°";
    public string SpatialElevationText => $"{Math.Round(SpatialElevationDeg):+#;-#;0}°";
    public string SpatialDistanceText => $"{SpatialDistanceMeters:0.0} m";
    public string SpatialOcclusionText => $"{Math.Round(SpatialOcclusionPercent)}%";
    public string SpatialClarityText => $"{Math.Round(SpatialClarityPercent)}%";
    public string SpatialReflectionsText => $"{Math.Round(SpatialReflectionsPercent)}%";
    public string SpatialReverbText => $"{Math.Round(SpatialReverbPercent)}%";
    public string SpatialCoordsText
    {
        get
        {
            var (x, y, z) = CurrentAudioEffects().GetCartesianCoordinates();
            return $"X {x:+0.00;-0.00;0.00}m   Y {y:+0.00;-0.00;0.00}m   Z {z:+0.00;-0.00;0.00}m";
        }
    }
    public bool IsSpatialTopPlane => SpatialViewPlane == SpatialViewPlane.TopXZ;
    public bool IsSpatialFrontPlane => SpatialViewPlane == SpatialViewPlane.FrontXY;
    public bool IsSpatialSidePlane => SpatialViewPlane == SpatialViewPlane.SideZY;
    public bool IsAnyAudioEffectActive =>
        EqualizerEnabled || BassBoostDb > 0.05 ||
        SpatialEnabled ||
        Math.Abs(PlaybackSpeed - 1.0) > 0.01 ||
        !KeepPitchSynced ||
        (SelectedReverbPreset != ReverbPreset.Off && ReverbWetPercent > 1.0);
    public bool IsReverbOff => SelectedReverbPreset == ReverbPreset.Off;
    public bool IsReverbRoom => SelectedReverbPreset == ReverbPreset.Room;
    public bool IsReverbHall => SelectedReverbPreset == ReverbPreset.Hall;
    public bool IsReverbPlate => SelectedReverbPreset == ReverbPreset.Plate;
    public bool IsReverbCathedral => SelectedReverbPreset == ReverbPreset.Cathedral;
    public bool IsSpeed075 => Math.Abs(PlaybackSpeed - 0.75) < 0.03;
    public bool IsSpeed085 => Math.Abs(PlaybackSpeed - 0.85) < 0.03;
    public bool IsSpeed100 => Math.Abs(PlaybackSpeed - 1.00) < 0.03;
    public bool IsSpeed125 => Math.Abs(PlaybackSpeed - 1.25) < 0.03;
    public bool IsSpeed150 => Math.Abs(PlaybackSpeed - 1.50) < 0.03;

    // Player State
    [ObservableProperty] private TantifyTrack? _currentTrack;
    [ObservableProperty] private SourcedTrack? _currentSourcedTrack;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private bool _isBuffering;
    [ObservableProperty] private bool _isResolving;
    [ObservableProperty] private double _positionSeconds;
    [ObservableProperty] private double _durationSeconds = 1;
    [ObservableProperty] private double _bufferedSeconds;
    [ObservableProperty] private double _bufferedFraction;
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
    [ObservableProperty] private bool _isLoadingCatalog;
    [ObservableProperty] private bool _isRescanningLocal;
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

    // Local Audio Filter Inputs
    [ObservableProperty] private string _localMinDurationInput = "0";
    [ObservableProperty] private string _localMinSizeKbInput = "20";

    // Playlists & Add-to-Playlist Picker
    [ObservableProperty] private string _newPlaylistName = string.Empty;
    [ObservableProperty] private PlaylistViewModel? _selectedPlaylist;
    [ObservableProperty] private TantifyTrack? _playlistPickerTrack;
    [ObservableProperty] private bool _isPlaylistPickerOpen;

    // In-App Folder Browser / Picker Modal
    [ObservableProperty] private bool _isFolderPickerOpen;
    [ObservableProperty] private string _folderPickerCurrentPath = string.Empty;
    [ObservableProperty] private string _folderPickerCustomPath = string.Empty;
    public ObservableCollection<FolderEntryOption> FolderPickerEntries { get; } = [];
    public ObservableCollection<FolderEntryOption> FolderPickerQuickPaths { get; } = [];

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

    [ObservableProperty]
    private AudioStreamOption? _selectedStreamOption;

    public bool HasStreamOptions => AvailableStreamOptions.Count > 0;

    partial void OnSelectedStreamOptionChanged(AudioStreamOption? value)
    {
        if (value is not null && CurrentSourcedTrack is not null && !ReferenceEquals(value, CurrentSourcedTrack.SelectedSource))
        {
            _ = SwitchStreamOptionCommand.ExecuteAsync(value);
        }
    }

    public bool HasCurrentTrack => CurrentTrack is not null;
    public bool HasPlayHistory => PlayHistory.Count > 0;
    public bool HasQuickPicks => QuickPickTracks.Count > 0;
    public bool HasFeaturedTopTracks => FeaturedTopTracks.Count > 0;
    public bool HasDownloadQueue => DownloadQueue.Count > 0;
    public bool ShowQueueTab => SidePanelTabIndex == 0;
    public bool ShowLyricsTab => SidePanelTabIndex == 1;
    public bool ShowEqualizerTab => SidePanelTabIndex == 2;
    public bool IsNowPlayingSongActive => NowPlayingMobileTab == 0;
    public bool IsNowPlayingLyricsActive => NowPlayingMobileTab == 1;
    public bool IsNowPlayingQueueActive => NowPlayingMobileTab == 2;
    public bool IsNowPlayingEffectsActive => NowPlayingMobileTab == 3;
    public bool IsSongCoverViewVisible => !IsCompactLayout || IsNowPlayingSongActive;
    public bool IsMobileLyricsActive => IsCompactLayout && IsNowPlayingLyricsActive;
    public bool IsMobileQueueActive => IsCompactLayout && IsNowPlayingQueueActive;
    public bool IsMobileEffectsActive => IsCompactLayout && IsNowPlayingEffectsActive;
    public bool IsSystemTheme => Preferences.ThemeMode == AppThemeMode.System;
    public bool IsDarkTheme => Preferences.ThemeMode == AppThemeMode.Dark;
    public bool IsLightTheme => Preferences.ThemeMode == AppThemeMode.Light;
    public bool IsSystemAccentSync => Preferences.SyncAccentWithSystem;
    public string EffectiveAccentHex => ResolveEffectiveAccentHex(Preferences);
    public string AccentStatusLabel => Preferences.SyncAccentWithSystem
        ? $"System Sync ({EffectiveAccentHex})"
        : string.Equals(EffectiveAccentHex, "#9366FF", StringComparison.OrdinalIgnoreCase)
            ? "Default (#9366FF)"
            : $"Custom ({EffectiveAccentHex})";
    public bool IsJioSaavnFeed => Preferences.ActiveMetadataPluginId == "jiosaavn";
    public bool IsSpotifyFeed => Preferences.ActiveMetadataPluginId == "spotify";
    public bool IsYouTubeMusicFeed => Preferences.ActiveMetadataPluginId == "youtube-music";
    public string FeedProviderLabel => Preferences.ActiveMetadataPluginId switch
    {
        "jiosaavn" => "Live Feed • JioSaavn",
        "spotify" => "Live Feed • Spotify",
        "youtube-music" => "Live Feed • YouTube Music",
        _ => $"Live Feed • {_registry.GetMetadataPlugin(Preferences.ActiveMetadataPluginId).Name}"
    };
    public bool IsAdaptiveIcon => Preferences.IconPreset == AppIconPreset.Adaptive;
    public bool IsRoundedIcon => Preferences.IconPreset == AppIconPreset.RoundedSquare;
    public bool IsCircleIcon => Preferences.IconPreset == AppIconPreset.Circle;
    public bool IsSquareIcon => Preferences.IconPreset == AppIconPreset.Square;
    public bool IsRoundedOrAdaptiveIcon => Preferences.IconPreset is AppIconPreset.Adaptive or AppIconPreset.RoundedSquare;
    public CornerRadius SplashIconCornerRadius => Preferences.IconPreset switch
    {
        AppIconPreset.Circle => new CornerRadius(52),
        AppIconPreset.Square => new CornerRadius(0),
        _ => new CornerRadius(24)
    };
    public CornerRadius TitleIconCornerRadius => Preferences.IconPreset switch
    {
        AppIconPreset.Circle => new CornerRadius(11),
        AppIconPreset.Square => new CornerRadius(0),
        _ => new CornerRadius(6)
    };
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

    [ObservableProperty]
    private int _homeTabIndex = 0; // 0=Home, 1=Playlists, 2=Downloads, 3=Local, 4=Settings, 5=About

    public bool IsHomeTab => HomeTabIndex == 0;
    public bool IsPlaylistsTab => HomeTabIndex == 1;
    public bool IsDownloadedTab => HomeTabIndex == 2;
    public bool IsLocalFilesTab => HomeTabIndex == 3;
    public bool IsSettingsTab => HomeTabIndex == 4;
    public bool IsAboutTab => HomeTabIndex == 5;
    public bool ShowHomeTopSearch => !IsSettingsTab && !IsAboutTab;
    public string DeveloperName => "Lord Sattu";
    public string DeveloperGitHubUrl => "https://github.com/Lord-Sattu/SoundWeaver";
    public string AppVersionText => "v1.0.1";

    partial void OnHomeTabIndexChanged(int oldValue, int newValue)
    {
        if (!_suppressTabHistory && oldValue != newValue)
        {
            _homeTabHistory.Push(oldValue);
        }

        OnPropertyChanged(nameof(IsHomeTab));
        OnPropertyChanged(nameof(IsPlaylistsTab));
        OnPropertyChanged(nameof(IsDownloadedTab));
        OnPropertyChanged(nameof(IsLocalFilesTab));
        OnPropertyChanged(nameof(IsSettingsTab));
        OnPropertyChanged(nameof(IsAboutTab));
        OnPropertyChanged(nameof(ShowHomeTopSearch));

        if (newValue == 1) LibraryTabIndex = 0;
        else if (newValue == 2) LibraryTabIndex = 3;
        else if (newValue == 3) LibraryTabIndex = 2;
    }

    [RelayCommand]
    private void OpenAboutDeveloper() => SelectHomeTab(5);

    [RelayCommand]
    private void SelectHomeTab(int index)
    {
        SelectedNavIndex = 0;
        if (IsHomeSearchOpen)
        {
            IsHomeSearchOpen = false;
        }
        HomeTabIndex = index;
    }

    [ObservableProperty]
    private bool _isAutoplayEnabled = true;

    [ObservableProperty]
    private bool _isSplashScreenVisible = true;

    [ObservableProperty]
    private bool _isSplashOverlayVisible = true;

    [ObservableProperty]
    private bool _isNowPlayingModalVisible;

    partial void OnIsSplashScreenVisibleChanged(bool value)
    {
        if (value)
        {
            IsSplashOverlayVisible = true;
        }
        else
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(480);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsSplashScreenVisible)
                        IsSplashOverlayVisible = false;
                });
            });
        }
    }

    partial void OnIsAutoplayEnabledChanged(bool value)
    {
        _player.AutoplaySimilarMusic = value;
    }

    public bool IsMainGridVisible => !OperatingSystem.IsAndroid() ? (!IsDesktopMiniPlayer && !IsNowPlayingOpen && !IsLyricsViewOpen) : true;

    partial void OnIsDesktopMiniPlayerChanged(bool value)
    {
        OnPropertyChanged(nameof(IsMainGridVisible));
    }

    partial void OnIsNowPlayingOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsMainGridVisible));
        if (value)
        {
            IsNowPlayingModalVisible = true;
        }
        else
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(320);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsNowPlayingOpen)
                        IsNowPlayingModalVisible = false;
                });
            });
        }
    }

    partial void OnIsLyricsViewOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsMainGridVisible));
    }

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
    public bool IsRepeatOne => RepeatMode == PlaybackRepeatMode.One;

    partial void OnSidePanelTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ShowQueueTab));
        OnPropertyChanged(nameof(ShowLyricsTab));
        OnPropertyChanged(nameof(ShowEqualizerTab));
    }

    public bool IsTrackLoading => IsResolving || IsBuffering;

    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayPauseIcon));
    partial void OnIsBufferingChanged(bool value) => OnPropertyChanged(nameof(IsTrackLoading));
    partial void OnIsResolvingChanged(bool value) => OnPropertyChanged(nameof(IsTrackLoading));
    partial void OnRepeatModeChanged(PlaybackRepeatMode value)
    {
        OnPropertyChanged(nameof(RepeatLabel));
        OnPropertyChanged(nameof(IsRepeatActive));
        OnPropertyChanged(nameof(IsRepeatOne));
    }
    partial void OnPreferencesChanged(UserPreferences value)
    {
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsSystemAccentSync));
        OnPropertyChanged(nameof(EffectiveAccentHex));
        OnPropertyChanged(nameof(AccentStatusLabel));
        OnPropertyChanged(nameof(IsJioSaavnFeed));
        OnPropertyChanged(nameof(IsSpotifyFeed));
        OnPropertyChanged(nameof(IsYouTubeMusicFeed));
        OnPropertyChanged(nameof(FeedProviderLabel));
        RefreshPersonalizationOptions();
    }
    partial void OnCurrentTrackChanged(TantifyTrack? value)
    {
        OnPropertyChanged(nameof(HasCurrentTrack));
        OnPropertyChanged(nameof(CurrentAlbumUpperLabel));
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
        try
        {
            Preferences = await _db.LoadPreferencesAsync();
            if (string.IsNullOrWhiteSpace(Preferences.AccentColorHex))
            {
                Preferences = Preferences with { AccentColorHex = "#9366FF" };
                await _db.SavePreferencesAsync(Preferences);
            }
        }
        catch { }

        try
        {
            PipedInstanceInput = Preferences.PipedInstanceUrl;
            InvidiousInstanceInput = Preferences.InvidiousInstanceUrl;
            CustomAccentInput = ResolveEffectiveAccentHex(Preferences);
            LocalMinDurationInput = Preferences.MinLocalAudioDurationSeconds.ToString();
            LocalMinSizeKbInput = Preferences.MinLocalAudioSizeKb.ToString();
            Volume = Preferences.Volume;
            _registry.UpdatePipedInstance(Preferences.PipedInstanceUrl);
            _registry.UpdateInvidiousInstance(Preferences.InvidiousInstanceUrl);
            _registry.UpdatePersonalization(Preferences.CountryCode, Preferences.SelectedLanguages, Preferences.SelectedGenres);
            ApplyTheme(Preferences);
            if (_platform.IsDesktop)
                _platform.ApplyAppIconPreset(Preferences.IconPreset);
            LoadAudioEffectsFromPreferences(Preferences.AudioEffects ?? new AudioEffectsSettings());
            SyncFolderCollection();
            RefreshPersonalizationOptions();

            await LoadLibraryDataAsync(includeSharedDiscovery: false);
            PushPlayerConfig();
            Dispatcher.UIThread.Post(() => IsSplashScreenVisible = false);

            _ = SyncSharedDownloadsInBackgroundAsync();
            _ = LoadHomeCatalogAsync();
            _player.WarmupEngineInBackground();
        }
        catch { }
        finally
        {
            Dispatcher.UIThread.Post(() => IsSplashScreenVisible = false);
        }
    }

    private async Task LoadLibraryDataAsync(bool includeSharedDiscovery = true)
    {
        var liked = await _db.GetLikedTracksAsync();
        var history = await _db.GetPlayHistoryAsync();
        var downloaded = await _db.GetDownloadedTracksAsync();
        var local = await _db.GetLocalTracksAsync();
        var playlists = await _db.GetPlaylistsAsync();

        _player.SeedPlayedHistory(history);

        if (includeSharedDiscovery)
        {
            downloaded = await MergeSharedDownloadsIntoListAsync(downloaded);
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var activeDownloading = DownloadedTracks.Where(d => d.IsDownloading).ToList();
            ReplaceItems(LikedTracks, liked);
            ReplaceItems(PlayHistory, history);
            ReplaceItems(DownloadedTracks, downloaded);
            for (var i = activeDownloading.Count - 1; i >= 0; i--)
            {
                var activeItem = activeDownloading[i];
                if (!DownloadedTracks.Any(d => d.Id == activeItem.Id))
                    DownloadedTracks.Insert(0, activeItem);
            }
            ReplaceItems(LocalTracks, local);

            Playlists.Clear();
            Playlists.Add(BuildFavouritePlaylistViewModel());
            foreach (var pl in playlists)
                Playlists.Add(new PlaylistViewModel(pl, pl.Tracks.Select(WrapTrack).ToList()));

            OnPropertyChanged(nameof(HasPlayHistory));
            RefreshAllTrackStates();
            RebuildHomeFeedHighlights();
            IsSplashScreenVisible = false;
        });

        // Only auto-scan on startup if user has specified folders and no local tracks are cached yet.
        if (Preferences.LocalMusicFolders.Count > 0 && local.Count == 0 && !Preferences.HasCompletedInitialLocalScan)
        {
            Dispatcher.UIThread.Post(() => _ = RescanLocalAsync());
        }
    }

    private async Task<IReadOnlyList<TantifyTrack>> MergeSharedDownloadsIntoListAsync(IReadOnlyList<TantifyTrack> existing)
    {
        try
        {
            var shared = await _platform.DiscoverSharedDownloadsAsync();
            if (shared.Count > 0)
            {
                var knownPaths = new HashSet<string>(
                    existing.Where(d => !string.IsNullOrWhiteSpace(d.LocalPath)).Select(d => d.LocalPath!),
                    StringComparer.OrdinalIgnoreCase);
                var merged = existing.ToList();
                foreach (var item in shared)
                {
                    if (!string.IsNullOrWhiteSpace(item.LocalPath) && knownPaths.Add(item.LocalPath))
                    {
                        await _db.SaveDownloadedTrackAsync(item);
                        merged.Add(item);
                    }
                }
                return merged;
            }
        }
        catch { }

        return existing;
    }

    private async Task SyncSharedDownloadsInBackgroundAsync()
    {
        try
        {
            var current = await _db.GetDownloadedTracksAsync();
            var merged = await MergeSharedDownloadsIntoListAsync(current);
            if (merged.Count == current.Count) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var activeDownloading = DownloadedTracks.Where(d => d.IsDownloading).ToList();
                ReplaceItems(DownloadedTracks, merged);
                for (var i = activeDownloading.Count - 1; i >= 0; i--)
                {
                    var activeItem = activeDownloading[i];
                    if (!DownloadedTracks.Any(d => d.Id == activeItem.Id))
                        DownloadedTracks.Insert(0, activeItem);
                }
                RefreshAllTrackStates();
                RebuildHomeFeedHighlights();
                PushPlayerConfig();
            });
        }
        catch { }
    }

    public async Task EnsureInitialLocalScanIfEmptyAsync()
    {
        if (Preferences.LocalMusicFolders.Count > 0 && LocalTracks.Count == 0 && !Preferences.HasCompletedInitialLocalScan)
        {
            await RescanLocalAsync();
        }
    }

    private int _homeRefreshCount;

    [RelayCommand]
    public async Task RefreshHomeCatalogAsync()
    {
        _homeRefreshCount++;
        _registry.ClearCache();
        await LoadHomeCatalogAsync(forceRefresh: true);
        ShowToastAction?.Invoke("Home feed refreshed");
    }

    public async Task LoadHomeCatalogAsync(bool forceRefresh = false)
    {
        var cacheKey = $"catalog_{Preferences.ActiveMetadataPluginId}_{Preferences.CountryCode}";
        CatalogError = null;

        if (!forceRefresh)
        {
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
        }
        else
        {
            IsLoadingCatalog = true;
        }

        // 2. Fetch fresh catalog in background without blocking UI
        try
        {
            var plugin = _registry.GetMetadataPlugin(Preferences.ActiveMetadataPluginId);
            var rawSections = await plugin.GetHomeSectionsAsync(Preferences.CountryCode);
            var sections = rawSections.ToList();

            // Inject personalized "Recommended For You" section from PlayHistory & LikedTracks
            try
            {
                var seedPool = PlayHistory.Select(t => t.Track)
                    .Concat(LikedTracks.Select(t => t.Track))
                    .Where(t => !string.IsNullOrWhiteSpace(t.Title))
                    .ToList();

                if (seedPool.Count > 0)
                {
                    var seed = seedPool[_homeRefreshCount % Math.Min(seedPool.Count, 5)];
                    var recs = await _registry.GetSimilarTracksAsync(seed, Preferences.ActiveMetadataPluginId, 10);
                    if (recs.Count > 0)
                    {
                        sections.Insert(0, new CatalogSection(
                            "for-you-mix",
                            $"Because You Played {seed.Title}",
                            recs,
                            "Tailored genre & artist recommendations"));
                    }
                }
            }
            catch { }

            if (sections.Count > 0)
            {
                await _db.SaveCachedCatalogAsync(cacheKey, sections);

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    // Skip rebuilding only when every section and every track ID matches cleanly
                    if (!forceRefresh && CatalogSections.Count == sections.Count)
                    {
                        bool identical = true;
                        for (int i = 0; i < sections.Count; i++)
                        {
                            var a = CatalogSections[i];
                            var b = sections[i];
                            if (a.Id != b.Id ||
                                !a.Tracks.Select(t => t.Id).SequenceEqual(b.Tracks.Select(t => t.Id)))
                            {
                                identical = false;
                                break;
                            }
                        }
                        if (identical) return;
                    }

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
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (CatalogSections.Count == 0)
                    CatalogError = ex.Message;
            });
        }
        finally
        {
            Dispatcher.UIThread.Post(() => IsLoadingCatalog = false);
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
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length < 2)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (string.IsNullOrEmpty(trimmed))
                {
                    HomeSearchResults.Clear();
                    IsHomeSearching = false;
                    IsHomeSearchOpen = false;
                    OnPropertyChanged(nameof(HasHomeSearchResults));
                    OnPropertyChanged(nameof(ShowHomeSearchEmpty));
                    OnPropertyChanged(nameof(HomeSearchResultsCountDisplay));
                }
            });
            return;
        }

        try
        {
            await Task.Delay(650, cts.Token);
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

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayTrack(TrackItemViewModel? item)
        => item is null ? Task.CompletedTask : _player.PlaySingleAsync(item.Track);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlaySection(CatalogSectionViewModel? section)
        => section is null ? Task.CompletedTask : _player.PlayTracksAsync(section.RawTracks);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayAllLocal()
        => _player.PlayTracksAsync(LocalTracks.Select(t => t.Track).ToList());

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayAllLiked()
        => _player.PlayTracksAsync(LikedTracks.Select(t => t.Track).ToList());

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayAllDownloads()
        => _player.PlayTracksAsync(DownloadedTracks.Select(t => t.Track).ToList());

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayPlaylist(PlaylistViewModel? playlist)
        => playlist is null ? Task.CompletedTask : _player.PlayTracksAsync(playlist.RawTracks);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task JumpToQueueIndex(TrackItemViewModel? item)
    {
        if (item is null) return Task.CompletedTask;
        var relIdx = QueueItems.IndexOf(item);
        if (relIdx < 0) return Task.CompletedTask;
        var targetIdx = _currentQueueOffset + relIdx;
        return targetIdx < _player.Snapshot.Queue.Count ? _player.JumpToQueueIndexAsync(targetIdx) : Task.CompletedTask;
    }

    [RelayCommand]
    private void RemoveFromQueue(TrackItemViewModel? item)
    {
        if (item is null) return;
        var relIdx = QueueItems.IndexOf(item);
        if (relIdx < 0) return;
        var targetIdx = _currentQueueOffset + relIdx;
        if (targetIdx < _player.Snapshot.Queue.Count) _player.RemoveFromQueue(targetIdx);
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
    private void ToggleShuffle()
    {
        _player.ToggleShuffle();
        ShowToastAction?.Invoke(_player.Snapshot.Shuffle ? "Shuffle: On" : "Shuffle: Off");
    }

    [RelayCommand]
    private void CycleRepeat()
    {
        _player.CycleRepeatMode();
        var label = _player.Snapshot.RepeatMode switch
        {
            PlaybackRepeatMode.All => "Loop: All",
            PlaybackRepeatMode.One => "Loop: Current Song",
            _ => "Loop: Off"
        };
        ShowToastAction?.Invoke(label);
    }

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
        _registry.ClearCache();
        await UpdatePreferencesAsync(p => p with { CountryCode = code.Trim().ToLowerInvariant() });
        await LoadHomeCatalogAsync(forceRefresh: true);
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
        _registry.ClearCache();
        await LoadHomeCatalogAsync(forceRefresh: true);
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
        _registry.ClearCache();
        await LoadHomeCatalogAsync(forceRefresh: true);
    }

    partial void OnNowPlayingMobileTabChanged(int value)
    {
        OnPropertyChanged(nameof(IsNowPlayingSongActive));
        OnPropertyChanged(nameof(IsNowPlayingLyricsActive));
        OnPropertyChanged(nameof(IsNowPlayingQueueActive));
        OnPropertyChanged(nameof(IsNowPlayingEffectsActive));
        OnPropertyChanged(nameof(IsSongCoverViewVisible));
        OnPropertyChanged(nameof(IsMobileLyricsActive));
        OnPropertyChanged(nameof(IsMobileQueueActive));
        OnPropertyChanged(nameof(IsMobileEffectsActive));
    }

    partial void OnIsCompactLayoutChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSongCoverViewVisible));
        OnPropertyChanged(nameof(IsMobileLyricsActive));
        OnPropertyChanged(nameof(IsMobileQueueActive));
        OnPropertyChanged(nameof(IsMobileEffectsActive));
    }

    [RelayCommand]
    private void SelectNowPlayingMobileTab(int tab) => NowPlayingMobileTab = tab;

    [RelayCommand]
    private void OpenEqualizerInNowPlaying()
    {
        SidePanelTabIndex = 2;
        NowPlayingMobileTab = 3;
        ShowNowPlayingOverlay();
    }

    [RelayCommand]
    private void OpenNowPlaying()
    {
        ShowNowPlayingOverlay();
    }

    [RelayCommand]
    private void CloseNowPlaying() => IsNowPlayingOpen = false;

    [RelayCommand]
    private void ToggleLyricsView()
    {
        SidePanelTabIndex = 1;
        NowPlayingMobileTab = 1;
        ShowNowPlayingOverlay();
    }

    private void ShowNowPlayingOverlay()
    {
        if (IsNowPlayingOpen) return;
        IsNowPlayingModalVisible = true;
        Dispatcher.UIThread.Post(() => IsNowPlayingOpen = true, DispatcherPriority.Loaded);
    }

    [RelayCommand]
    private void OpenLyricsView()
    {
        IsNowPlayingOpen = true;
        SidePanelTabIndex = 1;
        NowPlayingMobileTab = 1;
    }

    [RelayCommand]
    private void CloseLyricsView() => IsNowPlayingOpen = false;

    [RelayCommand]
    private void BackToMusic()
    {
        SelectedNavIndex = 0;
        IsNowPlayingOpen = false;
        IsLyricsViewOpen = false;
    }

    [RelayCommand]
    private void SelectNav(object? parameter)
    {
        int index = 0;
        if (parameter is int i) index = i;
        else if (parameter is string s && int.TryParse(s, out var parsed)) index = parsed;
        else if (parameter is not null)
        {
            try { index = Convert.ToInt32(parameter); } catch { }
        }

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

    public void BeginScrub(double seconds)
    {
        _isUserScrubbing = true;
        UpdateScrub(seconds);
    }

    public void UpdateScrub(double seconds)
    {
        if (!_isUserScrubbing) return;
        var clamped = Math.Clamp(seconds, 0.0, Math.Max(1.0, DurationSeconds));
        _isSeekingInternally = true;
        try
        {
            PositionSeconds = clamped;
            PositionText = Formatters.FormatDuration(TimeSpan.FromSeconds(clamped));
        }
        finally
        {
            _isSeekingInternally = false;
        }
    }

    public void CommitScrub(double seconds)
    {
        var clamped = Math.Clamp(seconds, 0.0, Math.Max(1.0, DurationSeconds));
        _isUserScrubbing = false;
        _isSeekingInternally = true;
        try
        {
            PositionSeconds = clamped;
            PositionText = Formatters.FormatDuration(TimeSpan.FromSeconds(clamped));
        }
        finally
        {
            _isSeekingInternally = false;
        }
        _player.Seek(TimeSpan.FromSeconds(clamped));
    }

    public void CancelScrub() => _isUserScrubbing = false;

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
        SyncFavouritePlaylist();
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
        if (CurrentTrack is null) return;
        if (IsCurrentTrackDownloaded)
        {
            ShowToastAction?.Invoke("Already saved for offline playback");
            return;
        }
        ShowToastAction?.Invoke($"Downloading \"{CurrentTrack.Title}\"...");
        await EnqueueDownloadTrackAsync(CurrentTrack);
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

        // Show downloading song directly in the single unified Downloads list
        if (!DownloadedTracks.Any(d => d.Id == track.Id))
        {
            var pendingRow = new TrackItemViewModel(track)
            {
                IsDownloading = true,
                DownloadProgress = 2
            };
            DownloadedTracks.Insert(0, pendingRow);
        }

        OnPropertyChanged(nameof(HasDownloadQueue));
        RefreshAllTrackStates();

        await RunDownloadAsync(vm, task);
    }

    [RelayCommand]
    private async Task ReloadLibraryDataAsync()
    {
        await LoadLibraryDataAsync();
        PushPlayerConfig();
    }

    [RelayCommand]
    private async Task SyncSharedDownloadsAndRefreshAsync()
    {
        await LoadLibraryDataAsync();
        PushPlayerConfig();
    }

    [RelayCommand]
    private async Task ShareTrackAsync(TrackItemViewModel? item)
    {
        if (item is null) return;
        await _platform.ShareTrackAsync(item.Track);
        if (IsDesktop)
            ShowToastAction?.Invoke("Copied share text to clipboard");
    }

    [RelayCommand]
    private async Task DeleteTrackAsync(TrackItemViewModel? item)
    {
        if (item is null) return;

        var removed = false;
        var path = item.Track.LocalPath;

        if (!string.IsNullOrWhiteSpace(path))
        {
            removed = await _platform.DeleteLocalAudioFileAsync(path);
        }

        // Remove matching records from Downloads and/or Local library
        var dlMatches = DownloadedTracks.Where(d =>
            d.Id == item.Id || (!string.IsNullOrWhiteSpace(path) && string.Equals(d.Track.LocalPath, path, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        foreach (var dl in dlMatches)
        {
            await _db.RemoveDownloadedTrackAsync(dl.Id);
            DownloadedTracks.Remove(dl);
            removed = true;
        }

        var localMatches = LocalTracks.Where(l =>
            l.Id == item.Id || (!string.IsNullOrWhiteSpace(path) && string.Equals(l.Track.LocalPath, path, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (localMatches.Count > 0)
        {
            foreach (var loc in localMatches) LocalTracks.Remove(loc);
            await _db.ReplaceLocalTracksAsync(LocalTracks.Select(l => l.Track).ToList());
            removed = true;
        }

        PushPlayerConfig();
        RefreshAllTrackStates();
        RebuildHomeFeedHighlights();
        ShowToastAction?.Invoke(removed ? $"Deleted \"{item.Title}\"" : "Unable to delete this track");
    }

    [RelayCommand]
    private Task SetLocalFilterPresetAsync(string? preset)
    {
        if (string.IsNullOrWhiteSpace(preset)) return Task.CompletedTask;
        var parts = preset.Split(',');
        if (parts.Length >= 2)
        {
            LocalMinDurationInput = parts[0].Trim();
            LocalMinSizeKbInput = parts[1].Trim();
        }
        return ApplyLocalFiltersAsync();
    }

    [RelayCommand]
    private async Task ApplyLocalFiltersAsync()
    {
        var minDur = int.TryParse(LocalMinDurationInput.Trim(), out var d) ? Math.Max(0, d) : 0;
        var minKb = int.TryParse(LocalMinSizeKbInput.Trim(), out var k) ? Math.Max(0, k) : 0;
        LocalMinDurationInput = minDur.ToString();
        LocalMinSizeKbInput = minKb.ToString();

        await UpdatePreferencesAsync(p => p with
        {
            MinLocalAudioDurationSeconds = minDur,
            MinLocalAudioSizeKb = minKb
        });
        await RescanLocalAsync();
        ShowToastAction?.Invoke($"Filtered: >={minDur}s, >={minKb}KB ({LocalTracks.Count} tracks)");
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
                },
                saveToSharedFolder: _platform.SaveDownloadToSharedFolderAsync);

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
                RemovePendingDownloadRow(task.Track.Id);
                RefreshAllTrackStates();
                ShowToastAction?.Invoke($"Cancelled \"{task.Track.Title}\"");
            });
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                vm.Update(task with { Status = DownloadStatus.Failed, ErrorMessage = ex.Message });
                RemovePendingDownloadRow(task.Track.Id);
                RefreshAllTrackStates();
                ShowToastAction?.Invoke($"Download failed: {ex.Message}");
            });
        }
    }

    private void RemovePendingDownloadRow(string trackId)
    {
        var pending = DownloadedTracks.FirstOrDefault(d =>
            d.Id == trackId && d.Track.SourceKind != TrackSourceKind.Downloaded);
        if (pending is not null)
            DownloadedTracks.Remove(pending);
    }

    [RelayCommand]
    private void CancelTrackDownload(TrackItemViewModel? item)
    {
        if (item is null) return;
        var active = DownloadQueue.FirstOrDefault(d => d.Task.Track.Id == item.Id && d.IsActive);
        if (active is not null)
            _downloadManager.Cancel(active.Id);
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
        await _platform.DeleteLocalAudioFileAsync(item.Track.LocalPath);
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
        if (vm is null || vm.IsSystemFavourite) return;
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
        if (playlist.IsSystemFavourite)
        {
            if (!LikedTracks.Any(t => t.Id == PlaylistPickerTrack.Id))
                await ToggleLikeTrackAsync(PlaylistPickerTrack);
            ClosePlaylistPicker();
            return;
        }
        await _db.AddTrackToPlaylistAsync(playlist.Id, PlaylistPickerTrack);
        await ReloadPlaylistsAsync();
        ClosePlaylistPicker();
    }

    [RelayCommand]
    private async Task RemoveTrackFromSelectedPlaylist(TrackItemViewModel? item)
    {
        if (SelectedPlaylist is null || item is null) return;
        if (SelectedPlaylist.IsSystemFavourite)
        {
            await ToggleLikeTrackAsync(item.Track);
            return;
        }
        await _db.RemoveTrackFromPlaylistAsync(SelectedPlaylist.Id, item.Id);
        await ReloadPlaylistsAsync();
    }

    private PlaylistViewModel BuildFavouritePlaylistViewModel()
    {
        var favTracks = LikedTracks.Select(t => WrapTrack(t.Track)).ToList();
        var pl = new TantifyPlaylist
        {
            Id = PlaylistViewModel.FavouritePlaylistId,
            Name = "Favourite",
            Description = "All your liked songs",
            Tracks = LikedTracks.Select(t => t.Track).ToList()
        };
        return new PlaylistViewModel(pl, favTracks);
    }

    private void SyncFavouritePlaylist()
    {
        var wasFavSelected = SelectedPlaylist?.IsSystemFavourite == true;
        var favVm = BuildFavouritePlaylistViewModel();
        if (Playlists.Count > 0 && Playlists[0].IsSystemFavourite)
            Playlists[0] = favVm;
        else
            Playlists.Insert(0, favVm);

        if (wasFavSelected)
            SelectedPlaylist = favVm;
    }

    private async Task ReloadPlaylistsAsync()
    {
        var selectedId = SelectedPlaylist?.Id;
        var list = await _db.GetPlaylistsAsync();
        Playlists.Clear();
        var favVm = BuildFavouritePlaylistViewModel();
        Playlists.Add(favVm);
        if (selectedId == favVm.Id) SelectedPlaylist = favVm;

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
        if (!await _localScanLock.WaitAsync(0))
            return;

        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsRescanningLocal = true);
            var tracks = await _localLibrary.ScanFoldersAsync(
                Preferences.LocalMusicFolders,
                Preferences.MinLocalAudioDurationSeconds,
                Preferences.MinLocalAudioSizeKb);
            await _db.ReplaceLocalTracksAsync(tracks);

            if (!Preferences.HasCompletedInitialLocalScan)
            {
                await UpdatePreferencesAsync(p => p with { HasCompletedInitialLocalScan = true });
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ReplaceItems(LocalTracks, tracks);
                RefreshAllTrackStates();
                RebuildHomeFeedHighlights();
            });
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsRescanningLocal = false);
            _localScanLock.Release();
        }
    }

    [RelayCommand]
    private async Task AddLocalFolderAsync()
    {
        if (IsDesktop)
        {
            var dir = await _platform.PickFolderAsync("Select Local Music Folder");
            await TryCommitLocalFolderAsync(dir);
            return;
        }

        OpenInAppFolderPicker();
    }

    public void OpenInAppFolderPicker(string? initialPath = null)
    {
        var candidates = new[]
        {
            "/storage/emulated/0",
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.Personal),
            AppContext.BaseDirectory
        };

        var root = initialPath;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            root = candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p)) ?? "/";

        PopulateQuickFolderSuggestions();
        LoadFolderPickerDirectory(root);
        FolderPickerCustomPath = string.Empty;
        IsFolderPickerOpen = true;
    }

    private void PopulateQuickFolderSuggestions()
    {
        FolderPickerQuickPaths.Clear();
        var storageRoot = Directory.Exists("/storage/emulated/0")
            ? "/storage/emulated/0"
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var knownNames = new[] { "Music", "Download", "Downloads", "Audio", "Recordings", "Podcasts", "Songs" };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in knownNames)
        {
            var full = Path.Combine(storageRoot, name);
            if (Directory.Exists(full) && seen.Add(full))
            {
                FolderPickerQuickPaths.Add(new FolderEntryOption(name, full, false));
            }
        }
    }

    private void LoadFolderPickerDirectory(string path)
    {
        FolderPickerCurrentPath = path;
        FolderPickerEntries.Clear();

        try
        {
            var parent = Directory.GetParent(path);
            if (parent is not null && !string.Equals(path, "/storage/emulated/0", StringComparison.OrdinalIgnoreCase))
            {
                FolderPickerEntries.Add(new FolderEntryOption(".. (Up one folder)", parent.FullName, true));
            }

            foreach (var dir in Directory.EnumerateDirectories(path)
                         .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.')) continue;
                if (name.Equals("Android", StringComparison.OrdinalIgnoreCase)) continue;
                FolderPickerEntries.Add(new FolderEntryOption(name, dir, false));
            }
        }
        catch { }
    }

    [RelayCommand]
    private void CloseFolderPicker() => IsFolderPickerOpen = false;

    [RelayCommand]
    private void NavigateFolderPicker(FolderEntryOption? entry)
    {
        if (entry is not null && Directory.Exists(entry.FullPath))
            LoadFolderPickerDirectory(entry.FullPath);
    }

    [RelayCommand]
    private async Task SelectFolderEntryAsync(FolderEntryOption? entry)
    {
        if (entry is null) return;
        IsFolderPickerOpen = false;
        await TryCommitLocalFolderAsync(entry.FullPath);
    }

    [RelayCommand]
    private async Task AddCurrentFolderPickerPathAsync()
    {
        var path = string.IsNullOrWhiteSpace(FolderPickerCustomPath)
            ? FolderPickerCurrentPath
            : FolderPickerCustomPath.Trim();

        IsFolderPickerOpen = false;
        await TryCommitLocalFolderAsync(path);
    }

    [RelayCommand]
    private async Task UseSystemFolderPickerAsync()
    {
        IsFolderPickerOpen = false;
        var dir = await _platform.PickFolderAsync("Select Local Music Folder");
        if (dir == "__SYSTEM_PICKER_UNAVAILABLE__")
        {
            ShowToastAction?.Invoke("System folder picker unavailable here — pick from folder list");
            OpenInAppFolderPicker();
            return;
        }
        await TryCommitLocalFolderAsync(dir);
    }

    private async Task TryCommitLocalFolderAsync(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || dir == "__SYSTEM_PICKER_UNAVAILABLE__")
            return;

        if (!Directory.Exists(dir))
        {
            ShowToastAction?.Invoke($"Folder not accessible: {dir}");
            return;
        }

        if (Preferences.LocalMusicFolders.Contains(dir, StringComparer.OrdinalIgnoreCase))
        {
            ShowToastAction?.Invoke("Folder already added");
            return;
        }

        await UpdatePreferencesAsync(p => p with
        {
            LocalMusicFolders = p.LocalMusicFolders.Append(dir).ToList()
        });
        SyncFolderCollection();
        ShowToastAction?.Invoke($"Added {Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, '/'))}, scanning...");
        await RescanLocalAsync();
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
        if (dir == "__SYSTEM_PICKER_UNAVAILABLE__")
        {
            ShowToastAction?.Invoke("System folder picker unavailable on this device");
            return;
        }
        if (!string.IsNullOrWhiteSpace(dir))
            await UpdatePreferencesAsync(p => p with { DownloadDirectory = dir });
    }

    // Settings Commands
    [RelayCommand]
    private Task SetThemeMode(AppThemeMode mode)
        => UpdatePreferencesAsync(p => p with { ThemeMode = mode });

    [RelayCommand]
    private async Task SetIconPreset(AppIconPreset preset)
    {
        await UpdatePreferencesAsync(p => p with { IconPreset = preset });
        _platform.ApplyAppIconPreset(preset);
        ShowToastAction?.Invoke($"App icon preset: {preset}");
    }

    [RelayCommand]
    private Task ToggleTheme()
        => UpdatePreferencesAsync(p => p with
        {
            ThemeMode = p.ThemeMode == AppThemeMode.Light
                ? AppThemeMode.Dark
                : AppThemeMode.Light
        });

    [RelayCommand]
    private async Task SetAccentColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        var normalized = NormalizeAccentHex(hex);
        if (normalized is null) return;
        CustomAccentInput = normalized;
        await UpdatePreferencesAsync(p => p with { SyncAccentWithSystem = false, AccentColorHex = normalized });
    }

    [RelayCommand]
    private async Task ApplyCustomAccent()
    {
        var normalized = NormalizeAccentHex(CustomAccentInput);
        if (normalized is null)
        {
            ShowToastAction?.Invoke("Enter a valid hex color (e.g. #9366FF)");
            return;
        }
        CustomAccentInput = normalized;
        await UpdatePreferencesAsync(p => p with { SyncAccentWithSystem = false, AccentColorHex = normalized });
    }

    [RelayCommand]
    private Task ResetDefaultAccent()
    {
        CustomAccentInput = "#9366FF";
        return UpdatePreferencesAsync(p => p with { SyncAccentWithSystem = false, AccentColorHex = "#9366FF" });
    }

    public async Task SetSystemAccentSyncAsync(bool sync)
    {
        await UpdatePreferencesAsync(p => p with { SyncAccentWithSystem = sync });
        CustomAccentInput = ResolveEffectiveAccentHex(Preferences);
    }

    [RelayCommand]
    private Task ToggleSystemAccentSync()
        => SetSystemAccentSyncAsync(!Preferences.SyncAccentWithSystem);

    private static string? NormalizeAccentHex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (!trimmed.StartsWith('#')) trimmed = "#" + trimmed;
        return Color.TryParse(trimmed, out var c) ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : null;
    }

    private string ResolveEffectiveAccentHex(UserPreferences prefs)
    {
        if (prefs.SyncAccentWithSystem)
        {
            var sysHex = _platform.GetSystemAccentHex();
            if (!string.IsNullOrWhiteSpace(sysHex) && Color.TryParse(sysHex, out _))
                return sysHex;
        }
        return !string.IsNullOrWhiteSpace(prefs.AccentColorHex) && Color.TryParse(prefs.AccentColorHex, out _)
            ? prefs.AccentColorHex
            : "#9366FF";
    }

    [RelayCommand]
    private Task SelectMetadataFeed(string pluginId)
        => string.Equals(Preferences.ActiveMetadataPluginId, pluginId, StringComparison.Ordinal)
            ? RefreshHomeCatalogAsync()
            : SetMetadataPluginAsync(pluginId);

    [RelayCommand]
    private Task SavePipedUrl()
        => UpdatePreferencesAsync(p => p with { PipedInstanceUrl = PipedInstanceInput.Trim() });

    [RelayCommand]
    private Task SaveInvidiousUrl()
        => UpdatePreferencesAsync(p => p with { InvidiousInstanceUrl = InvidiousInstanceInput.Trim() });

    public async Task SetMetadataPluginAsync(string pluginId)
    {
        _registry.ClearCache();
        CatalogSections.Clear();
        QuickPickTracks.Clear();
        await UpdatePreferencesAsync(p => p with { ActiveMetadataPluginId = pluginId });
        await LoadHomeCatalogAsync(forceRefresh: true);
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

    [RelayCommand]
    private void ToggleDesktopMiniPlayer()
    {
        if (!IsDesktop) return;
        var next = !IsDesktopMiniPlayer;
        if (next)
        {
            IsNowPlayingOpen = false;
            IsNowPlayingModalVisible = false;
            IsLyricsViewOpen = false;
        }
        IsDesktopMiniPlayer = next;
        _platform.SetMiniPlayerMode(next);
    }

    [RelayCommand]
    private void ExpandFromMiniPlayer()
    {
        if (!IsDesktop) return;
        IsDesktopMiniPlayer = false;
        _platform.SetMiniPlayerMode(false);
    }

    // Window Controls (Windows Desktop)
    [RelayCommand] private void MinimizeWindow() => _platform.MinimizeWindow();
    [RelayCommand] private void ToggleMaximizeWindow() => _platform.ToggleMaximizeWindow();
    [RelayCommand] private void CloseWindow() => _platform.CloseWindow();

    private async Task UpdatePreferencesAsync(Func<UserPreferences, UserPreferences> transform)
    {
        UserPreferences updated = Preferences;
        if (Dispatcher.UIThread.CheckAccess())
        {
            updated = transform(Preferences);
            Preferences = updated;
            _registry.UpdatePipedInstance(updated.PipedInstanceUrl);
            _registry.UpdateInvidiousInstance(updated.InvidiousInstanceUrl);
            _registry.UpdatePersonalization(updated.CountryCode, updated.SelectedLanguages, updated.SelectedGenres);
            ApplyTheme(updated);
            PushPlayerConfig();
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                updated = transform(Preferences);
                Preferences = updated;
                _registry.UpdatePipedInstance(updated.PipedInstanceUrl);
                _registry.UpdateInvidiousInstance(updated.InvidiousInstanceUrl);
                _registry.UpdatePersonalization(updated.CountryCode, updated.SelectedLanguages, updated.SelectedGenres);
                ApplyTheme(updated);
                PushPlayerConfig();
            });
        }

        await _db.SavePreferencesAsync(updated);
    }

    private void PushPlayerConfig()
    {
        var map = DownloadedTracks
            .Where(t => !string.IsNullOrWhiteSpace(t.Track.LocalPath))
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.First().Track.LocalPath!);

        _player.AutoplaySimilarMusic = Preferences.AutoplaySimilarMusic;
        IsAutoplayEnabled = Preferences.AutoplaySimilarMusic;

        _player.UpdateConfig(
            Preferences.ActiveAudioPluginId,
            Preferences.StreamingQuality,
            Preferences.PreferOfflineFiles,
            map);
    }

    private bool _themeVariantSubscribed;

    private void ApplyTheme(UserPreferences prefs)
    {
        if (Application.Current is null) return;
        Application.Current.RequestedThemeVariant = prefs.ThemeMode switch
        {
            AppThemeMode.Light => ThemeVariant.Light,
            AppThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };

        if (!_themeVariantSubscribed)
        {
            _themeVariantSubscribed = true;
            Application.Current.ActualThemeVariantChanged += (s, e) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (Preferences.ThemeMode == AppThemeMode.System)
                    {
                        ApplyTheme(Preferences);
                    }
                });
            };
        }

        var isActualLight = Application.Current.ActualThemeVariant == ThemeVariant.Light;
        IsLightMode = prefs.ThemeMode == AppThemeMode.Light || (prefs.ThemeMode == AppThemeMode.System && isActualLight);
        GlassTintColor = IsLightMode
            ? Color.Parse("#FFFFFF")
            : (prefs.AmoledBlack ? Colors.Black : Color.Parse("#090C12"));

        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsAdaptiveIcon));
        OnPropertyChanged(nameof(IsRoundedIcon));
        OnPropertyChanged(nameof(IsCircleIcon));
        OnPropertyChanged(nameof(IsSquareIcon));
        OnPropertyChanged(nameof(IsRoundedOrAdaptiveIcon));
        OnPropertyChanged(nameof(SplashIconCornerRadius));
        OnPropertyChanged(nameof(TitleIconCornerRadius));
        OnPropertyChanged(nameof(IsSystemAccentSync));

        var effectiveAccentHex = ResolveEffectiveAccentHex(prefs);
        OnPropertyChanged(nameof(EffectiveAccentHex));
        OnPropertyChanged(nameof(AccentStatusLabel));

        AccentOptions.Clear();
        foreach (var presetHex in PresetAccents)
        {
            if (Color.TryParse(presetHex, out var presetColor))
            {
                bool isSelected = !prefs.SyncAccentWithSystem &&
                                  string.Equals(presetHex, effectiveAccentHex, StringComparison.OrdinalIgnoreCase);
                AccentOptions.Add(new AccentOptionItem(presetHex, new SolidColorBrush(presetColor), isSelected));
            }
        }

        if (Color.TryParse(effectiveAccentHex, out var accent))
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

        if (CurrentTrack is not null)
        {
            PlaybackStateChanged?.Invoke(CurrentTrack, IsPlaying);
        }

        RebuildDesktopAmbientBrushes();
        OnPropertyChanged(nameof(AmbientBlurOpacity));
    }

    private void RebuildHomeFeedHighlights()
    {
        QuickPickTracks.Clear();

        var candidateTracks = new List<TantifyTrack>();
        candidateTracks.AddRange(PlayHistory.Select(t => t.Track).Take(4));
        candidateTracks.AddRange(DownloadedTracks.Select(t => t.Track).Take(2));

        var offset = _homeRefreshCount;
        // Interleave top tracks from each section with rotating offset so manual refresh updates Quick Picks
        foreach (var sec in CatalogSections)
        {
            if (sec.RawTracks.Count == 0) continue;
            var skip = (offset * 2) % sec.RawTracks.Count;
            candidateTracks.AddRange(sec.RawTracks.Skip(skip).Take(2));
        }

        var picks = candidateTracks
            .GroupBy(t => t.Id)
            .Select(g => g.First())
            .Take(8)
            .ToList();

        if (picks.Count < 8)
        {
            var remaining = CatalogSections.SelectMany(s => s.RawTracks)
                .Where(t => !picks.Any(p => p.Id == t.Id))
                .Take(8 - picks.Count);
            picks.AddRange(remaining);
        }

        foreach (var t in picks)
            QuickPickTracks.Add(WrapTrack(t));

        FeaturedTopTracks.Clear();
        var topSection = CatalogSections.Count > 0
            ? CatalogSections[offset % Math.Min(CatalogSections.Count, 3)]
            : null;
        var top = topSection is not null && topSection.RawTracks.Count > 0
            ? topSection.RawTracks.Skip((offset * 2) % topSection.RawTracks.Count).Take(5)
            : [];
        foreach (var t in top)
            FeaturedTopTracks.Add(WrapTrack(t));

        OnPropertyChanged(nameof(HasQuickPicks));
        OnPropertyChanged(nameof(HasFeaturedTopTracks));
    }

    private string? _lastAppliedTrackId;
    private bool _lastAppliedIsPlaying;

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

            bool trackChanged = snap.CurrentTrack?.Id != _lastAppliedTrackId;
            if (trackChanged)
                _isUserScrubbing = false;

            var durSec = Math.Max(1.0, snap.Duration.TotalSeconds);
            DurationSeconds = durSec;
            if (!_isUserScrubbing)
            {
                PositionSeconds = Math.Clamp(snap.Position.TotalSeconds, 0.0, durSec);
                PositionText = Formatters.FormatDuration(snap.Position);
            }
            var bufRatio = Math.Clamp(snap.BufferedFraction, 0.0, 1.0);
            BufferedFraction = bufRatio;
            BufferedSeconds = Math.Clamp(durSec * bufRatio, 0.0, durSec);
            DurationText = Formatters.FormatDuration(snap.Duration);
            IsMuted = snap.IsMuted;
            Shuffle = snap.Shuffle;
            RepeatMode = snap.RepeatMode;
            QualityBadge = snap.CurrentSourcedTrack?.QualityBadge ?? string.Empty;
            PlayerError = snap.ErrorMessage;

            _currentQueueOffset = snap.CurrentIndex >= 0
                ? Math.Min(snap.Queue.Count, snap.CurrentIndex + 1)
                : 0;
            var upcoming = snap.Queue.Skip(_currentQueueOffset).ToList();

            bool queueChanged = upcoming.Count != QueueItems.Count;
            if (!queueChanged)
            {
                for (int i = 0; i < upcoming.Count; i++)
                {
                    if (upcoming[i].Id != QueueItems[i].Id)
                    {
                        queueChanged = true;
                        break;
                    }
                }
            }
            if (queueChanged)
            {
                ReplaceItems(QueueItems, upcoming);
            }

            if (!ReferenceEquals(_lastSourcedTrack, snap.CurrentSourcedTrack))
            {
                _lastSourcedTrack = snap.CurrentSourcedTrack;
                AvailableStreamOptions.Clear();
                if (snap.CurrentSourcedTrack is not null)
                {
                    foreach (var opt in snap.CurrentSourcedTrack.Sources)
                        AvailableStreamOptions.Add(opt);
                }
                SelectedStreamOption = snap.CurrentSourcedTrack?.SelectedSource;
                OnPropertyChanged(nameof(HasStreamOptions));
            }

            UpdateActiveLyricLine(snap.Position);

            bool playingChanged = snap.IsPlaying != _lastAppliedIsPlaying;
            if (trackChanged || playingChanged)
            {
                _lastAppliedTrackId = snap.CurrentTrack?.Id;
                _lastAppliedIsPlaying = snap.IsPlaying;
                RefreshAllTrackStates();
                PlaybackStateChanged?.Invoke(snap.CurrentTrack, snap.IsPlaying);
            }

            if (snap.CurrentTrack is not null && snap.CurrentTrack.Id != _lastLyricsTrackId)
            {
                _lastLyricsTrackId = snap.CurrentTrack.Id;
                _ = LoadLyricsAsync(snap.CurrentTrack);
            }

            if (IsDesktop && snap.CurrentTrack?.Id != _lastAmbientTrackId)
            {
                _lastAmbientTrackId = snap.CurrentTrack?.Id;
                _ = UpdateDesktopAmbientAsync(snap.CurrentTrack);
            }
        }
        finally
        {
            _isSeekingInternally = false;
        }
    }

    public string ActiveLyricText =>
        ActiveLyricIndex >= 0 && ActiveLyricIndex < SyncedLyrics.Count && !string.IsNullOrWhiteSpace(SyncedLyrics[ActiveLyricIndex].Text)
            ? SyncedLyrics[ActiveLyricIndex].Text
            : (!string.IsNullOrWhiteSpace(PlainLyrics) ? "Lyrics available (Tap to view)" : "Tap to view live lyrics");

    partial void OnPlaybackSpeedChanged(double value) => HandleAudioEffectsPropertyChanged();
    partial void OnKeepPitchSyncedChanged(bool value) => HandleAudioEffectsPropertyChanged();
    partial void OnSelectedReverbPresetChanged(ReverbPreset value) => HandleAudioEffectsPropertyChanged();
    partial void OnReverbWetPercentChanged(double value)
    {
        if (!_suppressEffectsSync)
        {
            _suppressEffectsSync = true;
            try
            {
                if (value > 1.0 && SelectedReverbPreset == ReverbPreset.Off)
                    SelectedReverbPreset = ReverbPreset.Hall;
                else if (value <= 1.0 && SelectedReverbPreset != ReverbPreset.Off)
                    SelectedReverbPreset = ReverbPreset.Off;
            }
            finally { _suppressEffectsSync = false; }
        }
        HandleAudioEffectsPropertyChanged();
    }
    partial void OnReverbRoomSizePercentChanged(double value) => HandleAudioEffectsPropertyChanged();
    partial void OnReverbDampingPercentChanged(double value) => HandleAudioEffectsPropertyChanged();
    partial void OnEqualizerEnabledChanged(bool value) => HandleAudioEffectsPropertyChanged();
    partial void OnBassBoostDbChanged(double value) => HandleAudioEffectsPropertyChanged();
    partial void OnBand60HzDbChanged(double value) => HandleEqBandSliderChanged();
    partial void OnBand230HzDbChanged(double value) => HandleEqBandSliderChanged();
    partial void OnBand910HzDbChanged(double value) => HandleEqBandSliderChanged();
    partial void OnBand3600HzDbChanged(double value) => HandleEqBandSliderChanged();
    partial void OnBand14000HzDbChanged(double value) => HandleEqBandSliderChanged();
    partial void OnSpatialEnabledChanged(bool value)
    {
        if (!value && IsSpatialOrbitEnabled)
            IsSpatialOrbitEnabled = false;
        HandleAudioEffectsPropertyChanged();
    }
    partial void OnSpatialAzimuthDegChanged(double value) => HandleSpatialSliderChanged(autoEnable: !_isSpatialOrbitTick);
    partial void OnSpatialElevationDegChanged(double value) => HandleSpatialSliderChanged(autoEnable: true);
    partial void OnSpatialDistanceMetersChanged(double value) => HandleSpatialSliderChanged(autoEnable: true);
    partial void OnSpatialOcclusionPercentChanged(double value) => HandleSpatialSliderChanged(autoEnable: false);
    partial void OnSpatialClarityPercentChanged(double value) => HandleSpatialSliderChanged(autoEnable: false);
    partial void OnSpatialReflectionsPercentChanged(double value) => HandleSpatialSliderChanged(autoEnable: false);
    partial void OnSpatialReverbPercentChanged(double value) => HandleSpatialSliderChanged(autoEnable: false);
    partial void OnSpatialViewPlaneChanged(SpatialViewPlane value)
    {
        OnPropertyChanged(nameof(IsSpatialTopPlane));
        OnPropertyChanged(nameof(IsSpatialFrontPlane));
        OnPropertyChanged(nameof(IsSpatialSidePlane));
    }
    partial void OnIsSpatialOrbitEnabledChanged(bool value)
    {
        if (value)
        {
            if (!SpatialEnabled)
                SpatialEnabled = true;

            _spatialOrbitTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(45), DispatcherPriority.Normal, OnSpatialOrbitTick);
            _spatialOrbitTimer.Start();
        }
        else
        {
            _spatialOrbitTimer?.Stop();
            if (!_suppressEffectsSync)
                ApplyAndPersistAudioEffects(persistDebounced: true);
        }
    }

    private void OnSpatialOrbitTick(object? sender, EventArgs e)
    {
        if (!IsSpatialOrbitEnabled || !SpatialEnabled) return;
        _isSpatialOrbitTick = true;
        try
        {
            var nextAz = SpatialAzimuthDeg + 2.2;
            if (nextAz > 180.0) nextAz -= 360.0;
            SpatialAzimuthDeg = nextAz;
        }
        finally
        {
            _isSpatialOrbitTick = false;
        }
    }

    private void HandleSpatialSliderChanged(bool autoEnable)
    {
        if (_suppressEffectsSync) return;
        if (autoEnable && !SpatialEnabled)
        {
            _suppressEffectsSync = true;
            try { SpatialEnabled = true; }
            finally { _suppressEffectsSync = false; }
        }
        ApplyAndPersistAudioEffects(persistDebounced: !_isSpatialOrbitTick);
    }

    [RelayCommand]
    private void SetSpatialPlane(string? plane)
    {
        SpatialViewPlane = plane?.ToUpperInvariant() switch
        {
            "XY" => SpatialViewPlane.FrontXY,
            "ZY" => SpatialViewPlane.SideZY,
            _ => SpatialViewPlane.TopXZ
        };
    }

    [RelayCommand]
    private void ApplySpatialPreset(string? preset)
    {
        IsSpatialOrbitEnabled = false;
        var next = CurrentAudioEffects();
        next = (preset ?? string.Empty).ToLowerInvariant() switch
        {
            "center" => next with
            {
                SpatialEnabled = true,
                SpatialAzimuthDeg = 0.0,
                SpatialElevationDeg = 0.0,
                SpatialDistanceMeters = 1.6,
                SpatialOcclusion = 0.0,
                SpatialClarity = 0.85,
                SpatialReflections = 0.25,
                SpatialReverbMix = 0.28
            },
            "front" => next with
            {
                SpatialEnabled = true,
                SpatialAzimuthDeg = 0.0,
                SpatialElevationDeg = 12.0,
                SpatialDistanceMeters = 3.2,
                SpatialOcclusion = 0.0,
                SpatialClarity = 0.78,
                SpatialReflections = 0.45,
                SpatialReverbMix = 0.48
            },
            "behind" => next with
            {
                SpatialEnabled = true,
                SpatialAzimuthDeg = 160.0,
                SpatialElevationDeg = -6.0,
                SpatialDistanceMeters = 3.6,
                SpatialOcclusion = 0.15,
                SpatialClarity = 0.62,
                SpatialReflections = 0.48,
                SpatialReverbMix = 0.55
            },
            "overhead" => next with
            {
                SpatialEnabled = true,
                SpatialAzimuthDeg = 22.0,
                SpatialElevationDeg = 68.0,
                SpatialDistanceMeters = 3.0,
                SpatialOcclusion = 0.0,
                SpatialClarity = 0.75,
                SpatialReflections = 0.52,
                SpatialReverbMix = 0.58
            },
            "wideleft" => next with
            {
                SpatialEnabled = true,
                SpatialAzimuthDeg = -75.0,
                SpatialElevationDeg = 8.0,
                SpatialDistanceMeters = 2.5,
                SpatialOcclusion = 0.0,
                SpatialClarity = 0.80,
                SpatialReflections = 0.38,
                SpatialReverbMix = 0.42
            },
            "wideright" => next with
            {
                SpatialEnabled = true,
                SpatialAzimuthDeg = 75.0,
                SpatialElevationDeg = 8.0,
                SpatialDistanceMeters = 2.5,
                SpatialOcclusion = 0.0,
                SpatialClarity = 0.80,
                SpatialReflections = 0.38,
                SpatialReverbMix = 0.42
            },
            _ => next
        };
        LoadAudioEffectsFromPreferences(next, persistDebounced: true);
    }

    [RelayCommand]
    private void ToggleSpatialOrbit()
    {
        IsSpatialOrbitEnabled = !IsSpatialOrbitEnabled;
    }

    private void HandleEqBandSliderChanged()
    {
        if (!_suppressEffectsSync)
        {
            _suppressEffectsSync = true;
            try
            {
                EqualizerEnabled = true;
                SelectedEqPreset = "Custom";
            }
            finally { _suppressEffectsSync = false; }
        }
        HandleAudioEffectsPropertyChanged();
    }

    private void HandleAudioEffectsPropertyChanged()
    {
        if (_suppressEffectsSync) return;
        ApplyAndPersistAudioEffects(persistDebounced: true);
    }

    [RelayCommand]
    private void ApplyEqPreset(string? presetName)
    {
        if (string.IsNullOrWhiteSpace(presetName)) return;
        var next = CurrentAudioEffects().WithEqualizerPreset(presetName);
        LoadAudioEffectsFromPreferences(next, persistDebounced: true);
    }

    [RelayCommand]
    private void ApplyReverbPreset(ReverbPreset preset)
    {
        var next = CurrentAudioEffects().WithReverbPreset(preset);
        LoadAudioEffectsFromPreferences(next, persistDebounced: true);
    }

    [RelayCommand]
    private void ApplySpeedPreset(string? speedStr)
    {
        if (double.TryParse(speedStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var speed))
        {
            PlaybackSpeed = Math.Clamp(speed, 0.5, 2.0);
        }
    }

    [RelayCommand]
    private void ApplySlowedReverbPreset()
    {
        var next = CurrentAudioEffects()
            .WithReverbPreset(ReverbPreset.Hall)
            .WithEqualizerPreset("Lo-Fi") with
        {
            PlaybackSpeed = 0.85,
            KeepPitchSynced = false,
            ReverbWetMix = 0.65,
            ReverbRoomSize = 0.82
        };
        LoadAudioEffectsFromPreferences(next, persistDebounced: true);
        ShowToastAction?.Invoke("Applied Slowed + Reverb");
    }

    [RelayCommand]
    private void ResetAudioEffects()
    {
        IsSpatialOrbitEnabled = false;
        LoadAudioEffectsFromPreferences(new AudioEffectsSettings(), persistDebounced: true);
        ShowToastAction?.Invoke("Audio effects reset");
    }

    private void LoadAudioEffectsFromPreferences(AudioEffectsSettings fx, bool persistDebounced = false)
    {
        _suppressEffectsSync = true;
        try
        {
            PlaybackSpeed = Math.Clamp(fx.PlaybackSpeed, 0.5, 2.0);
            KeepPitchSynced = fx.KeepPitchSynced;
            SelectedReverbPreset = fx.ReverbPreset;
            ReverbWetPercent = Math.Clamp(fx.ReverbWetMix * 100.0, 0.0, 100.0);
            ReverbRoomSizePercent = Math.Clamp(fx.ReverbRoomSize * 100.0, 10.0, 100.0);
            ReverbDampingPercent = Math.Clamp(fx.ReverbDamping * 100.0, 0.0, 100.0);
            EqualizerEnabled = fx.EqualizerEnabled;
            SelectedEqPreset = string.IsNullOrWhiteSpace(fx.EqualizerPresetName) ? "Flat" : fx.EqualizerPresetName;
            Band60HzDb = Math.Clamp(fx.Band60HzDb, -12.0, 12.0);
            Band230HzDb = Math.Clamp(fx.Band230HzDb, -12.0, 12.0);
            Band910HzDb = Math.Clamp(fx.Band910HzDb, -12.0, 12.0);
            Band3600HzDb = Math.Clamp(fx.Band3600HzDb, -12.0, 12.0);
            Band14000HzDb = Math.Clamp(fx.Band14000HzDb, -12.0, 12.0);
            BassBoostDb = Math.Clamp(fx.BassBoostDb, 0.0, 12.0);
            SpatialEnabled = fx.SpatialEnabled;
            SpatialAzimuthDeg = Math.Clamp(fx.SpatialAzimuthDeg, -180.0, 180.0);
            SpatialElevationDeg = Math.Clamp(fx.SpatialElevationDeg, -90.0, 90.0);
            SpatialDistanceMeters = Math.Clamp(fx.SpatialDistanceMeters, 0.5, 12.0);
            SpatialOcclusionPercent = Math.Clamp(fx.SpatialOcclusion * 100.0, 0.0, 100.0);
            SpatialClarityPercent = Math.Clamp(fx.SpatialClarity * 100.0, 0.0, 100.0);
            SpatialReflectionsPercent = Math.Clamp(fx.SpatialReflections * 100.0, 0.0, 100.0);
            SpatialReverbPercent = Math.Clamp(fx.SpatialReverbMix * 100.0, 0.0, 100.0);
        }
        finally
        {
            _suppressEffectsSync = false;
        }

        ApplyAndPersistAudioEffects(persistDebounced);
    }

    private AudioEffectsSettings CurrentAudioEffects() => new()
    {
        PlaybackSpeed = Math.Clamp(PlaybackSpeed, 0.5, 2.0),
        KeepPitchSynced = KeepPitchSynced,
        ReverbPreset = SelectedReverbPreset,
        ReverbWetMix = Math.Clamp(ReverbWetPercent / 100.0, 0.0, 1.0),
        ReverbRoomSize = Math.Clamp(ReverbRoomSizePercent / 100.0, 0.1, 1.0),
        ReverbDamping = Math.Clamp(ReverbDampingPercent / 100.0, 0.0, 1.0),
        EqualizerEnabled = EqualizerEnabled,
        EqualizerPresetName = SelectedEqPreset,
        Band60HzDb = Band60HzDb,
        Band230HzDb = Band230HzDb,
        Band910HzDb = Band910HzDb,
        Band3600HzDb = Band3600HzDb,
        Band14000HzDb = Band14000HzDb,
        BassBoostDb = BassBoostDb,
        SpatialEnabled = SpatialEnabled,
        SpatialAzimuthDeg = Math.Clamp(SpatialAzimuthDeg, -180.0, 180.0),
        SpatialElevationDeg = Math.Clamp(SpatialElevationDeg, -90.0, 90.0),
        SpatialDistanceMeters = Math.Clamp(SpatialDistanceMeters, 0.5, 12.0),
        SpatialOcclusion = Math.Clamp(SpatialOcclusionPercent / 100.0, 0.0, 1.0),
        SpatialClarity = Math.Clamp(SpatialClarityPercent / 100.0, 0.0, 1.0),
        SpatialReflections = Math.Clamp(SpatialReflectionsPercent / 100.0, 0.0, 1.0),
        SpatialReverbMix = Math.Clamp(SpatialReverbPercent / 100.0, 0.0, 1.0)
    };

    private void ApplyAndPersistAudioEffects(bool persistDebounced)
    {
        var fx = CurrentAudioEffects();
        _player.ApplyAudioEffects(fx);

        OnPropertyChanged(nameof(PlaybackSpeedText));
        OnPropertyChanged(nameof(ReverbWetText));
        OnPropertyChanged(nameof(ReverbRoomSizeText));
        OnPropertyChanged(nameof(ReverbDampingText));
        OnPropertyChanged(nameof(BassBoostText));
        OnPropertyChanged(nameof(Band60HzText));
        OnPropertyChanged(nameof(Band230HzText));
        OnPropertyChanged(nameof(Band910HzText));
        OnPropertyChanged(nameof(Band3600HzText));
        OnPropertyChanged(nameof(Band14000HzText));
        OnPropertyChanged(nameof(SpatialAzimuthText));
        OnPropertyChanged(nameof(SpatialElevationText));
        OnPropertyChanged(nameof(SpatialDistanceText));
        OnPropertyChanged(nameof(SpatialOcclusionText));
        OnPropertyChanged(nameof(SpatialClarityText));
        OnPropertyChanged(nameof(SpatialReflectionsText));
        OnPropertyChanged(nameof(SpatialReverbText));
        OnPropertyChanged(nameof(SpatialCoordsText));
        OnPropertyChanged(nameof(IsAnyAudioEffectActive));
        OnPropertyChanged(nameof(IsReverbOff));
        OnPropertyChanged(nameof(IsReverbRoom));
        OnPropertyChanged(nameof(IsReverbHall));
        OnPropertyChanged(nameof(IsReverbPlate));
        OnPropertyChanged(nameof(IsReverbCathedral));
        OnPropertyChanged(nameof(IsSpeed075));
        OnPropertyChanged(nameof(IsSpeed085));
        OnPropertyChanged(nameof(IsSpeed100));
        OnPropertyChanged(nameof(IsSpeed125));
        OnPropertyChanged(nameof(IsSpeed150));

        if (!persistDebounced) return;

        Preferences = Preferences with { AudioEffects = fx };
        _fxSaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _fxSaveCts = cts;
        var toSave = Preferences;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(400, cts.Token);
                if (!cts.Token.IsCancellationRequested)
                    await _db.SavePreferencesAsync(toSave, cts.Token);
            }
            catch { }
        }, cts.Token);
    }

    private static string FormatDb(double db)
        => db >= 0.05 ? $"+{db:0.0} dB" : (db <= -0.05 ? $"{db:0.0} dB" : "0.0 dB");

    [RelayCommand]
    private void ToggleDesktopAmbient()
    {
        IsDesktopAmbientEnabled = !IsDesktopAmbientEnabled;
        OnPropertyChanged(nameof(AmbientBlurOpacity));
        OnPropertyChanged(nameof(AmbientGlowOpacity));
        OnPropertyChanged(nameof(AmbientToggleLabel));
        RebuildDesktopAmbientBrushes();
    }

    private async Task UpdateDesktopAmbientAsync(TantifyTrack? track)
    {
        _ambientCts?.Cancel();
        var cts = new CancellationTokenSource();
        _ambientCts = cts;

        if (track is null)
        {
            _ambientPrimaryColor = Color.Parse("#9366FF");
            _ambientSecondaryColor = Color.Parse("#4B2D9F");
            AmbientBlurredBitmap = null;
            OnPropertyChanged(nameof(AmbientBlurOpacity));
            RebuildDesktopAmbientBrushes();
            return;
        }

        try
        {
            var theme = await ArtworkLoader.GetAmbientThemeAsync(track, cts.Token);
            if (cts.IsCancellationRequested) return;

            if (theme is not null)
            {
                _ambientPrimaryColor = theme.PrimaryColor;
                _ambientSecondaryColor = theme.SecondaryColor;
                AmbientBlurredBitmap = theme.BlurredAmbientBitmap;
            }
            else
            {
                _ambientPrimaryColor = Color.Parse("#9366FF");
                _ambientSecondaryColor = Color.Parse("#4B2D9F");
                AmbientBlurredBitmap = null;
            }

            OnPropertyChanged(nameof(AmbientBlurOpacity));
            RebuildDesktopAmbientBrushes();
        }
        catch { }
    }

    private void RebuildDesktopAmbientBrushes()
    {
        if (!IsDesktop || !IsDesktopAmbientEnabled)
        {
            AmbientBaseBrush = IsLightMode
                ? new SolidColorBrush(Color.Parse("#F4F4F7"))
                : new SolidColorBrush(Color.Parse("#0B0B10"));
            AmbientPrimaryGlowBrush = Brushes.Transparent;
            AmbientSecondaryGlowBrush = Brushes.Transparent;
            AmbientThumbHaloBrush = Brushes.Transparent;
            AmbientScrimBrush = Brushes.Transparent;
            AmbientGlassPanelBrush = IsLightMode
                ? new SolidColorBrush(Color.Parse("#D0FFFFFF"))
                : new SolidColorBrush(Color.Parse("#4D12121A"));
            AmbientGlassBorderBrush = IsLightMode
                ? new SolidColorBrush(Color.Parse("#18000000"))
                : new SolidColorBrush(Color.Parse("#1FFFFFFF"));
            AmbientQueueCardBrush = IsLightMode
                ? new SolidColorBrush(Color.Parse("#99FFFFFF"))
                : new SolidColorBrush(Color.Parse("#1CFFFFFF"));
            return;
        }

        var primary = _ambientPrimaryColor;
        var secondary = _ambientSecondaryColor;

        if (IsLightMode)
        {
            var top = BlendColor(Color.Parse("#F5F5FA"), primary, 0.20);
            var mid = BlendColor(Color.Parse("#F0EFF7"), secondary, 0.14);
            var bot = BlendColor(Color.Parse("#EAE9F2"), primary, 0.12);
            AmbientBaseBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(mid, 0.55), new GradientStop(bot, 1) }
            };
            AmbientPrimaryGlowBrush = new RadialGradientBrush
            {
                Center = new RelativePoint(0.25, 0.45, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.25, 0.45, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.65, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.75, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(105, primary.R, primary.G, primary.B), 0),
                    new GradientStop(Color.FromArgb(35, primary.R, primary.G, primary.B), 0.55),
                    new GradientStop(Color.FromArgb(0, primary.R, primary.G, primary.B), 1)
                }
            };
            AmbientSecondaryGlowBrush = new RadialGradientBrush
            {
                Center = new RelativePoint(0.78, 0.58, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.78, 0.58, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.60, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.70, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(85, secondary.R, secondary.G, secondary.B), 0),
                    new GradientStop(Color.FromArgb(0, secondary.R, secondary.G, secondary.B), 1)
                }
            };
            AmbientThumbHaloBrush = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(135, primary.R, primary.G, primary.B), 0),
                    new GradientStop(Color.FromArgb(40, primary.R, primary.G, primary.B), 0.55),
                    new GradientStop(Color.FromArgb(0, primary.R, primary.G, primary.B), 1)
                }
            };
            AmbientScrimBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(115, 248, 248, 252), 0),
                    new GradientStop(Color.FromArgb(145, 244, 244, 250), 1)
                }
            };
            var glassTint = BlendColor(Color.Parse("#FFFFFF"), primary, 0.08);
            AmbientGlassPanelBrush = new SolidColorBrush(Color.FromArgb(180, glassTint.R, glassTint.G, glassTint.B));
            AmbientGlassBorderBrush = new SolidColorBrush(Color.FromArgb(65, primary.R, primary.G, primary.B));
            AmbientQueueCardBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
        }
        else
        {
            var top = BlendColor(Color.Parse("#0A0A10"), primary, 0.28);
            var mid = BlendColor(Color.Parse("#08080D"), secondary, 0.18);
            var bot = BlendColor(Color.Parse("#050508"), primary, 0.14);
            AmbientBaseBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(mid, 0.52), new GradientStop(bot, 1) }
            };
            AmbientPrimaryGlowBrush = new RadialGradientBrush
            {
                Center = new RelativePoint(0.24, 0.44, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.24, 0.44, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.68, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.78, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(125, primary.R, primary.G, primary.B), 0),
                    new GradientStop(Color.FromArgb(48, primary.R, primary.G, primary.B), 0.52),
                    new GradientStop(Color.FromArgb(0, primary.R, primary.G, primary.B), 1)
                }
            };
            AmbientSecondaryGlowBrush = new RadialGradientBrush
            {
                Center = new RelativePoint(0.78, 0.56, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.78, 0.56, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.62, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.72, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(100, secondary.R, secondary.G, secondary.B), 0),
                    new GradientStop(Color.FromArgb(32, secondary.R, secondary.G, secondary.B), 0.55),
                    new GradientStop(Color.FromArgb(0, secondary.R, secondary.G, secondary.B), 1)
                }
            };
            AmbientThumbHaloBrush = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(155, primary.R, primary.G, primary.B), 0),
                    new GradientStop(Color.FromArgb(55, primary.R, primary.G, primary.B), 0.55),
                    new GradientStop(Color.FromArgb(0, primary.R, primary.G, primary.B), 1)
                }
            };
            AmbientScrimBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(72, 8, 8, 12), 0),
                    new GradientStop(Color.FromArgb(132, 6, 6, 10), 1)
                }
            };
            var glassTint = BlendColor(Color.Parse("#0E0E14"), primary, 0.14);
            AmbientGlassPanelBrush = new SolidColorBrush(Color.FromArgb(118, glassTint.R, glassTint.G, glassTint.B));
            AmbientGlassBorderBrush = new SolidColorBrush(Color.FromArgb(72, primary.R, primary.G, primary.B));
            AmbientQueueCardBrush = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255));
        }
    }

    private static Color BlendColor(Color baseColor, Color tint, double amount)
    {
        var t = Math.Clamp(amount, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Clamp(baseColor.R + (tint.R - baseColor.R) * t, 0, 255),
            (byte)Math.Clamp(baseColor.G + (tint.G - baseColor.G) * t, 0, 255),
            (byte)Math.Clamp(baseColor.B + (tint.B - baseColor.B) * t, 0, 255));
    }

    public string CurrentAlbumUpperLabel =>
        !string.IsNullOrWhiteSpace(CurrentTrack?.Album?.Title)
            ? CurrentTrack!.Album!.Title.ToUpperInvariant()
            : "SOUNDWEAVER";

    private async Task LoadLyricsAsync(TantifyTrack track)
    {
        _lyricsCts?.Cancel();
        var cts = new CancellationTokenSource();
        _lyricsCts = cts;

        IsLoadingLyrics = true;
        LyricsStatus = "Fetching lyrics...";
        SyncedLyrics.Clear();
        PlainLyrics = null;
        OnPropertyChanged(nameof(ActiveLyricText));

        try
        {
            var data = await _lyricsService.FetchLyricsAsync(track, cts.Token);
            if (cts.IsCancellationRequested) return;

            if (data is null || !data.HasAny)
            {
                LyricsStatus = $"No lyrics found for \"{track.Title}\".";
                OnPropertyChanged(nameof(ActiveLyricText));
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
            OnPropertyChanged(nameof(ActiveLyricText));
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
            OnPropertyChanged(nameof(ActiveLyricText));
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
        var likedIds = new HashSet<string>(LikedTracks.Select(l => l.Id));
        var downloadedIds = new HashSet<string>(DownloadedTracks.Select(d => d.Id));
        var activeDownloads = DownloadQueue.Where(d => d.IsActive)
            .ToDictionary(d => d.Task.Track.Id, d => d.Progress);
        var currentId = CurrentTrack?.Id;
        var isPlaying = IsPlaying;

        void Apply(TrackItemViewModel item)
        {
            item.IsLiked = likedIds.Contains(item.Id);
            item.IsDownloaded = downloadedIds.Contains(item.Id) || item.Track.SourceKind == TrackSourceKind.Downloaded;
            var isDl = activeDownloads.TryGetValue(item.Id, out var dlProg);
            item.IsDownloading = isDl;
            item.DownloadProgress = isDl ? dlProg : 0;
            item.IsCurrent = currentId == item.Id;
            item.IsPlaying = item.IsCurrent && isPlaying;
        }

        foreach (var sec in CatalogSections)
            foreach (var item in sec.Tracks) Apply(item);
        foreach (var item in PlayHistory) Apply(item);
        foreach (var item in SearchOnlineTracks) Apply(item);
        foreach (var item in SearchLocalTracks) Apply(item);
        foreach (var item in HomeSearchResults) Apply(item);
        foreach (var item in LikedTracks) Apply(item);
        foreach (var item in LocalTracks) Apply(item);
        foreach (var item in DownloadedTracks) Apply(item);
        foreach (var item in QueueItems) Apply(item);
        foreach (var pl in Playlists)
            foreach (var item in pl.Tracks) Apply(item);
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
        foreach (var i in DownloadedTracks) yield return i;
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

    public bool TryHandleBackNavigation()
    {
        if (IsFolderPickerOpen)
        {
            IsFolderPickerOpen = false;
            return true;
        }

        if (IsPlaylistPickerOpen)
        {
            IsPlaylistPickerOpen = false;
            return true;
        }

        if (IsNowPlayingOpen)
        {
            if (IsCompactLayout && NowPlayingMobileTab != 0)
            {
                NowPlayingMobileTab = 0;
            }
            else
            {
                IsNowPlayingOpen = false;
            }
            return true;
        }

        if (IsLyricsViewOpen)
        {
            IsLyricsViewOpen = false;
            return true;
        }

        if (IsHomeSearchOpen || !string.IsNullOrWhiteSpace(HomeSearchInput))
        {
            ClearHomeSearch();
            return true;
        }

        if (SelectedNavIndex != 0)
        {
            SelectedNavIndex = 0;
            return true;
        }

        if (HomeTabIndex == 1 && SelectedPlaylist is not null)
        {
            SelectedPlaylist = null;
            return true;
        }

        if (HomeTabIndex != 0)
        {
            _suppressTabHistory = true;
            try
            {
                if (_homeTabHistory.Count > 0)
                {
                    var prev = _homeTabHistory.Pop();
                    while (prev == HomeTabIndex && _homeTabHistory.Count > 0)
                    {
                        prev = _homeTabHistory.Pop();
                    }
                    HomeTabIndex = prev == HomeTabIndex ? 0 : prev;
                }
                else
                {
                    HomeTabIndex = 0;
                }
            }
            finally
            {
                _suppressTabHistory = false;
            }
            return true;
        }

        var now = DateTime.UtcNow;
        if ((now - _lastBackPressUtc).TotalSeconds <= 2.5)
        {
            return false; // Continuous back press on Home tab -> close app
        }

        _lastBackPressUtc = now;
        ShowToastAction?.Invoke("Press back again to exit");
        return true;
    }

    public void Dispose()
    {
        _platform.SystemAccentChanged -= OnPlatformSystemAccentChanged;
        _searchCts?.Cancel();
        _homeSearchCts?.Cancel();
        _lyricsCts?.Cancel();
        _ambientCts?.Cancel();
        _fxSaveCts?.Cancel();
        _spatialOrbitTimer?.Stop();
        _localScanLock.Dispose();
        _player.Dispose();
    }
}

public sealed record RegionOption(string Code, string Name);
public sealed record PreferenceItemOption(string Key, string DisplayName, bool IsSelected);
public sealed record FolderEntryOption(string Name, string FullPath, bool IsParent);
public sealed record AccentOptionItem(string Hex, IBrush Brush, bool IsSelected);
