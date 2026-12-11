using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private static readonly HttpClient updateClient = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly Assembly updateAssembly = typeof(MainWindow).Assembly;
    private static readonly Version installedVersion = updateAssembly.GetName().Version!;
    private static readonly string? updateRepository = updateAssembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "GitHubRepository")?.Value;
    private AvailableRelease? availableUpdate;

    private void InitializeUpdates()
    {
        UpdateVersionText.Text = $"当前版本 {installedVersion.ToString(3)}";
        CheckUpdateButton.IsEnabled = GitHubReleaseUpdates.IsRepository(updateRepository);
        if (!CheckUpdateButton.IsEnabled)
            UpdateStatusText.Text = "此版本尚未配置 GitHub 发布仓库。";
    }

    private async void CheckUpdateClicked(object sender, RoutedEventArgs args) => await CheckForUpdatesAsync();

    internal async Task CheckForUpdatesAsync()
    {
        if (!CheckUpdateButton.IsEnabled || updateRepository is null) return;
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "正在检查更新…";
        try
        {
            availableUpdate = await GitHubReleaseUpdates.CheckAsync(updateClient, updateRepository, installedVersion);
            var visibility = availableUpdate is null ? Visibility.Collapsed : Visibility.Visible;
            UpdateNotice.Visibility = OpenUpdateButton.Visibility = visibility;
            UpdateNoticeText.Text = availableUpdate is null ? "" : $"TimeTrace {availableUpdate.Version} 已发布";
            UpdateStatusText.Text = availableUpdate is null ? "当前已是最新版本。" : UpdateNoticeText.Text;
        }
        catch (InvalidDataException)
        {
            UpdateStatusText.Text = "GitHub 暂无可用的正式 Windows 安装包。";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            UpdateStatusText.Text = "暂时无法检查更新，请稍后重试。";
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void OpenUpdatePage(object sender, RoutedEventArgs args)
    {
        if (availableUpdate is null) return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(availableUpdate.Page.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            NoticeWindow.Inform(this, "打开更新页面", $"请在浏览器打开 {availableUpdate.Page.AbsoluteUri}");
        }
    }
}
