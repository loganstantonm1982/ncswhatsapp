using System.Windows;

namespace Ncs.Connect.Desktop;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e); ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Preferences.Current = Preferences.Load(); Locale.Apply(Preferences.Current.Language);
        var login = new SignInWindow(); MainWindow = login; login.Show();
    }
}
