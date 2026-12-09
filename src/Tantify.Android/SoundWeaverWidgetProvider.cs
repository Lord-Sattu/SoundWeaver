#if ANDROID
using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Widget;
using Tantify.Core.Models;
using Tantify.UI;

namespace Tantify.Android;

[BroadcastReceiver(Name = "com.tantitunes.app.SoundWeaverWidgetProvider", Label = "SoundWeaver Player", Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData("android.appwidget.provider", Resource = "@xml/soundweaver_widget_info")]
public sealed class SoundWeaverWidgetProvider : AppWidgetProvider
{
    private const string PrefsName = "soundweaver_widget_state";

    public override void OnUpdate(Context? context, AppWidgetManager? appWidgetManager, int[]? appWidgetIds)
    {
        if (context is null || appWidgetManager is null || appWidgetIds is null || appWidgetIds.Length == 0)
            return;

        var vm = App.CurrentMainViewModel;
        var track = vm?.CurrentTrack;
        var isPlaying = vm?.IsPlaying ?? false;
        var artwork = MediaNotificationManager.CurrentArtworkBitmap;

        foreach (var id in appWidgetIds)
        {
            var views = BuildRemoteViews(context, track, isPlaying, artwork);
            appWidgetManager.UpdateAppWidget(id, views);
        }
    }

    public static void UpdateAllWidgets(Context context, TantifyTrack? track, bool isPlaying, Bitmap? artwork)
    {
        try
        {
            PersistWidgetSnapshot(context, track, isPlaying);

            var manager = AppWidgetManager.GetInstance(context);
            if (manager is null) return;

            var component = new ComponentName(context, Java.Lang.Class.FromType(typeof(SoundWeaverWidgetProvider)));
            var ids = manager.GetAppWidgetIds(component);
            if (ids is null || ids.Length == 0) return;

            var views = BuildRemoteViews(context, track, isPlaying, artwork);
            manager.UpdateAppWidget(ids, views);
        }
        catch { }
    }

    private static void PersistWidgetSnapshot(Context context, TantifyTrack? track, bool isPlaying)
    {
        try
        {
            var vm = App.CurrentMainViewModel;
            var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
            var editor = prefs?.Edit();
            if (editor is null) return;

            if (track is not null)
            {
                editor.PutString("title", track.Title);
                editor.PutString("artist", track.ArtistDisplay);
            }
            editor.PutBoolean("isPlaying", isPlaying);
            if (vm is not null)
            {
                editor.PutString("accentHex", vm.EffectiveAccentHex);
                editor.PutBoolean("isLight", vm.IsLightMode);
            }
            editor.Apply();
        }
        catch { }
    }

    private static RemoteViews BuildRemoteViews(Context context, TantifyTrack? track, bool isPlaying, Bitmap? artwork)
    {
        var vm = App.CurrentMainViewModel;
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);

        var title = !string.IsNullOrWhiteSpace(track?.Title)
            ? track!.Title
            : prefs?.GetString("title", "SoundWeaver") ?? "SoundWeaver";
        var artist = !string.IsNullOrWhiteSpace(track?.ArtistDisplay)
            ? track!.ArtistDisplay
            : prefs?.GetString("artist", "Tap to open player") ?? "Tap to open player";

        bool isSystemNight = (context.Resources?.Configuration?.UiMode & UiMode.NightMask) == UiMode.NightYes;
        bool isLight = vm is not null
            ? vm.IsLightMode
            : prefs?.GetBoolean("isLight", !isSystemNight) ?? !isSystemNight;

        var accentHex = vm?.EffectiveAccentHex ?? prefs?.GetString("accentHex", "#9366FF") ?? "#9366FF";
        var accentColor = global::Android.Graphics.Color.ParseColor("#9366FF");
        if (Avalonia.Media.Color.TryParse(accentHex, out var avColor))
        {
            accentColor = global::Android.Graphics.Color.Rgb(avColor.R, avColor.G, avColor.B);
        }

        var rv = new RemoteViews(context.PackageName, Resource.Layout.widget_soundweaver);
        rv.SetInt(Resource.Id.widget_root, "setBackgroundResource",
            isLight ? Resource.Drawable.widget_bg_light : Resource.Drawable.widget_bg_dark);

        var titleColor = isLight
            ? global::Android.Graphics.Color.ParseColor("#121212")
            : global::Android.Graphics.Color.ParseColor("#FFFFFF");
        var artistColor = isLight
            ? global::Android.Graphics.Color.ParseColor("#5F6368")
            : global::Android.Graphics.Color.ParseColor("#B3B3C6");

        rv.SetTextViewText(Resource.Id.widget_title, title);
        rv.SetTextColor(Resource.Id.widget_title, titleColor);
        rv.SetTextViewText(Resource.Id.widget_artist, artist);
        rv.SetTextColor(Resource.Id.widget_artist, artistColor);

        rv.SetInt(Resource.Id.widget_play_bg, "setColorFilter", accentColor.ToArgb());
        rv.SetInt(Resource.Id.widget_accent_bar, "setBackgroundColor", accentColor.ToArgb());

        rv.SetImageViewResource(Resource.Id.widget_prev,
            isLight ? Resource.Drawable.ic_media_previous_dark : Resource.Drawable.ic_media_previous);
        rv.SetImageViewResource(Resource.Id.widget_next,
            isLight ? Resource.Drawable.ic_media_next_dark : Resource.Drawable.ic_media_next);
        rv.SetImageViewResource(Resource.Id.widget_play_pause,
            isPlaying ? Resource.Drawable.ic_media_pause : Resource.Drawable.ic_media_play);

        if (artwork is not null && !artwork.IsRecycled)
        {
            var rounded = CreateRoundedBitmap(artwork, 24f);
            rv.SetImageViewBitmap(Resource.Id.widget_artwork, rounded ?? artwork);
        }
        else
        {
            rv.SetImageViewResource(Resource.Id.widget_artwork, Resource.Mipmap.icon);
        }

        var launchIntent = new Intent(context, typeof(MainActivity));
        launchIntent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.NewTask);
        var launchPending = PendingIntent.GetActivity(
            context, 200, launchIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        rv.SetOnClickPendingIntent(Resource.Id.widget_root, launchPending);
        rv.SetOnClickPendingIntent(Resource.Id.widget_artwork, launchPending);
        rv.SetOnClickPendingIntent(Resource.Id.widget_prev, CreateActionPending(context, MediaActionReceiver.ActionPrevious, 201));
        rv.SetOnClickPendingIntent(Resource.Id.widget_play_pause, CreateActionPending(context, MediaActionReceiver.ActionToggle, 202));
        rv.SetOnClickPendingIntent(Resource.Id.widget_next, CreateActionPending(context, MediaActionReceiver.ActionNext, 203));

        return rv;
    }

    private static PendingIntent? CreateActionPending(Context context, string action, int requestCode)
    {
        var intent = new Intent(context, typeof(MediaActionReceiver));
        intent.SetAction(action);
        return PendingIntent.GetBroadcast(
            context, requestCode, intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }

    private static Bitmap? CreateRoundedBitmap(Bitmap src, float radiusPx)
    {
        try
        {
            var w = Math.Max(1, src.Width);
            var h = Math.Max(1, src.Height);
            var output = Bitmap.CreateBitmap(w, h, Bitmap.Config.Argb8888!);
            using var canvas = new Canvas(output);
            using var paint = new Paint { AntiAlias = true };
            using var rectF = new RectF(0, 0, w, h);
            canvas.DrawARGB(0, 0, 0, 0);
            canvas.DrawRoundRect(rectF, radiusPx, radiusPx, paint);
            paint.SetXfermode(new PorterDuffXfermode(PorterDuff.Mode.SrcIn));
            canvas.DrawBitmap(src, 0, 0, paint);
            return output;
        }
        catch
        {
            return null;
        }
    }
}
#endif
