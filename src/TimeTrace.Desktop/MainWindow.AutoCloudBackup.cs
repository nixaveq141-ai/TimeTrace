using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private sealed record AutoBackupPreference(bool Enabled, DateTimeOffset? LastUpload);
    private static readonly TimeSpan AutoBackupInterval = TimeSpan.FromDays(1);
    private readonly DispatcherTimer autoBackupTimer = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMinutes(1) };
    private CancellationTokenSource? autoBackupRequest;
    private Task autoBackupTask = Task.CompletedTask;
    private DateTimeOffset nextAutoBackup;
    private DateTimeOffset? lastCloudUpload;
    private string? autoBackupPath;
    private bool autoBackupEnabled;

    private void InitializeAutoCloudBackup(AccountSession account)
    {
        var id = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(AccountSession.Server.AbsoluteUri + account.Email)));
        autoBackupPath = Path.ChangeExtension(historyPath, $"cloud-auto-{id}.json");
        try
        {
            if (File.Exists(autoBackupPath) &&
                JsonSerializer.Deserialize<AutoBackupPreference>(File.ReadAllText(autoBackupPath)) is { } preference)
            {
                autoBackupEnabled = preference.Enabled;
                lastCloudUpload = preference.LastUpload;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            AutoCloudStatus.Text = "无法读取自动备份设置，自动上传已关闭。";
        }

        AutoCloudBackup.IsChecked = autoBackupEnabled;
        autoBackupTimer.Tick += (_, _) => TickAutoCloudBackup();
        if (autoBackupEnabled) ScheduleAutoCloudBackup();
    }

    private void AutoCloudBackupClicked(object sender, RoutedEventArgs args)
    {
        var enabled = AutoCloudBackup.IsChecked == true;
        if (enabled && (session is not { } account || !NoticeWindow.Confirm(this, "开启自动云备份",
            $"{account.Email} · {AccountSession.Server.Host}\n" +
            "TimeTrace 运行期间会自动上传本机完整历史和报告，覆盖此账号的上一份备份。" +
            "服务器可以解密。同一账号建议只在一台电脑开启自动备份。", "开启自动备份")))
        {
            AutoCloudBackup.IsChecked = autoBackupEnabled;
            return;
        }
        ChangeAutoBackup(enabled);
    }

    private bool ChangeAutoBackup(bool enabled)
    {
        if (!SaveAutoBackupPreference(new(enabled, lastCloudUpload)))
        {
            AutoCloudStatus.Text = "无法保存自动备份设置，原设置仍有效。";
            AutoCloudBackup.IsChecked = autoBackupEnabled;
            return false;
        }

        autoBackupEnabled = enabled;
        AutoCloudBackup.IsChecked = enabled;
        if (enabled)
        {
            ScheduleAutoCloudBackup();
        }
        else
        {
            autoBackupTimer.Stop();
            autoBackupRequest?.Cancel();
            AutoCloudStatus.Text = "自动备份已关闭。";
        }
        return true;
    }

    private void ScheduleAutoCloudBackup()
    {
        nextAutoBackup = lastCloudUpload.GetValueOrDefault() + AutoBackupInterval;
        AutoCloudStatus.Text = nextAutoBackup <= DateTimeOffset.UtcNow
            ? "已开启，将在程序运行时上传。"
            : $"下次可上传时间：{nextAutoBackup.ToLocalTime():g}。";
        autoBackupTimer.Start();
    }

    private void TickAutoCloudBackup()
    {
        var now = DateTimeOffset.UtcNow;
        if (stopping || !autoBackupEnabled || accountCheck.State != AccountConnectivity.Verified ||
            session is not { } account || accountActionActive || now < nextAutoBackup ||
            !BackupActions.IsEnabled || !SpaceActions.IsEnabled || new HistoryBackup(historyPath).HasPendingRestore)
            return;

        accountActionActive = true;
        nextAutoBackup = now.AddMinutes(30);
        autoBackupTask = RunAutoCloudBackupAsync(account);
    }

    private async Task RunAutoCloudBackupAsync(AccountSession account)
    {
        using var request = new CancellationTokenSource();
        autoBackupRequest = request;
        try { await RunCloudOperationAsync(account, "upload", request.Token, automatic: true); }
        finally
        {
            autoBackupRequest = null;
            accountActionActive = false;
        }
    }

    private void RecordCloudUpload()
    {
        lastCloudUpload = DateTimeOffset.UtcNow;
        if (!autoBackupEnabled) return;

        nextAutoBackup = lastCloudUpload.Value + AutoBackupInterval;
        AutoCloudStatus.Text = SaveAutoBackupPreference(new(true, lastCloudUpload))
            ? $"下次可上传时间：{nextAutoBackup.ToLocalTime():g}。"
            : "备份已上传，但无法保存上次上传时间。";
    }

    private bool SaveAutoBackupPreference(AutoBackupPreference preference)
    {
        if (autoBackupPath is not { } path) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".new";
            File.WriteAllText(temporary, JsonSerializer.Serialize(preference));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private Task StopAutoCloudBackup()
    {
        autoBackupTimer.Stop();
        autoBackupRequest?.Cancel();
        return autoBackupTask;
    }
}
