#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace Tantify.Android;

[Service(
    Name = "com.tantitunes.app.MediaPlaybackService",
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public sealed class MediaPlaybackService : Service
{
    public const string ActionSyncForeground = "com.tantitunes.app.ACTION_SYNC_FOREGROUND";
    public const string ActionStopForeground = "com.tantitunes.app.ACTION_STOP_FOREGROUND";

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStopForeground)
        {
            StopForegroundCompat();
            StopSelf(startId);
            return StartCommandResult.NotSticky;
        }

        try
        {
            var notification = MediaNotificationManager.BuildCurrentNotification(this);
            if (notification is not null)
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(29))
                {
                    StartForeground(
                        MediaNotificationManager.NotificationId,
                        notification,
                        ForegroundService.TypeMediaPlayback);
                }
                else
                {
                    StartForeground(MediaNotificationManager.NotificationId, notification);
                }
            }
        }
        catch { }

        return StartCommandResult.Sticky;
    }

    private void StopForegroundCompat()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(24))
                StopForeground(StopForegroundFlags.Remove);
            else
            {
#pragma warning disable CS0618
                StopForeground(true);
#pragma warning restore CS0618
            }
        }
        catch { }
    }
}
#endif
