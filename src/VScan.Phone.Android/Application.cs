using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace VScan.Phone;

[Application]
public class PhoneApplication : AvaloniaAndroidApplication<global::VScan.Phone.App>
{
    protected PhoneApplication(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        => base.CustomizeAppBuilder(builder).WithInterFont();
}
