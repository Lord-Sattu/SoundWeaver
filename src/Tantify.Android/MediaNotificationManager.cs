#if ANDROID
using Android.App;
using Android.Content;
using Android.Media;
using Android.Media.Session;
using Android.OS;
using Android.Views;
using Android.Widget;
using Avalonia.Threading;
using Tantify.Core.Models;
using Tantify.UI;
using Tantify.UI.ViewModels;

namespace Tantify.Android;

public static class MediaNotificationManager
{
    private const string ChannelId = "tantitunes_media_playback";
    private const string ChannelName = "Music Playback";
    public const int NotificationId = 10042;

    private static Context? _appContext;
    private static bool _isSubscribed;
    private static MediaSession? _mediaSession;
    private static TantiMediaSessionCallback? _sessionCallback;
    private static global::Android.Graphics.Bitmap? _currentBitmap;
    private static string? _currentBitmapKey;
    private static TantifyTrack? _lastTrack;
    private static bool _lastIsPlaying;

    public static global::Android.Graphics.Bitmap? CurrentArtworkBitmap => _currentBitmap;

    public static void Initialize(Context context)
    {
        _appContext = context.ApplicationContext ?? context;
        CreateNotificationChannel();
        EnsureMediaSession();

        if (!_isSubscribed)
        {
            _isSubscribed = true;
            MainViewModel.PlaybackStateChanged += OnPlaybackStateChanged;
        }

        if (App.CurrentMainViewModel?.CurrentTrack is { } tr)
        {
            UpdateNotification(tr, App.CurrentMainViewModel.IsPlaying);
        }
    }

    private static void EnsureMediaSession()
    {
        if (_appContext is null || _mediaSession is not null) return;

        try
        {
            var session = new MediaSession(_appContext, "SoundWeaverSession");
#pragma warning disable CS0618
            session.SetFlags(MediaSessionFlags.HandlesMediaButtons | MediaSessionFlags.HandlesTransportControls);
#pragma warning restore CS0618

            _sessionCallback = new TantiMediaSessionCallback();
            session.SetCallback(_sessionCallback);

            var mediaButtonIntent = new Intent(_appContext, typeof(MediaButtonReceiver))
                .SetAction(Intent.ActionMediaButton);
            var mbFlags = PendingIntentFlags.UpdateCurrent |
                          (OperatingSystem.IsAndroidVersionAtLeast(31)
                              ? PendingIntentFlags.Mutable
                              : 0);
            var mediaButtonPending = PendingIntent.GetBroadcast(_appContext, 10, mediaButtonIntent, mbFlags);
            session.SetMediaButtonReceiver(mediaButtonPending);

            _mediaSession = session;
        }
        catch { }
    }

    private static void OnPlaybackStateChanged(TantifyTrack? track, bool isPlaying)
    {
        if (_appContext is null) return;

        if (track is null)
        {
            _lastTrack = null;
            _lastIsPlaying = false;
            Cancel(_appContext);
            SoundWeaverWidgetProvider.UpdateAllWidgets(_appContext, null, false, null);
            return;
        }

        UpdateNotification(track, isPlaying);
    }

    public static void UpdateNotification(TantifyTrack track, bool isPlaying)
    {
        if (_appContext is null) return;

        _lastTrack = track;
        _lastIsPlaying = isPlaying;

        try
        {
            EnsureMediaSession();
            UpdateMediaSessionState(track, isPlaying);

            var notification = BuildNotification(_appContext, track, isPlaying);
            if (notification is null) return;

            var notificationManager = (NotificationManager?)_appContext.GetSystemService(Context.NotificationService);
            notificationManager?.Notify(NotificationId, notification);

            var activeArt = _currentBitmap is not null && !string.IsNullOrWhiteSpace(_currentBitmapKey) &&
                            _currentBitmapKey == (track.ArtworkUrl ?? track.LocalPath)
                ? _currentBitmap
                : null;
            SoundWeaverWidgetProvider.UpdateAllWidgets(_appContext, track, isPlaying, activeArt);

            if (isPlaying)
            {
                TryStartForegroundService(_appContext);
            }

            var key = track.ArtworkUrl ?? track.LocalPath;
            if (!string.IsNullOrWhiteSpace(key) && key != _currentBitmapKey)
            {
                _currentBitmapKey = key;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        global::Android.Graphics.Bitmap? bmp = null;
                        if (!string.IsNullOrWhiteSpace(track.ArtworkUrl) && Uri.TryCreate(track.ArtworkUrl, UriKind.Absolute, out var uri))
                        {
                            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(6) };
                            var bytes = await http.GetByteArrayAsync(uri);
                            bmp = await global::Android.Graphics.BitmapFactory.DecodeByteArrayAsync(bytes, 0, bytes.Length);
                        }
                        else if (!string.IsNullOrWhiteSpace(track.LocalPath))
                        {
                            using var mmr = new MediaMetadataRetriever();
                            if (track.LocalPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                            {
                                mmr.SetDataSource(_appContext, global::Android.Net.Uri.Parse(track.LocalPath)!);
                            }
                            else if (System.IO.File.Exists(track.LocalPath))
                            {
                                mmr.SetDataSource(track.LocalPath);
                            }
                            var embedded = mmr.GetEmbeddedPicture();
                            if (embedded is { Length: > 0 })
                            {
                                bmp = await global::Android.Graphics.BitmapFactory.DecodeByteArrayAsync(embedded, 0, embedded.Length);
                            }
                        }

                            if (bmp is not null && _currentBitmapKey == key)
                            {
                                var scaled = global::Android.Graphics.Bitmap.CreateScaledBitmap(bmp, 192, 192, true);
                                if (!ReferenceEquals(scaled, bmp))
                                {
                                    bmp.Recycle();
                                }
                                Dispatcher.UIThread.Post(() =>
                                {
                                    if (_currentBitmapKey == key)
                                    {
                                        _currentBitmap = scaled;
                                        UpdateNotification(track, App.CurrentMainViewModel?.IsPlaying ?? isPlaying);
                                    }
                                });
                            }
                    }
                    catch { }
                });
            }
        }
        catch { }
    }

    public static Notification? BuildCurrentNotification(Context context)
    {
        var track = _lastTrack ?? App.CurrentMainViewModel?.CurrentTrack;
        if (track is null) return null;
        var playing = App.CurrentMainViewModel?.IsPlaying ?? _lastIsPlaying;
        return BuildNotification(context, track, playing);
    }

    private static Notification? BuildNotification(Context context, TantifyTrack track, bool isPlaying)
    {
        try
        {
            var launchIntent = new Intent(context, typeof(MainActivity));
            launchIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            var contentPendingIntent = PendingIntent.GetActivity(
                context,
                0,
                launchIntent,
                PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

            var prevIntent = new Intent(context, typeof(MediaActionReceiver))
                .SetAction(MediaActionReceiver.ActionPrevious);
            var prevPending = PendingIntent.GetBroadcast(context, 1, prevIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

            var toggleIntent = new Intent(context, typeof(MediaActionReceiver))
                .SetAction(isPlaying ? MediaActionReceiver.ActionPause : MediaActionReceiver.ActionPlay);
            var togglePending = PendingIntent.GetBroadcast(context, 2, toggleIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

            var nextIntent = new Intent(context, typeof(MediaActionReceiver))
                .SetAction(MediaActionReceiver.ActionNext);
            var nextPending = PendingIntent.GetBroadcast(context, 3, nextIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

            var dismissIntent = new Intent(context, typeof(MediaActionReceiver))
                .SetAction(MediaActionReceiver.ActionDismiss);
            var dismissPending = PendingIntent.GetBroadcast(context, 4, dismissIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

            var vm = App.CurrentMainViewModel;
            var isLight = vm?.IsLightMode ?? false;

            var bgColor = isLight
                ? global::Android.Graphics.Color.ParseColor("#E5E7EB")
                : global::Android.Graphics.Color.ParseColor("#222222");
            var artBgColor = isLight
                ? global::Android.Graphics.Color.ParseColor("#F3F4F6")
                : global::Android.Graphics.Color.ParseColor("#181818");
            var titleColor = isLight
                ? global::Android.Graphics.Color.ParseColor("#121212")
                : global::Android.Graphics.Color.ParseColor("#FFFFFF");
            var artistColor = isLight
                ? global::Android.Graphics.Color.ParseColor("#6B7280")
                : global::Android.Graphics.Color.ParseColor("#B3B3B3");

            var accentColor = global::Android.Graphics.Color.ParseColor("#9366FF");
            if (Avalonia.Media.Color.TryParse(vm?.EffectiveAccentHex, out var avAccent))
            {
                accentColor = global::Android.Graphics.Color.Rgb(avAccent.R, avAccent.G, avAccent.B);
            }

            // Build exact RemoteViews MiniPlayer matching the in-app sharp-cornered edge-to-edge card
            var rv = new RemoteViews(context.PackageName, Resource.Layout.notification_miniplayer);
            rv.SetInt(Resource.Id.notif_root, "setBackgroundColor", bgColor.ToArgb());
            rv.SetInt(Resource.Id.notif_artwork, "setBackgroundColor", artBgColor.ToArgb());
            rv.SetInt(Resource.Id.notif_accent_line, "setBackgroundColor", accentColor.ToArgb());

            rv.SetTextViewText(Resource.Id.notif_title, string.IsNullOrWhiteSpace(track.Title) ? "SoundWeaver" : track.Title);
            rv.SetTextColor(Resource.Id.notif_title, titleColor);

            rv.SetTextViewText(Resource.Id.notif_artist, string.IsNullOrWhiteSpace(track.ArtistDisplay) ? "Playing" : track.ArtistDisplay);
            rv.SetTextColor(Resource.Id.notif_artist, artistColor);

            rv.SetImageViewResource(Resource.Id.notif_prev,
                isLight ? Resource.Drawable.ic_media_previous_dark : Resource.Drawable.ic_media_previous);
            rv.SetImageViewResource(Resource.Id.notif_next,
                isLight ? Resource.Drawable.ic_media_next_dark : Resource.Drawable.ic_media_next);
            rv.SetImageViewResource(Resource.Id.notif_play_pause,
                isPlaying ? Resource.Drawable.ic_media_pause : Resource.Drawable.ic_media_play);

            if (_currentBitmap is not null && !string.IsNullOrWhiteSpace(_currentBitmapKey) &&
                _currentBitmapKey == (track.ArtworkUrl ?? track.LocalPath))
            {
                rv.SetImageViewBitmap(Resource.Id.notif_artwork, _currentBitmap);
            }
            else
            {
                rv.SetImageViewResource(Resource.Id.notif_artwork, Resource.Mipmap.icon);
            }

            rv.SetOnClickPendingIntent(Resource.Id.notif_prev, prevPending);
            rv.SetOnClickPendingIntent(Resource.Id.notif_play_pause, togglePending);
            rv.SetOnClickPendingIntent(Resource.Id.notif_next, nextPending);
            rv.SetOnClickPendingIntent(Resource.Id.notif_root, contentPendingIntent);

            var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
                ? new Notification.Builder(context, ChannelId)
#pragma warning disable CS0618
                : new Notification.Builder(context);
#pragma warning restore CS0618

            builder
                .SetSmallIcon(Resource.Mipmap.icon)
                .SetContentTitle(string.IsNullOrWhiteSpace(track.Title) ? "SoundWeaver" : track.Title)
                .SetContentText(string.IsNullOrWhiteSpace(track.ArtistDisplay) ? "Playing" : track.ArtistDisplay)
                .SetContentIntent(contentPendingIntent)
                .SetDeleteIntent(dismissPending)
                .SetVisibility(NotificationVisibility.Public)
                .SetOngoing(isPlaying)
                .SetOnlyAlertOnce(true)
                .SetShowWhen(false);

            // Attach MediaSession token so ColorOS/Realme/Android lockscreen gestures recognize SoundWeaver
            if (_mediaSession is not null)
            {
                builder.SetStyle(new Notification.MediaStyle().SetMediaSession(_mediaSession.SessionToken));
            }

            if (OperatingSystem.IsAndroidVersionAtLeast(24))
            {
                builder.SetCustomContentView(rv);
                builder.SetCustomBigContentView(rv);
            }
            else
            {
#pragma warning disable CS0618
                builder.SetContent(rv);
#pragma warning restore CS0618
            }

            return builder.Build();
        }
        catch
        {
            return null;
        }
    }

    private static void UpdateMediaSessionState(TantifyTrack track, bool isPlaying)
    {
        if (_mediaSession is null) return;

        try
        {
            var vm = App.CurrentMainViewModel;
            var posMs = vm is not null ? (long)Math.Max(0, vm.PositionSeconds * 1000) : 0L;
            var durMs = (long)Math.Max(0, track.Duration.TotalMilliseconds);
            if (durMs <= 0 && vm is not null)
                durMs = (long)Math.Max(0, vm.DurationSeconds * 1000);

            var actions =
                PlaybackState.ActionPlay |
                PlaybackState.ActionPause |
                PlaybackState.ActionPlayPause |
                PlaybackState.ActionSkipToNext |
                PlaybackState.ActionSkipToPrevious |
                PlaybackState.ActionSeekTo |
                PlaybackState.ActionStop;

            var state = new PlaybackState.Builder()
                .SetActions(actions)!
                .SetState(
                    isPlaying ? PlaybackStateCode.Playing : PlaybackStateCode.Paused,
                    posMs,
                    isPlaying ? 1.0f : 0.0f,
                    SystemClock.ElapsedRealtime())!
                .Build();
            _mediaSession.SetPlaybackState(state);

            var metaBuilder = new MediaMetadata.Builder()
                .PutString(MediaMetadata.MetadataKeyTitle, string.IsNullOrWhiteSpace(track.Title) ? "SoundWeaver" : track.Title)!
                .PutString(MediaMetadata.MetadataKeyArtist, string.IsNullOrWhiteSpace(track.ArtistDisplay) ? "SoundWeaver" : track.ArtistDisplay)!
                .PutString(MediaMetadata.MetadataKeyAlbum, track.Album?.Title ?? "SoundWeaver")!
                .PutLong(MediaMetadata.MetadataKeyDuration, durMs)!;

            if (_currentBitmap is not null && !string.IsNullOrWhiteSpace(_currentBitmapKey) &&
                _currentBitmapKey == (track.ArtworkUrl ?? track.LocalPath))
            {
                metaBuilder.PutBitmap(MediaMetadata.MetadataKeyAlbumArt, _currentBitmap);
            }

            _mediaSession.SetMetadata(metaBuilder.Build());
            _mediaSession.Active = true;
        }
        catch { }
    }

    private static void TryStartForegroundService(Context context)
    {
        try
        {
            var svcIntent = new Intent(context, typeof(MediaPlaybackService))
                .SetAction(MediaPlaybackService.ActionSyncForeground);

            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                context.StartForegroundService(svcIntent);
            else
                context.StartService(svcIntent);
        }
        catch { }
    }

    public static void Cancel(Context? context)
    {
        try
        {
            var ctx = context ?? _appContext;
            if (ctx is null) return;

            if (_mediaSession is not null)
            {
                try
                {
                    var stopped = new PlaybackState.Builder()
                        .SetActions(PlaybackState.ActionPlay)
                        ?.SetState(PlaybackStateCode.Stopped, 0, 0f, SystemClock.ElapsedRealtime())
                        ?.Build();
                    if (stopped is not null) _mediaSession.SetPlaybackState(stopped);
                    _mediaSession.Active = false;
                }
                catch { }
            }

            try
            {
                var stopIntent = new Intent(ctx, typeof(MediaPlaybackService))
                    .SetAction(MediaPlaybackService.ActionStopForeground);
                ctx.StopService(stopIntent);
            }
            catch { }

            var notificationManager = (NotificationManager?)ctx.GetSystemService(Context.NotificationService);
            notificationManager?.Cancel(NotificationId);
        }
        catch { }
    }

    private static void CreateNotificationChannel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26) || _appContext is null) return;

        try
        {
            var channel = new NotificationChannel(
                ChannelId,
                ChannelName,
                NotificationImportance.Low)
            {
                Description = "Controls playback for SoundWeaver in notification and lock screen",
                LockscreenVisibility = NotificationVisibility.Public
            };
            channel.SetSound(null, null);
            channel.EnableVibration(false);

            var manager = (NotificationManager?)_appContext.GetSystemService(Context.NotificationService);
            manager?.CreateNotificationChannel(channel);
        }
        catch { }
    }

    private sealed class TantiMediaSessionCallback : MediaSession.Callback
    {
        public override void OnPlay()
        {
            Dispatcher.UIThread.Post(() =>
            {
                var vm = App.CurrentMainViewModel;
                if (vm is not null && !vm.IsPlaying)
                    vm.TogglePlayPauseCommand.Execute(null);
            });
        }

        public override void OnPause()
        {
            Dispatcher.UIThread.Post(() =>
            {
                var vm = App.CurrentMainViewModel;
                if (vm is not null && vm.IsPlaying)
                    vm.TogglePlayPauseCommand.Execute(null);
            });
        }

        public override void OnSkipToNext()
        {
            Dispatcher.UIThread.Post(() => App.CurrentMainViewModel?.NextCommand.Execute(null));
        }

        public override void OnSkipToPrevious()
        {
            Dispatcher.UIThread.Post(() => App.CurrentMainViewModel?.PreviousCommand.Execute(null));
        }

        public override void OnSeekTo(long pos)
        {
            Dispatcher.UIThread.Post(() => App.CurrentMainViewModel?.SeekToSeconds(pos / 1000.0));
        }

        public override void OnStop()
        {
            Dispatcher.UIThread.Post(() =>
            {
                var vm = App.CurrentMainViewModel;
                if (vm is not null && vm.IsPlaying)
                    vm.TogglePlayPauseCommand.Execute(null);
            });
        }

        public override bool OnMediaButtonEvent(Intent mediaButtonIntent)
        {
            try
            {
                KeyEvent? keyEvent = OperatingSystem.IsAndroidVersionAtLeast(33)
                    ? mediaButtonIntent.GetParcelableExtra(Intent.ExtraKeyEvent, Java.Lang.Class.FromType(typeof(KeyEvent))) as KeyEvent
#pragma warning disable CS0618
                    : mediaButtonIntent.GetParcelableExtra(Intent.ExtraKeyEvent) as KeyEvent;
#pragma warning restore CS0618

                if (keyEvent is not null)
                {
                    if (keyEvent.Action == KeyEventActions.Down && keyEvent.RepeatCount == 0 &&
                        MediaButtonReceiver.HandleMediaKeyCode(keyEvent.KeyCode))
                    {
                        return true;
                    }
                    // Consume ActionUp for handled media keys so base doesn't trigger a duplicate.
                    if (keyEvent.Action == KeyEventActions.Up)
                        return true;
                }
            }
            catch { }

            return base.OnMediaButtonEvent(mediaButtonIntent);
        }
    }
}
#endif
