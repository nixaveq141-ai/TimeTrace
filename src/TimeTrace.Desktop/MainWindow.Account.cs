using System.IO;
using System.Net.Http;
using System.Net;
using System.Windows;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private AccountSession? session;

    internal void SetAccount(AccountSession account)
    {
        session = account;
        AccountEmail.Text = account.Email;
    }
    private async void AccountClick(object sender, RoutedEventArgs e)
    {
        var action = (string)((System.Windows.Controls.Button)sender).Tag;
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
        var upload = action == "upload";
        var delete = action == "delete-backup";
        if (!BackupActions.IsEnabled || !SpaceActions.IsEnabled)
        { AccountStatus.Text = "请等待本地操作结束。"; return; }
        if (upload && AllowUpload.IsChecked != true) return;
        var backup = new HistoryBackup(historyPath);
        if (action=="download" && backup.HasPendingRestore)
        { AccountStatus.Text="请先处理已有的待恢复任务。"; return; }
        var (title, detail, confirm) = action switch
        {
            "upload" => ("替换云备份", "上传本机完整活动库和报告，覆盖该账号旧备份。服务器可解密，电脑上的其他使用者的记录也可能包含在内。", "确认上传"),
            "delete-backup" => ("删除云备份", "删除此账号当前的云备份。此操作无法撤销，本机历史、账号和已经下载的待恢复快照会保留。", "删除云备份"),
            _ => ("恢复全部历史", "完全退出并重启后将替换本机历史和报告，不会合并。", "准备恢复")
        };
        if (!NoticeWindow.Confirm(this, title, $"{account.Email} · {AccountSession.Server.Host}\n{detail}", confirm, true)) return;
        var temp = Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".timetrace-backup");
        AccountPanel.IsEnabled=false;
        BackupActions.IsEnabled=SpaceActions.IsEnabled=false;
        AccountStatus.Text="正在处理…";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(AccountSession.Server, action));
            request.Headers.Authorization = new("Bearer", account.Token);
            if (upload)
            {
                _ = History;
                await Task.Run(() => backup.Export(temp));
                if (new FileInfo(temp).Length > (256L << 20))
                { AccountStatus.Text = "快照超出 256 MiB 上限，请使用本地备份。"; return; }
                request.Content = new StreamContent(File.OpenRead(temp));
            }
            using var response = await AccountSession.Client.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                AccountStatus.Text = "登录已失效，请退出登录后重新打开 TimeTrace。";
                return;
            }
            if (action == "download" && response.StatusCode == HttpStatusCode.NotFound)
            {
                AccountStatus.Text = "此账号目前没有可恢复的云备份。";
                return;
            }
            response.EnsureSuccessStatusCode();
            if (action=="download")
            {
                await File.WriteAllBytesAsync(temp,await response.Content.ReadAsByteArrayAsync());
                await Task.Run(()=>backup.StageRestore(temp));
                UpdateBackupStatus();
            }
            AccountStatus.Text = delete ? "此账号已无云备份。" : upload ? "云备份已更新。" :
                "已准备恢复，请从托盘退出并重启。可在本地备份与恢复中取消。";
        }
        catch { AccountStatus.Text = "操作失败。请检查网络或退出后重新登录。"; }
        finally
        {
            AccountPanel.IsEnabled=true;
            BackupActions.IsEnabled=SpaceActions.IsEnabled=true;
            try { File.Delete(temp); }
            catch { AccountStatus.Text+=$" 请手动删除临时快照 {temp}"; }
        }
    }
}
