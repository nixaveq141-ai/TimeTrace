using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private static string LocationFile => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "TimeTrace", "location.txt");
    internal static string DefaultHistoryPath => File.Exists(LocationFile)
        ? File.ReadAllText(LocationFile) : Path.Combine(Path.GetDirectoryName(LocationFile)!, "history.db");

    internal static void ApplyLocation()
    {
        var request = LocationFile + ".next";
        if (!File.Exists(request)) return;
        var old = DefaultHistoryPath;
        var target = File.ReadAllText(request);
        if (!Directory.Exists(Path.GetDirectoryName(target)) || File.Exists(target) ||
            File.Exists(target+"-wal") || File.Exists(target+"-shm") || File.Exists(target+"-journal") ||
            new HistoryBackup(target).HasPendingRestore || new HistoryBackup(old).HasPendingRestore)
            throw new IOException();
        var temp = target + Guid.NewGuid().ToString("N") + ".timetrace-backup";
        new HistoryBackup(old).Export(temp);
        foreach (var suffix in new[]{".report-templates.json",".report-schedule.json",".retention"})
        {
            var from = Path.ChangeExtension(old,suffix);
            if (File.Exists(from)) File.Copy(from,Path.ChangeExtension(target,suffix));
            else if (File.Exists(Path.ChangeExtension(target,suffix))) throw new IOException();
        }
        File.Move(temp,target);
        File.Move(request,LocationFile,true);
    }

    private void ShowSpace(object sender, RoutedEventArgs e)
    {
        try
        {
            var policy = Path.ChangeExtension(historyPath,".retention");
            KeepDays.Text = File.Exists(policy) ? File.ReadAllText(policy) : "0";
            var files = new DirectoryInfo(Path.GetDirectoryName(historyPath)!).GetFiles("history.db*");
            var live = files.Where(f=>f.Name is "history.db" or "history.db-wal" or "history.db-shm" or "history.db-journal").Sum(f=>f.Length);
            SpaceStatus.Text = $"{historyPath}\n数据库 {live/1048576d:F2} MiB，相关副本及其他文件 {(files.Sum(f=>f.Length)-live)/1048576d:F2} MiB";
        }
        catch { SpaceStatus.Text = "无法读取存储目录。"; }
    }

    private async void ManageSpace(object sender, RoutedEventArgs e)
    {
        var action = ((System.Windows.Controls.Button)sender).Tag as string;
        SpaceActions.IsEnabled = false;
        try
        {
            _ = History;
            if (action=="move")
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog();
                if (dialog.ShowDialog(this)!=true) return;
                var target = Path.Combine(dialog.FolderName,"history.db");
                if (!Path.IsPathFullyQualified(target) || target.StartsWith(@"\\") || File.Exists(target)
                    || new HistoryBackup(historyPath).HasPendingRestore) throw new IOException();
                Directory.CreateDirectory(Path.GetDirectoryName(LocationFile)!);
                File.WriteAllText(LocationFile+".next",target);
                SpaceStatus.Text = $"完全退出并重启后迁移到 {target}，原库保留。";
                return;
            }
            if (!int.TryParse(KeepDays.Text,out var days) || days is <0 or >36500)
            { SpaceStatus.Text="请输入 0 到 36500 的整数。"; return; }
            if (action=="clean")
            {
                if (days==0) { SpaceStatus.Text="永久保留，无需清理。"; return; }
                if (!NoticeWindow.Confirm(this,"归档并清理",$"先创建未加密完整归档，再删除 {days} 天前结束的活动、报告及采集记录。归档需自行管理。","归档并清理",true)) return;
            }
            if (action is "save" or "clean")
                File.WriteAllText(Path.ChangeExtension(historyPath,".retention"),days.ToString());
            var archive = historyPath+$".{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.timetrace-backup";
            SpaceStatus.Text="处理中…";
            await Task.Run(() =>
            {
                if (action is "archive" or "clean") new HistoryBackup(historyPath).Export(archive);
                if (action is not ("clean" or "vacuum")) return;
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
                    DataSource=historyPath,Mode=SqliteOpenMode.ReadWrite,ForeignKeys=true,Pooling=false }.ToString());
                connection.Open();
                using var command=connection.CreateCommand();
                command.CommandTimeout=5;
                if (action=="clean")
                {
                    using var tx=connection.BeginTransaction();
                    command.Transaction=tx;
                    command.CommandText="""
                        DELETE FROM reports WHERE end_utc < $cut;
                        DELETE FROM capture_events WHERE occurred_utc < $cut;
                        DELETE FROM activities WHERE end_utc < $cut;
                        DELETE FROM timeline_observations WHERE end_utc < $cut AND NOT EXISTS
                          (SELECT 1 FROM capture_events WHERE observation_id=timeline_observations.id);
                        """;
                    command.Parameters.AddWithValue("$cut",DateTime.UtcNow.AddDays(-days).Ticks);
                    command.ExecuteNonQuery();
                    tx.Commit();
                    return;
                }
                command.CommandText="VACUUM";
                command.ExecuteNonQuery();
            });
            ShowSpace(sender,e);
            SpaceStatus.Text += File.Exists(archive) ? $"\n操作完成，归档位于 {archive}" : "\n操作完成。";
        }
        catch { SpaceStatus.Text="操作未完成，请检查目录是否已有数据库、待恢复任务、写入权限和可用空间。"; }
        finally { SpaceActions.IsEnabled=true; }
    }
}
