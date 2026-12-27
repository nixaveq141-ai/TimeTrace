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

    private static string MigrationRequest => LocationFile + ".next";
    private static string MigrationJournal => LocationFile + ".migration";
    private static readonly string[] MigratedSettings = [".report-templates.json", ".report-schedule.json", ".retention"];

    internal static void ApplyLocation() => ApplyLocation(LocationFile);

    internal static void ApplyLocation(string locationFile)
    {
        var request = locationFile + ".next";
        var journal = locationFile + ".migration";
        if (!File.Exists(request))
        {
            FinishMigration(journal);
            return;
        }
        var old = File.Exists(locationFile) ? File.ReadAllText(locationFile) :
            Path.Combine(Path.GetDirectoryName(locationFile)!, "history.db");
        var target = File.ReadAllText(request);
        var targetDirectory = Path.GetDirectoryName(target)!;
        if (!Directory.Exists(targetDirectory) ||
            File.Exists(target+"-wal") || File.Exists(target+"-shm") || File.Exists(target+"-journal") ||
            new HistoryBackup(target).HasPendingRestore || new HistoryBackup(old).HasPendingRestore)
            throw new IOException();

        var targets = new[] { target }.Concat(MigratedSettings.Select(suffix => Path.ChangeExtension(target, suffix))).ToArray();
        if (!File.Exists(journal))
        {
            if (targets.Any(Path.Exists)) throw new IOException("迁移目标已存在。");
            var stage = Path.Combine(targetDirectory, $".timetrace-migration-{Guid.NewGuid():N}");
            File.WriteAllText(journal + ".tmp", stage);
            File.Move(journal + ".tmp", journal);
        }
        var staging = File.ReadAllText(journal);
        Directory.CreateDirectory(staging);
        var ready = Path.Combine(staging, "ready");
        var stagedDatabase = Path.Combine(staging, "history.timetrace-backup");
        var stagedFiles = new[] { stagedDatabase }.Concat(MigratedSettings.Select(suffix =>
            Path.Combine(staging, "history" + suffix))).ToArray();

        // A failed startup can resume against a newer source database after the app has used the old location.
        if (File.Exists(ready))
        {
            foreach (var index in ReadMigrationFiles(ready))
            {
                if (!File.Exists(stagedFiles[index]) && File.Exists(targets[index]))
                    File.Move(targets[index], stagedFiles[index]);
            }
            File.Delete(ready);
        }

        if (targets.Any(Path.Exists)) throw new IOException("迁移目标已存在。");
        new HistoryBackup(old).Export(stagedDatabase);
        for (var i = 0; i < MigratedSettings.Length; i++)
        {
            var from = Path.ChangeExtension(old, MigratedSettings[i]);
            if (File.Exists(from)) File.Copy(from, stagedFiles[i + 1], overwrite: true);
            else File.Delete(stagedFiles[i + 1]);
        }
        File.WriteAllText(ready + ".tmp", string.Join(",", Enumerable.Range(0, stagedFiles.Length)
            .Where(index => File.Exists(stagedFiles[index]))));
        File.Move(ready + ".tmp", ready);
        foreach (var index in ReadMigrationFiles(ready))
            File.Move(stagedFiles[index], targets[index]);
        File.Move(request, locationFile, overwrite: true);
        FinishMigration(journal);
    }

    private static IEnumerable<int> ReadMigrationFiles(string ready) =>
        File.ReadAllText(ready).Split(',').Select(int.Parse);

    private static void FinishMigration(string journal)
    {
        if (!File.Exists(journal)) return;
        var staging = File.ReadAllText(journal);
        try
        {
            if (Directory.Exists(staging))
            {
                File.Delete(Path.Combine(staging, "ready"));
                Directory.Delete(staging);
            }
            File.Delete(journal);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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
        if (stopping) return;
        var action = ((System.Windows.Controls.Button)sender).Tag as string;
        SpaceActions.IsEnabled = false;
        try
        {
            _ = History;
            if (action=="move")
            {
                if (!File.Exists(MigrationRequest)) FinishMigration(MigrationJournal);
                if (File.Exists(MigrationJournal))
                {
                    SpaceStatus.Text = "上次迁移尚未完成，请恢复目标磁盘的访问后重启重试。";
                    return;
                }
                var dialog = new Microsoft.Win32.OpenFolderDialog();
                if (dialog.ShowDialog(this)!=true || stopping) return;
                var target = Path.Combine(dialog.FolderName,"history.db");
                if (!Path.IsPathFullyQualified(target) || target.StartsWith(@"\\") || File.Exists(target)
                    || new HistoryBackup(historyPath).HasPendingRestore) throw new IOException();
                Directory.CreateDirectory(Path.GetDirectoryName(LocationFile)!);
                File.WriteAllText(MigrationRequest + ".tmp", target);
                File.Move(MigrationRequest + ".tmp", MigrationRequest, overwrite: true);
                SpaceStatus.Text = $"完全退出并重启后迁移到 {target}，原库保留。";
                return;
            }
            var days = 0;
            if (action is "save" or "clean" && (!int.TryParse(KeepDays.Text,out days) || days is <0 or >36500))
            { SpaceStatus.Text="请输入 0 到 36500 的整数。"; return; }
            if (action=="clean")
            {
                if (days==0) { SpaceStatus.Text="永久保留，无需清理。"; return; }
                if (!NoticeWindow.Confirm(this,"归档并清理",$"先创建未加密完整归档，再删除 {days} 天前结束的活动、报告及采集记录。归档需自行管理。","归档并清理",true)) return;
            }
            if (stopping) return;
            if (action is "save" or "clean")
                File.WriteAllText(Path.ChangeExtension(historyPath,".retention"),days.ToString());
            var archive = historyPath+$".{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.timetrace-backup";
            SpaceStatus.Text="处理中…";
            storageMaintenanceTask = Task.Run(() =>
            {
                if (action == "archive") new HistoryBackup(historyPath).Export(archive);
                if (action == "clean") new HistoryBackup(historyPath).ArchiveAndPrune(archive, DateTimeOffset.UtcNow.AddDays(-days));
                if (action != "vacuum") return;
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
                    DataSource=historyPath,Mode=SqliteOpenMode.ReadWrite,ForeignKeys=true,Pooling=false }.ToString());
                connection.Open();
                using var command=connection.CreateCommand();
                command.CommandTimeout=5;
                command.CommandText="VACUUM";
                command.ExecuteNonQuery();
            });
            await storageMaintenanceTask;
            ShowSpace(sender,e);
            SpaceStatus.Text += File.Exists(archive) ? $"\n操作完成，归档位于 {archive}" : "\n操作完成。";
        }
        catch { SpaceStatus.Text="操作未完成，请检查目录是否已有数据库、待恢复任务、写入权限和可用空间。"; }
        finally { SpaceActions.IsEnabled=true; }
    }

}
