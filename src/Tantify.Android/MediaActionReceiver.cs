#if ANDROID
using Android.App;
using Android.Content;
using Android.Views;
using Avalonia.Threading;
using Tantify.UI;

namespace Tantify.Android;

[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class MediaActionReceiver : BroadcastReceiver
{
    public const string ActionPlay = "com.tantitunes.app.ACTION_PLAY";
    public const string ActionPause = "com.tantitunes.app.ACTION_PAUSE";
    public const string ActionToggle = "com.tantitunes.app.ACTION_TOGGLE";
    public const string ActionNext = "com.tantitunes.app.ACTION_NEXT";
    public const string ActionPrevious = "com.tantitunes.app.ACTION_PREVIOUS";
    public const string ActionDismiss = "com.tantitunes.app.ACTION_DISMISS";

    public override void OnReceive(Context? context, Intent? intent)
    {
        var action = intent?.Action;
        if (action is null) return;

        Dispatcher.UIThread.Post(() =>
        {
            var vm = App.CurrentMainViewModel;
            if (vm is null)
            {
                if (context is not null && action is ActionPlay or ActionToggle or ActionNext or ActionPrevious)
                {
                    try
                    {
                        var launch = new Intent(context, typeof(MainActivity));
                        launch.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop | ActivityFlags.ClearTop);
                        launch.PutExtra("widget_action", action);
                        context.StartActivity(launch);
                    }
                    catch { }
                }
                return;
            }

            switch (action)
            {
                case ActionPlay:
                    if (!vm.IsPlaying) vm.TogglePlayPauseCommand.Execute(null);
                    break;
                case ActionPause:
                    if (vm.IsPlaying) vm.TogglePlayPauseCommand.Execute(null);
                    break;
                case ActionToggle:
                    vm.TogglePlayPauseCommand.Execute(null);
                    break;
                case ActionNext:
                    vm.NextCommand.Execute(null);
                    break;
                case ActionPrevious:
                    vm.PreviousCommand.Execute(null);
                    break;
                case ActionDismiss:
                    if (vm.IsPlaying) vm.TogglePlayPauseCommand.Execute(null);
                    if (context is not null)
                    {
                        MediaNotificationManager.Cancel(context);
                    }
                    break;
            }
        });
    }
}

/// <summary>
/// Receives hardware/Bluetooth/lock-screen gesture media button events
/// (e.g. Realme UI / Oppo ColorOS screen-off draw gestures &lt;, &gt;, ||).
/// </summary>
[BroadcastReceiver(Name = "com.tantitunes.app.MediaButtonReceiver", Enabled = true, Exported = true)]
[IntentFilter(new[] { Intent.ActionMediaButton })]
public sealed class MediaButtonReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (!string.Equals(intent?.Action, Intent.ActionMediaButton, StringComparison.Ordinal))
            return;

        KeyEvent? keyEvent = null;
        try
        {
            keyEvent = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? intent!.GetParcelableExtra(Intent.ExtraKeyEvent, Java.Lang.Class.FromType(typeof(KeyEvent))) as KeyEvent
#pragma warning disable CS0618
                : intent!.GetParcelableExtra(Intent.ExtraKeyEvent) as KeyEvent;
#pragma warning restore CS0618
        }
        catch { }

        if (keyEvent is null || keyEvent.Action != KeyEventActions.Down || keyEvent.RepeatCount > 0)
            return;

        HandleMediaKeyCode(keyEvent.KeyCode);
    }

    public static bool HandleMediaKeyCode(Keycode keyCode)
    {
        switch (keyCode)
        {
            case Keycode.MediaPlayPause:
            case Keycode.Headsethook:
                Dispatcher.UIThread.Post(() => App.CurrentMainViewModel?.TogglePlayPauseCommand.Execute(null));
                return true;
            case Keycode.MediaPlay:
                Dispatcher.UIThread.Post(() =>
                {
                    var vm = App.CurrentMainViewModel;
                    if (vm is not null && !vm.IsPlaying)
                        vm.TogglePlayPauseCommand.Execute(null);
                });
                return true;
            case Keycode.MediaPause:
                Dispatcher.UIThread.Post(() =>
                {
                    var vm = App.CurrentMainViewModel;
                    if (vm is not null && vm.IsPlaying)
                        vm.TogglePlayPauseCommand.Execute(null);
                });
                return true;
            case Keycode.MediaNext:
                Dispatcher.UIThread.Post(() => App.CurrentMainViewModel?.NextCommand.Execute(null));
                return true;
            case Keycode.MediaPrevious:
                Dispatcher.UIThread.Post(() => App.CurrentMainViewModel?.PreviousCommand.Execute(null));
                return true;
            case Keycode.MediaStop:
                Dispatcher.UIThread.Post(() =>
                {
                    var vm = App.CurrentMainViewModel;
                    if (vm is not null && vm.IsPlaying)
                        vm.TogglePlayPauseCommand.Execute(null);
                });
                return true;
            default:
                return false;
        }
    }
}
#endif
