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

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        TantifyAudioPlayer.DefaultEngineFactory = () => new AndroidMediaAudioEngine(this);
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
#endif
