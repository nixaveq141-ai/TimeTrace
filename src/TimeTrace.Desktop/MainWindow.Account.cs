using System.IO;
using System.Net.Http;
using System.Net;
using System.Windows;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private AccountSession? session;
    private bool accountActionActive;
    private CancellationTokenSource? cloudDownload;

    private void CancelCloudDownloadClicked(object sender, RoutedEventArgs e) => cloudDownload?.Cancel();

    internal void SetAccount(AccountSession account)
    {
        session = account;
        AccountEmail.Text = account.Email;
        InitializeAutoCloudBackup(account);
    }
    private async void AccountClick(object sender, RoutedEventArgs e)
    {
        if (accountActionActive || !BackupActions.IsEnabled || !SpaceActions.IsEnabled)
        {
            AccountStatus.Text = "请等待当前操作结束。";
            return;
        }

        accountActionActive = true;
        try { await RunAccountActionAsync((string)((System.Windows.Controls.Button)sender).Tag); }
        finally { accountActionActive = false; }
    }

    private async Task RunAccountActionAsync(string action)
    {
        if (action=="logout")
        {
            if (!BackupActions.IsEnabled || !SpaceActions.IsEnabled) return;
            try { AccountSignInStore.Clear(); }
            catch (System.ComponentModel.Win32Exception)
            {
                AccountStatus.Text = "无法清除 Windows 保存的登录状态，请重试。";
                return;
            }
            AccountPanel.IsEnabled = false;
            if (session is { } signedIn)
            {
                try { await AccountSignInStore.RevokeAsync(signedIn); }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { }
            }
            session = null;
            ((App)System.Windows.Application.Current).SignOut();
            return;
        }
        if (session is not { } account) return;

        var delete = action == "delete-backup";
        if (!BackupActions.IsEnabled || !SpaceActions.IsEnabled)
        { AccountStatus.Text = "请等待本地操作结束。"; return; }

        var backup = new HistoryBackup(historyPath);
        if (action=="download" && backup.HasPendingRestore)
        { AccountStatus.Text="请先处理已有的待恢复任务。"; return; }
        var (title, detail, confirm) = action switch
        {
            "upload" => ("替换云备份", "上传本机完整活动库和报告，覆盖该账号旧备份。服务器可解密，电脑上的其他使用者的记录也可能包含在内。", "确认上传"),
            "delete-backup" => ("删除云备份", "关闭本机对该账号的自动备份，并删除当前云备份。本机历史、账号和已经下载的待恢复快照会保留。", "删除云备份"),
            _ => ("恢复全部历史", "完全退出并重启后将替换本机历史和报告，不会合并。", "准备恢复")
        };
        if (!NoticeWindow.Confirm(this, title, $"{account.Email} · {AccountSession.Server.Host}\n{detail}", confirm, true)) return;
        if (delete && autoBackupEnabled && !ChangeAutoBackup(false)) return;
        if (action != "download")
        {
            await RunCloudOperationAsync(account, action, CancellationToken.None);
            return;
        }
        using var request = new CancellationTokenSource();
        cloudDownload = request;
        CancelCloudDownload.Visibility = Visibility.Visible;
        try { await RunCloudOperationAsync(account, action, request.Token); }
        finally
        {
            cloudDownload = null;
            CancelCloudDownload.Visibility = Visibility.Collapsed;
        }
    }

    private async Task RunCloudOperationAsync(AccountSession account, string action, CancellationToken token,
        bool automatic = false)
    {
        var upload = action == "upload";
        var delete = action == "delete-backup";
        var download = action == "download";
        using var deadline = download ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
        deadline?.CancelAfter(TimeSpan.FromMinutes(5));
        var backup = new HistoryBackup(historyPath);
        var temp = Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".timetrace-backup");
        if (!automatic) AccountPanel.IsEnabled=false;
        BackupActions.IsEnabled=SpaceActions.IsEnabled=false;
        AccountStatus.Text="正在处理…";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(AccountSession.Server, action));
            request.Headers.Authorization = new("Bearer", account.Token);
            if (upload)
            {
                _ = History;
                await Task.Run(() => backup.Export(temp), token);
                token.ThrowIfCancellationRequested();
                if (new FileInfo(temp).Length > CloudBackupDownload.MaxBytes)
                { AccountStatus.Text = "快照超出 256 MiB 上限，请使用本地备份。"; return; }
                request.Content = new StreamContent(File.OpenRead(temp));
            }
            using var response = await AccountSession.Client.SendAsync(request,
                download ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                deadline?.Token ?? token);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                AccountStatus.Text = "登录已失效，请退出登录后重新打开 TimeTrace。";
                if (automatic) nextAutoBackup = DateTimeOffset.MaxValue;
                return;
            }
            if (action == "download" && response.StatusCode == HttpStatusCode.NotFound)
            {
                AccountStatus.Text = "此账号目前没有可恢复的云备份。";
                return;
            }
            response.EnsureSuccessStatusCode();
            if (upload) RecordCloudUpload();
            if (action=="download")
            {
                await CloudBackupDownload.CopyAsync(response.Content, temp, CloudBackupDownload.MaxBytes, deadline!.Token);
                deadline.Token.ThrowIfCancellationRequested();
                CancelCloudDownload.Visibility = Visibility.Collapsed;
                AccountStatus.Text = "正在核验备份…";
                await Task.Run(()=>backup.StageRestore(temp));
                UpdateBackupStatus();
            }
            AccountStatus.Text = delete ? "此账号已无云备份。" : upload ? "云备份已更新。" :
                "已准备恢复，请从托盘退出并重启。可在本地备份与恢复中取消。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { AccountStatus.Text = download ? "已取消下载。" : "已停止自动上传。"; }
        catch (OperationCanceledException) when (download)
        { AccountStatus.Text = "下载超时，请重试。"; }
        catch (InvalidDataException) when (download)
        { AccountStatus.Text = "备份大小或文件格式无效，未创建待恢复任务。"; }
        catch { AccountStatus.Text = automatic ? "自动备份失败，30 分钟后重试。" : "操作失败。请检查网络或退出后重新登录。"; }
        finally
        {
            if (!automatic) AccountPanel.IsEnabled=true;
            BackupActions.IsEnabled=SpaceActions.IsEnabled=true;
            try { File.Delete(temp); }
            catch { AccountStatus.Text+=$" 请手动删除临时快照 {temp}"; }
        }
    }
}
