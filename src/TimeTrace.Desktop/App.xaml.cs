using System.Windows;

namespace TimeTrace.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;

        if (e.Args is ["--smoke-test"])
        {
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Opacity = 0;
            window.Loaded += (_, _) => Shutdown(0);
        }

        window.Show();
    }
}
