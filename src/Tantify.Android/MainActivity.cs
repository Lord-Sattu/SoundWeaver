#if ANDROID
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using AndroidX.Activity;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using Avalonia.Android;
using Tantify.UI;
using Tantify.UI.ViewModels;

namespace Tantify.Android;

[Activity(
    Name = "com.tantitunes.app.MainActivity",
    Label = "SoundWeaver",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@mipmap/icon",
    RoundIcon = "@mipmap/icon_round",
    MainLauncher = false,
    Exported = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public sealed class MainActivity : AvaloniaMainActivity
{
    private bool _permissionsRequested;
    private const int CombinedPermissionRequestCode = 1001;
    private AndroidPlatformServices? _platformServices;
    private BackNavigationCallback? _backCallback;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        _platformServices = new AndroidPlatformServices(this);
        App.PlatformServicesFactory = _ => _platformServices;

        base.OnCreate(savedInstanceState);

        _backCallback = new BackNavigationCallback(this);
        OnBackPressedDispatcher.AddCallback(this, _backCallback);

        MediaNotificationManager.Initialize(this);
        MainViewModel.ShowToastAction = msg =>
        {
            RunOnUiThread(() => Toast.MakeText(this, msg, ToastLength.Short)?.Show());
        };
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        _platformServices?.HandleActivityResult(requestCode, resultCode, data);
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (_backCallback is not null)
            _backCallback.Enabled = true;

        _platformServices?.NotifySystemAccentChanged();
        if (App.CurrentMainViewModel is { } activeVm)
        {
            SoundWeaverWidgetProvider.UpdateAllWidgets(this, activeVm.CurrentTrack, activeVm.IsPlaying, MediaNotificationManager.CurrentArtworkBitmap);
        }

        if (!_permissionsRequested)
        {
            _permissionsRequested = true;
            RequestAppPermissionsOnce();
        }
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is not null && e.Action == KeyEventActions.Down && e.RepeatCount == 0 &&
            MediaButtonReceiver.HandleMediaKeyCode(e.KeyCode))
        {
            return true;
        }
        return base.DispatchKeyEvent(e);
    }

    private sealed class BackNavigationCallback : OnBackPressedCallback
    {
        private readonly MainActivity _activity;

        public BackNavigationCallback(MainActivity activity) : base(true)
        {
            _activity = activity;
        }

        public override void HandleOnBackPressed()
        {
            if (App.CurrentMainViewModel?.TryHandleBackNavigation() == true)
            {
                return;
            }

            Enabled = false;
            try
            {
                _activity.OnBackPressedDispatcher.OnBackPressed();
            }
            catch
            {
                _activity.Finish();
            }
        }
    }

    private void RequestAppPermissionsOnce()
    {
        try
        {
            var needed = new List<string>();
            var audioPermission = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? Manifest.Permission.ReadMediaAudio
                : Manifest.Permission.ReadExternalStorage;

            if (ContextCompat.CheckSelfPermission(this, audioPermission) != Permission.Granted)
            {
                needed.Add(audioPermission);
            }

            if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
                ContextCompat.CheckSelfPermission(this, Manifest.Permission.PostNotifications) != Permission.Granted)
            {
                needed.Add(Manifest.Permission.PostNotifications);
            }

            if (needed.Count > 0)
            {
                ActivityCompat.RequestPermissions(this, needed.ToArray(), CombinedPermissionRequestCode);
            }
        }
        catch { }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != CombinedPermissionRequestCode) return;

        try
        {
            var audioPermission = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? Manifest.Permission.ReadMediaAudio
                : Manifest.Permission.ReadExternalStorage;

            for (int i = 0; i < permissions.Length && i < grantResults.Length; i++)
            {
                if (permissions[i] == audioPermission && grantResults[i] == Permission.Granted)
                {
                    if (App.CurrentMainViewModel is { } vm)
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = vm.EnsureInitialLocalScanIfEmptyAsync());
                    }
                    break;
                }
            }
        }
        catch { }
    }
}
#endif
