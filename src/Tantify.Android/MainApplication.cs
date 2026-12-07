#if ANDROID
using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Tantify.Core.Services.AudioPlayer;

namespace Tantify.Android;

[Application(
    Label = "SoundWeaver",
    Icon = "@mipmap/icon",
    RoundIcon = "@mipmap/icon_round")]
public sealed class MainApplication : AvaloniaAndroidApplication<Tantify.UI.App>
{
    public MainApplication(IntPtr handle, JniHandleOwnership transfer)
        : base(handle, transfer)
    {
    }

    public override void OnCreate()
    {
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"[SoundWeaver AndroidUnhandled] {e.Exception}");
            if (e.Exception is OperationCanceledException)
                e.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"[SoundWeaver AppDomainUnhandled] {e.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"[SoundWeaver UnobservedTask] {e.Exception}");
            e.SetObserved();
        };

        base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        TantifyAudioPlayer.DefaultEngineFactory = () => new AndroidMediaAudioEngine(this);
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
#endif
