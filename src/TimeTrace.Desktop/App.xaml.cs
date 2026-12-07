using System.ComponentModel;
using System.Drawing;
using System.Windows;
using TimeTrace.Windows;
using Forms = System.Windows.Forms;

namespace TimeTrace.Desktop;

public partial class App : System.Windows.Application
{
    private SingleInstance? instance;
    private Forms.NotifyIcon? trayIcon;
    private Forms.ContextMenuStrip? trayMenu;
    private bool exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var smokeTest = e.Args is ["--smoke-test"];
        instance = new SingleInstance(smokeTest ? $"TimeTrace.Smoke.{Guid.NewGuid():N}" : "TimeTrace");
        if (!instance.IsPrimary)
        {
            var activated = instance.TryActivatePrimary();
            if (!activated)
            {
                System.Windows.MessageBox.Show("TimeTrace 已在运行。请从系统托盘打开窗口。", "TimeTrace");
            }

            Shutdown(activated ? 0 : 1);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Closing += HideOnClose;

        var openItem = new Forms.ToolStripMenuItem("打开 TimeTrace", null, (_, _) => ShowMainWindow());
        var exitItem = new Forms.ToolStripMenuItem("退出 TimeTrace", null, (_, _) => ExitApplication());
        trayMenu = new Forms.ContextMenuStrip();
        trayMenu.Items.AddRange([openItem, exitItem]);
        trayIcon = new Forms.NotifyIcon
        {
            Text = "TimeTrace",
            Icon = SystemIcons.Application,
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        trayIcon.MouseDoubleClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };
        instance.Listen(() => Dispatcher.BeginInvoke(ShowMainWindow));

        if (smokeTest)
        {
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Opacity = 0;
            window.Loaded += CheckWindowLifecycle;
        }

        window.Show();

        void CheckWindowLifecycle(object sender, RoutedEventArgs args)
        {
            window.Loaded -= CheckWindowLifecycle;
            Dispatcher.BeginInvoke(() =>
            {
                window.Close();
                if (window.IsVisible)
                {
                    ExitApplication(1);
                    return;
                }

                openItem.PerformClick();
                window.WindowState = WindowState.Minimized;
                openItem.PerformClick();
                if (!window.IsVisible || window.WindowState == WindowState.Minimized)
                {
                    ExitApplication(1);
                    return;
                }

                exitItem.PerformClick();
            });
        }
    }

    private void HideOnClose(object? sender, CancelEventArgs args)
    {
        if (!exiting)
        {
            args.Cancel = true;
            MainWindow.Hide();
        }
    }

    private void ShowMainWindow()
    {
        if (exiting)
        {
            return;
        }

        MainWindow.Show();
        if (MainWindow.WindowState == WindowState.Minimized)
        {
            MainWindow.WindowState = WindowState.Normal;
        }

        MainWindow.Activate();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (!e.Cancel)
        {
            exiting = true;
        }
    }

    private void ExitApplication(int exitCode = 0)
    {
        exiting = true;
        (MainWindow as MainWindow)?.CancelCapture();
        Shutdown(exitCode);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        trayIcon?.Dispose();
        trayMenu?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
