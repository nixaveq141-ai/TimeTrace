using System.ComponentModel;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Windows;
using TimeTrace.Core;
using TimeTrace.Storage;
using TimeTrace.Windows;
using Forms = System.Windows.Forms;

namespace TimeTrace.Desktop;

public partial class App : System.Windows.Application
{
    private SingleInstance? instance;
    private Forms.NotifyIcon? trayIcon;
    private Icon? trayApplicationIcon;
    private TrayContextMenu? trayMenu;
    private string? smokeHistoryPath;
    private bool exiting;
    private bool activationPending;
    private ResourceDictionary? highContrastTheme;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ApplySystemContrast();
        SystemParameters.StaticPropertyChanged += SystemParametersChanged;

        var smokeTest = e.Args is ["--smoke-test"];
        instance = new SingleInstance(smokeTest ? $"TimeTrace.Smoke.{Guid.NewGuid():N}" : "TimeTrace");
        if (!instance.IsPrimary)
        {
            var activated = instance.TryActivatePrimary();
            if (!activated)
            {
                NoticeWindow.Inform(null, "TimeTrace 已在运行", "请从系统托盘打开窗口。");
            }

            Shutdown(activated ? 0 : 1);
            return;
        }

        if (!smokeTest) instance.Listen(() => Dispatcher.BeginInvoke(ShowMainWindow));
        var restored = smokeTest ? default : await AccountSignInStore.RestoreAsync();
        var account = restored.Session;
        if (!smokeTest)
        {
            if (account is null)
            {
                var signIn = new SignInWindow();
                MainWindow = signIn;
                activationPending = false;
                if (signIn.ShowDialog() != true || signIn.Session is not { } authenticated)
                {
                    Shutdown();
                    return;
                }
                account = authenticated;
            }
        }

        if (!smokeTest)
        {
            try { TimeTrace.Desktop.MainWindow.ApplyLocation(); }
            catch { NoticeWindow.Inform(null,"迁移未完成","仍使用原库。请检查待恢复任务、目标目录权限和空间，或在设置中选择其他目录。"); }
        }
        var restoreMessage = smokeTest ? null : ApplyHistoryRestore();
        var temporarySettingsPath = smokeTest
            ? Path.Combine(Path.GetTempPath(), $"TimeTrace-setup-{Guid.NewGuid():N}.json") : null;
        var temporaryRecordingPath = temporarySettingsPath is null ? null : $"{temporarySettingsPath}.recording";
        smokeHistoryPath = temporarySettingsPath is null ? null : Path.ChangeExtension(temporarySettingsPath, ".history.db");
        var window = temporarySettingsPath is null ? new MainWindow() :
            new MainWindow(temporarySettingsPath, temporaryRecordingPath!, historyPath: smokeHistoryPath);
        MainWindow = window;
        if (account is not null) window.SetAccount(account, restored.Check);
        if (activationPending)
        {
            activationPending = false;
            window.Loaded += (_, _) => ShowMainWindow();
        }
        if (restoreMessage is not null)
            window.Loaded += (_, _) => NoticeWindow.Inform(window, "恢复本地数据", restoreMessage);
        window.Closing += HideOnClose;

        var openItem = new Forms.ToolStripMenuItem("打开 TimeTrace", null, (_, _) => ShowMainWindow())
        { Tag = TrayItemRole.Open };
        var stateItem = new Forms.ToolStripMenuItem { Enabled = false, Tag = TrayItemRole.Status };
        var toggleItem = new Forms.ToolStripMenuItem("", null, (_, _) => window.ToggleRecordingState());
        var recognizeItem = new Forms.ToolStripMenuItem("立即识别", null, (_, _) =>
        {
            ShowMainWindow();
            window.RequestRecognition();
        }) { Tag = TrayItemRole.Recognize };
        var exitItem = new Forms.ToolStripMenuItem("退出 TimeTrace", null, (_, _) => ExitApplication())
        { Tag = TrayItemRole.Exit };
        trayMenu = new TrayContextMenu
        {
            ShowImageMargin = false,
            Padding = new Forms.Padding(4)
        };
        trayMenu.Items.AddRange([stateItem, toggleItem, recognizeItem, new Forms.ToolStripSeparator(),
            openItem, new Forms.ToolStripSeparator(), exitItem]);
        trayMenu.Opening += (_, _) => SizeTrayMenu();
        ApplyTrayStyle();
        using (var iconStream = GetResourceStream(new Uri("Assets/TimeTrace.ico", UriKind.Relative)).Stream)
        {
            trayApplicationIcon = new Icon(iconStream, Forms.SystemInformation.SmallIconSize);
        }
        trayIcon = new Forms.NotifyIcon
        {
            Text = "TimeTrace",
            Icon = trayApplicationIcon,
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        window.Recording.Changed += UpdateTray;
        window.CapturePresentationChanged += UpdateTray;
        window.RecognizeNow.IsEnabledChanged += (_, _) => UpdateTray();
        UpdateTray();
        trayIcon.MouseDoubleClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };
        if (smokeTest) instance.Listen(() => Dispatcher.BeginInvoke(ShowMainWindow));

        if (smokeTest)
        {
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Opacity = 0;
            window.Loaded += CheckWindowLifecycle;
        }

        window.Show();
        if (!smokeTest)
        {
            _ = Dispatcher.BeginInvoke(window.ShowFirstModelSetup);
            _ = window.CheckForUpdatesAsync();
        }

        void CheckWindowLifecycle(object sender, RoutedEventArgs args)
        {
            window.Loaded -= CheckWindowLifecycle;
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    window.ShowFirstModelSetup();
                    var setup = window.ModelSettingsPage.Content as ModelSettingsView;
                    if (setup is null || window.SettingsNavigation.IsChecked != true ||
                        setup.SkipButton.Visibility != Visibility.Visible || window.OwnedWindows.Count != 0)
                    {
                        ExitApplication(1);
                        return;
                    }

                    setup.SkipButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    if (window.OverviewNavigation.IsChecked != true || window.ModelSettingsPage.Content is not null)
                    {
                        ExitApplication(1);
                        return;
                    }

                    window.SettingsNavigation.IsChecked = true;
                    window.ConfigureModelsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    if (window.ModelSettingsPage.Content is not ModelSettingsView settings || settings == setup ||
                        settings.SkipButton.Visibility == Visibility.Visible || window.OwnedWindows.Count != 0)
                    {
                        ExitApplication(1);
                        return;
                    }

                    settings.BackButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    if (window.ModelSettingsPage.Content is not null || window.SettingsNavigation.IsChecked != true)
                    {
                        ExitApplication(1);
                        return;
                    }
                }
                finally
                {
                    File.Delete(temporarySettingsPath!);
                }

                window.Close();
                if (window.IsVisible)
                {
                    ExitApplication(1);
                    return;
                }

                toggleItem.PerformClick();
                if (window.Recording.State != RecordingState.Recording || window.IsVisible ||
                    !Equals(window.ToggleRecording.Content, toggleItem.Text) || stateItem.Text != window.RecordingStatus.Text)
                {
                    ExitApplication(1);
                    return;
                }

                using (var pending = window.Recording.TryBegin(requiresRecording: true))
                {
                    toggleItem.PerformClick();
                    if (pending is null || !pending.Token.IsCancellationRequested ||
                        window.Recording.State != RecordingState.Paused || recognizeItem.Enabled || window.IsVisible ||
                        stateItem.Text != "记录已暂停" || stateItem.Text != window.RecordingStatus.Text)
                    {
                        ExitApplication(1);
                        return;
                    }

                    toggleItem.PerformClick();
                    if (window.Recording.State != RecordingState.Recording || !window.Recording.IsBusy)
                    {
                        ExitApplication(1);
                        return;
                    }
                }

                openItem.PerformClick();
                window.WindowState = WindowState.Minimized;
                openItem.PerformClick();
                if (!window.IsVisible || window.WindowState == WindowState.Minimized)
                {
                    ExitApplication(1);
                    return;
                }

                using var exitingAttempt = window.Recording.TryBegin(requiresRecording: true);
                exitItem.PerformClick();
                if (exitingAttempt?.Token.IsCancellationRequested != true || window.IsVisible == false ||
                    window.Recording.State != RecordingState.Exiting)
                {
                    Shutdown(1);
                }
            });
        }

        void UpdateTray()
        {
            stateItem.Text = window.RecordingDescription;
            trayIcon.Text = $"TimeTrace · {window.RecordingDescription}";
            toggleItem.Text = window.ToggleRecordingLabel;
            var recording = window.Recording.State == RecordingState.Recording;
            stateItem.Tag = recording ? TrayItemRole.Recording : TrayItemRole.Status;
            toggleItem.Tag = recording ? TrayItemRole.Pause : TrayItemRole.Start;
            toggleItem.Enabled = window.Recording.State != RecordingState.Exiting;
            recognizeItem.Enabled = window.RecognizeNow.IsEnabled;
            trayMenu.Invalidate();
        }
    }

    private static string? ApplyHistoryRestore()
    {
        try
        {
            var rollback = new HistoryBackup(TimeTrace.Desktop.MainWindow.DefaultHistoryPath).ApplyPendingRestore();
            return rollback switch
            {
                null => null,
                "" => "活动与报告已恢复。",
                _ => $"活动与报告已恢复。恢复前的备份保存在：\n{rollback}"
            };
        }
        catch (Exception error) when (ActivityTimelineView.IsStoreFailure(error) || error is InvalidDataException)
        {
            return "无法完成恢复。待恢复备份仍保留，自动云备份已暂停。检查磁盘空间和文件占用后重启重试，或在设置中取消待恢复。";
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
        if (MainWindow is null)
        {
            activationPending = true;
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
            if (MainWindow is MainWindow window)
            {
                _ = ObserveSessionEndingAsync(window);
            }
        }
    }

    internal void SignOut() => ExitApplication();

    private static async Task ObserveSessionEndingAsync(MainWindow window)
    {
        try { await window.StopRecording(); }
        catch (Exception error) { Debug.WriteLine(error.GetType().Name); }
    }

    private async void ExitApplication(int exitCode = 0)
    {
        if (exiting)
        {
            return;
        }

        exiting = true;
        try
        {
            if (MainWindow is MainWindow window)
                await window.StopRecording().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception error)
        {
            Debug.WriteLine(error.GetType().Name);
            exitCode = 1;
        }
        finally { Shutdown(exitCode); }
    }

    private void SystemParametersChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(SystemParameters.HighContrast)) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            ApplySystemContrast();
            ApplyTrayStyle();
        });
    }

    private void ApplySystemContrast()
    {
        if (SystemParameters.HighContrast && highContrastTheme is null)
        {
            highContrastTheme = new ResourceDictionary { Source = new Uri("Themes/HighContrast.xaml", UriKind.Relative) };
            Resources.MergedDictionaries.Add(highContrastTheme);
        }
        else if (!SystemParameters.HighContrast && highContrastTheme is not null)
        {
            Resources.MergedDictionaries.Remove(highContrastTheme);
            highContrastTheme = null;
        }
    }

    private void ApplyTrayStyle()
    {
        if (trayMenu is null) return;
        trayMenu.DropShadowEnabled = SystemParameters.HighContrast;
        if (SystemParameters.HighContrast)
            trayMenu.RenderMode = Forms.ToolStripRenderMode.System;
        else
            trayMenu.Renderer = new TrayMenuRenderer();
        SizeTrayMenu();
    }

    private void SizeTrayMenu()
    {
        if (trayMenu is null) return;
        var scale = trayMenu.DeviceDpi / 96f;
        var styled = trayMenu.Renderer is TrayMenuRenderer;
        int Scale(int value) => (int)Math.Round(value * scale);
        trayMenu.Padding = new Forms.Padding(Scale(5));
        trayMenu.MinimumSize = new System.Drawing.Size(Scale(192), 0);
        foreach (var item in trayMenu.Items.OfType<Forms.ToolStripMenuItem>())
            item.Padding = new Forms.Padding(Scale(styled ? 34 : 8), Scale(8), Scale(12), Scale(8));
        trayMenu.UpdateOutline();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= SystemParametersChanged;
        trayIcon?.Dispose();
        trayApplicationIcon?.Dispose();
        trayMenu?.Dispose();
        instance?.Dispose();
        if (smokeHistoryPath is not null) File.Delete(smokeHistoryPath);
        base.OnExit(e);
    }
}
