using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using VScan.Phone.Services;
using VScan.Phone.Views;

namespace VScan.Phone;

public partial class App : global::Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        PhoneServices.Session = new PhoneSession(Android.App.Application.Context);

        if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            activity.MainViewFactory = () => new MainView(PhoneServices.Session);
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            singleView.MainView = new MainView(PhoneServices.Session);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
