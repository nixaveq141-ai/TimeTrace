using System.IO;
using System.Net.Http;
using System.Net;
using System.Windows;
using System.Windows.Threading;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private AccountSession? session;
    private bool accountActionActive;
    private CancellationTokenSource? manualCloudRequest;
    private CancellationTokenSource? accountRefreshRequest;
    private readonly DispatcherTimer accountRefresh = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
    private AccountCheck accountCheck;
    private DateTimeOffset nextAccountCheck;

    private void CancelCloudTransferClicked(object sender, RoutedEventArgs e) => manualCloudRequest?.Cancel();

    internal void SetAccount(AccountSession account, AccountCheck check = default)
    {
        session = account;
        AccountEmail.Text = account.Email;
        SetAccountConnectivity(check);
        accountRefresh.Tick += async (_, _) => await RecheckAccountAsync();
        accountRefresh.Start();
        InitializeAutoCloudBackup(account);
    }

    private void SetAccountConnectivity(AccountCheck check)
    {
        accountCheck = check;
        var earliest = DateTimeOffset.UtcNow.AddSeconds(30);
        nextAccountCheck = check.RetryAt is { } retry && retry > earliest ? retry : earliest;
        AccountConnectionStatus.Text = check.State switch
        {
            AccountConnectivity.Verified => "已在线验证。",
            AccountConnectivity.Offline => "网络不可用，可继续使用本机历史。",
            AccountConnectivity.RateLimited => "云服务请求受限，稍后自动复核。",
            AccountConnectivity.Expired => "登录已失效，可继续使用本机历史。请退出登录后重新打开 TimeTrace。",
            _ => "云服务暂不可用，可继续使用本机历史。"
        };
    }

    private async Task RecheckAccountAsync()
    {
        if (stopping || accountActionActive || accountRefreshRequest is not null || session is not { } current ||
            accountCheck.State is AccountConnectivity.Verified or AccountConnectivity.Expired ||
            DateTimeOffset.UtcNow < nextAccountCheck) return;
        using var request = new CancellationTokenSource();
        accountRefreshRequest = request;
        try
        {
            var check = await AccountSignInStore.VerifyAsync(current, cancellation: request.Token);
            if (!stopping && session == current && !accountActionActive) SetAccountConnectivity(check);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { accountRefreshRequest = null; }
    }
    private async void AccountClick(object sender, RoutedEventArgs e)
    {
        if (stopping || accountActionActive || !BackupActions.IsEnabled || !SpaceActions.IsEnabled)
        {
            AccountStatus.Text = "请等待当前操作结束。";
            return;
        }

        accountActionActive = true;
        using var request = new CancellationTokenSource();
        manualCloudRequest = request;
        try
        {
            manualCloudTask = RunAccountActionAsync((string)((System.Windows.Controls.Button)sender).Tag, request.Token);
            await manualCloudTask;
        }
        finally
        {
            manualCloudRequest = null;
            accountActionActive = false;
        }
    }

    private async Task RunAccountActionAsync(string action, CancellationToken token)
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
                try { await AccountSignInStore.RevokeAsync(signedIn, token); }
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
        if (stopping || token.IsCancellationRequested) return;
        if (delete && autoBackupEnabled && !ChangeAutoBackup(false)) return;
        CancelCloudTransfer.Visibility = delete ? Visibility.Collapsed : Visibility.Visible;
        CancelCloudTransfer.Content = action == "download" ? "取消下载" : "取消上传";
        try { await RunCloudOperationAsync(account, action, token); }
        finally { CancelCloudTransfer.Visibility = Visibility.Collapsed; }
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
        var showingProgress = !automatic && (download || upload);
        IProgress<int>? progress = showingProgress ? new Progress<int>(percent =>
        {
            if (showingProgress && !stopping && !token.IsCancellationRequested)
                AccountStatus.Text = $"{(download ? "正在下载" : "正在上传")} · {percent}%";
        }) : null;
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
                request.Content = new CloudBackupUpload(File.OpenRead(temp), progress);
            }
            using var response = await AccountSession.Client.SendAsync(request,
                download ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                deadline?.Token ?? token);
            if (action == "download" && response.StatusCode == HttpStatusCode.NotFound)
            {
                SetAccountConnectivity(new(AccountConnectivity.Verified));
                AccountStatus.Text = "此账号目前没有可恢复的云备份。";
                return;
            }
            if (!response.IsSuccessStatusCode)
            {
                var check = AccountSignInStore.ClassifyFailure(response);
                System.Diagnostics.Debug.WriteLine($"Cloud backup: HTTP {(int)response.StatusCode}");
                if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge)
                    AccountStatus.Text = "云服务拒绝了此备份的大小，请使用本地备份。";
                else if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout)
                    AccountStatus.Text = "云备份传输超时，请重试。";
                else
                {
                    if ((int)response.StatusCode >= 500 || check.State is AccountConnectivity.RateLimited or AccountConnectivity.Expired)
                        SetAccountConnectivity(check);
                    AccountStatus.Text = check.State == AccountConnectivity.Expired ? "登录已失效。"
                        : check.State == AccountConnectivity.RateLimited ? "请求受限，请等待后重试。"
                        : (int)response.StatusCode >= 500 ? "云服务暂时不可用，请稍后重试。" : "云服务拒绝了此次操作。";
                }
                return;
            }
            SetAccountConnectivity(new(AccountConnectivity.Verified));
            if (upload) RecordCloudUpload();
            if (action=="download")
            {
                await CloudBackupDownload.CopyAsync(response.Content, temp, CloudBackupDownload.MaxBytes, deadline!.Token, progress);
                deadline.Token.ThrowIfCancellationRequested();
                showingProgress = false;
                CancelCloudTransfer.Visibility = Visibility.Collapsed;
                AccountStatus.Text = "正在核验备份…";
                await Task.Run(()=>backup.StageRestore(temp));
                UpdateBackupStatus();
            }
            AccountStatus.Text = delete ? "此账号已无云备份。" : upload ? "云备份已更新。" :
                "已准备恢复，请从托盘退出并重启。可在本地备份与恢复中取消。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { AccountStatus.Text = download ? "已取消下载。" : automatic ? "已停止自动上传。" : "已取消上传。"; }
        catch (OperationCanceledException)
        { AccountStatus.Text = "云备份传输超时，请重试。"; SetAccountConnectivity(new(AccountConnectivity.Offline)); }
        catch (InvalidDataException) when (download)
        { AccountStatus.Text = "备份大小或文件格式无效，未创建待恢复任务。"; }
        catch (HttpRequestException error)
        { System.Diagnostics.Debug.WriteLine(error.GetType().Name); AccountStatus.Text = "无法连接云服务，请检查网络。"; SetAccountConnectivity(new(AccountConnectivity.Offline)); }
        catch (HttpIOException error)
        { System.Diagnostics.Debug.WriteLine(error.GetType().Name); AccountStatus.Text = "云备份传输中断，请重试。"; SetAccountConnectivity(new(AccountConnectivity.Offline)); }
        catch (Exception error) when (IsHistoryFailure(error))
        { System.Diagnostics.Debug.WriteLine(error.GetType().Name); AccountStatus.Text = "无法读写本机备份，请检查文件权限、占用和可用空间。"; }
        finally
        {
            showingProgress = false;
            if (!automatic) AccountPanel.IsEnabled=true;
            BackupActions.IsEnabled=SpaceActions.IsEnabled=true;
            try { File.Delete(temp); }
            catch { AccountStatus.Text+=$" 请手动删除临时快照 {temp}"; }
        }
    }
}
