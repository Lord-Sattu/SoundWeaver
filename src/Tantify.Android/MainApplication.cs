#if ANDROID
using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace Tantify.Android;

[Application]
public sealed class MainApplication : AvaloniaAndroidApplication<Tantify.UI.App>
{
    public MainApplication(IntPtr handle, JniHandleOwnership transfer)
        : base(handle, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        => base.CustomizeAppBuilder(builder).WithInterFont();
}
#endif
