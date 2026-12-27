using System.IO;
using System.Windows;
using TimeTrace.Storage;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private const string BackupFilter = "TimeTrace 备份 (*.timetrace-backup)|*.timetrace-backup";

    private void UpdateBackupStatus()
    {
        var pending = new HistoryBackup(historyPath).HasPendingRestore;
        CancelHistoryRestore.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        BackupStatus.Text = pending ? "已准备恢复。请从托盘退出 TimeTrace 后重新打开，或取消待恢复。" : "";
    }

    private async void ExportHistoryBackupClicked(object sender, RoutedEventArgs args)
    {
        var dialog = new SaveFileDialog
        {
            Filter = BackupFilter, DefaultExt = ".timetrace-backup", AddExtension = true, OverwritePrompt = true,
            FileName = $"TimeTrace-{DateTime.Now:yyyyMMdd-HHmmss}.timetrace-backup"
        };
        if (dialog.ShowDialog(this) != true) return;
        await RunBackupOperationAsync(() =>
        {
            _ = new SqliteHistory(historyPath);
            new HistoryBackup(historyPath).Export(dialog.FileName);
        }, "备份已保存。");
    }

    private async void StageHistoryRestoreClicked(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = BackupFilter, CheckFileExists = true };
        if (dialog.ShowDialog(this) != true ||
            !NoticeWindow.Confirm(this, "恢复本地数据",
                "下次启动时，备份将替换现有活动和报告。恢复前会保留一份当前数据的备份。",
                "准备恢复", destructive: true))
            return;

        await RunBackupOperationAsync(() => new HistoryBackup(historyPath).StageRestore(dialog.FileName), null);
    }

    private async void CancelHistoryRestoreClicked(object sender, RoutedEventArgs args) =>
        await RunBackupOperationAsync(() => new HistoryBackup(historyPath).CancelRestore(), "已取消待恢复。");

    private async Task RunBackupOperationAsync(Action operation, string? message)
    {
        if (stopping || !BackupActions.IsEnabled || !SpaceActions.IsEnabled)
        {
            BackupStatus.Text = "请等待当前备份或存储操作结束后再试。";
            return;
        }
        BackupActions.IsEnabled = false;
        BackupStatus.Text = "正在处理本地数据…";
        try
        {
            localBackupTask = Task.Run(operation);
            await localBackupTask;
            UpdateBackupStatus();
            if (message is not null) BackupStatus.Text = message;
        }
        catch (Exception error) when (ActivityTimelineView.IsStoreFailure(error) || error is ArgumentException or InvalidDataException)
        {
            UpdateBackupStatus();
            var failure = error is InvalidDataException ? error.Message : "操作失败，请检查文件、访问权限和可用空间。";
            BackupStatus.Text = string.IsNullOrEmpty(BackupStatus.Text) ? failure : $"{failure} {BackupStatus.Text}";
        }
        finally { BackupActions.IsEnabled = true; }
    }
}
