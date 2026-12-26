using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private static readonly HttpClient AccountClient = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 256L << 20 };
    private string? bearer;

    private void ClearAccount()
    {
        bearer = null;
        AccountSecret.Clear();
        AccountPin.Clear();
        AllowUpload.IsChecked = false;
        AllowUpload.IsEnabled = false;
        AccountMail.IsReadOnly = ServerAddress.IsReadOnly = false;
    }

    private async void AccountClick(object sender, RoutedEventArgs e)
    {
        var action = (string)((System.Windows.Controls.Button)sender).Tag;
        if (action=="logout")
        {
            ClearAccount();
            AccountStatus.Text="已退出本机账号。";
            return;
        }
        var email = AccountMail.Text.Trim().ToLowerInvariant();
        if (!Uri.TryCreate(ServerAddress.Text.Trim(),UriKind.Absolute,out var server)
            || server.Scheme!="https" || server.UserInfo!="" || server.PathAndQuery!="/" || server.Fragment!="")
        { AccountStatus.Text="请输入可信的 HTTPS 服务根地址。"; return; }
        bool upload = action=="upload", transfer = upload || action=="download";
        if (transfer && (!BackupActions.IsEnabled || !SpaceActions.IsEnabled))
        { AccountStatus.Text="请等待本地操作结束。"; return; }
        if (transfer && bearer is null) { AccountStatus.Text="请先登录。"; return; }
        if (upload && AllowUpload.IsChecked!=true) return;
        var backup = new HistoryBackup(historyPath);
        if (action=="download" && backup.HasPendingRestore)
        { AccountStatus.Text="请先处理已有的待恢复任务。"; return; }
        if (transfer && !NoticeWindow.Confirm(this,upload?"替换云备份":"恢复全部历史",
            $"{email} · {server.Authority}\n"+(upload?
            "上传本机完整活动库和报告，覆盖该账号旧备份。服务器可解密，电脑上的其他使用者的记录也可能包含在内。":
            "完全退出并重启后将替换本机历史和报告，不会合并。"),upload?"确认上传":"准备恢复",true)) return;
        var temp = Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".timetrace-backup");
        AccountPanel.IsEnabled=false;
        if (transfer) BackupActions.IsEnabled=SpaceActions.IsEnabled=false;
        AccountStatus.Text="正在处理…";
        try
        {
            var sending = action.EndsWith("Code",StringComparison.Ordinal);
            using var request = new HttpRequestMessage(HttpMethod.Post,new Uri(server,sending?"code":action));
            if (transfer)
            {
                request.Headers.Authorization=new("Bearer",bearer);
                if (upload)
                {
                    _ = History;
                    await Task.Run(()=>backup.Export(temp));
                    if (new FileInfo(temp).Length > (256L<<20))
                    { AccountStatus.Text="快照超出 256 MiB 上限，请使用本地备份。"; return; }
                    request.Content=new StreamContent(File.OpenRead(temp));
                }
            }
            else
            {
                request.Content = sending ? JsonContent.Create(new {email,purpose=action[..^4]}) :
                    JsonContent.Create(new {email,password=AccountSecret.Password,code=AccountPin.Text.Trim()});
                if (!sending) ClearAccount();
            }
            using var response=await AccountClient.SendAsync(request);
            response.EnsureSuccessStatusCode();
            if (action=="login")
            {
                var token=await response.Content.ReadAsStringAsync();
                if (token.Length!=64 || !token.All(Uri.IsHexDigit)) throw new InvalidDataException();
                bearer=token;
                AllowUpload.IsEnabled=true;
                AccountMail.IsReadOnly=ServerAddress.IsReadOnly=true;
            }
            if (action=="download")
            {
                await File.WriteAllBytesAsync(temp,await response.Content.ReadAsByteArrayAsync());
                await Task.Run(()=>backup.StageRestore(temp));
                UpdateBackupStatus();
            }
            AccountStatus.Text=action switch {
                "login"=>"已登录，有效期一小时。默认关闭上传。",
                "upload"=>"云备份已更新。",
                "download"=>"已准备恢复，请从托盘退出并重启。可在本地备份与恢复中取消。",
                "register"=>"注册成功，请登录。",
                "reset"=>"密码已重置，请重新登录。",
                _=>"如邮箱符合条件，将收到十分钟有效的验证码。"
            };
        }
        catch { AccountStatus.Text="请求失败，请检查服务地址、登录状态、验证码、密码或备份是否可用。"; }
        finally
        {
            AccountPanel.IsEnabled=true;
            if (transfer) BackupActions.IsEnabled=SpaceActions.IsEnabled=true;
            try { File.Delete(temp); }
            catch { AccountStatus.Text+=$" 请手动删除临时快照 {temp}"; }
        }
    }
}
