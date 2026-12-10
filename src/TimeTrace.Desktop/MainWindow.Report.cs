using System.Windows;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private ReportPreviewWindow? reportPreviewWindow;

    private void OpenReportPreview(object sender, RoutedEventArgs args)
    {
        if (reportPreviewWindow is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        try
        {
            RefreshDesktopStatus();
            var window = new ReportPreviewWindow(History, TimeZoneInfo.Local) { Owner = this };
            reportPreviewWindow = window;
            window.Closed += (_, _) => reportPreviewWindow = null;
            window.Show();
        }
        catch (Exception error) when (IsHistoryFailure(error))
        {
            System.Windows.MessageBox.Show(this, "暂时无法打开本地活动库，请重试。", "报告依据预览",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
