using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using TimeTrace.Core;
using TimeTrace.Models;
using TimeTrace.Storage;
using TimeTrace.Windows.Security;

namespace TimeTrace.Desktop;

public partial class ModelSettingsView : System.Windows.Controls.UserControl
{
    private readonly ModelConnectionTest connection = new();
    private readonly WindowsCredentialStore credentials = new();
    private readonly ModelSettingsFile file;
    private readonly ModelSettings previous;
    private readonly ManagedOllama ollama;
    private readonly Func<ModelProfile, bool, bool> confirmScheduledCloud;
    private readonly Func<ModelProfile?, bool> saveScheduledCloud;
    private CancellationTokenSource? quickSetup;
    private ModelTask? quickSetupTask;

    internal ModelSettingsView(ModelSettingsFile file, ModelSettings? settings, bool readFailed, ManagedOllama ollama,
        bool scheduledCloudAllowed, Func<ModelProfile, bool, bool> confirmScheduledCloud,
        Func<ModelProfile?, bool> saveScheduledCloud)
    {
        this.file = file;
        previous = settings ?? ModelSettings.Empty;
        this.ollama = ollama;
        this.confirmScheduledCloud = confirmScheduledCloud;
        this.saveScheduledCloud = saveScheduledCloud;
        InitializeComponent();
        if (settings is null && !readFailed)
        {
            Heading.Text = "首次配置";
            SkipButton.Visibility = Visibility.Visible;
            BackButton.Content = "返回";
        }

        if (readFailed)
        {
            SaveStatus.Text = "无法读取已保存的模型设置。保存将用当前选择替换设置文件。";
        }

        Vision.Initialize(ModelTask.Vision, previous.Vision, connection, ReadKey, ollama);
        Report.Initialize(ModelTask.Report, previous.Report, connection, ReadKey, ollama);
        Vision.AllowScheduledCloud = scheduledCloudAllowed;
        Vision.BusyChanged += UpdateButtons;
        Report.BusyChanged += UpdateButtons;
        Vision.QuickSetupRequested += ConfigureOllama;
        Report.QuickSetupRequested += ConfigureOllama;
        Vision.QuickSetupCanceled += CancelOllamaSetup;
        Report.QuickSetupCanceled += CancelOllamaSetup;
    }

    internal ModelSettings? SavedSettings { get; private set; }
    internal event Action? SettingsSaved;
    internal event Action? CloseRequested;

    internal static string CredentialName(Guid id) => $"model-{id:N}";
    private string? ReadKey(Guid id) => credentials.Read(CredentialName(id));

    private void UpdateButtons()
    {
        var canStart = quickSetup is null && !Vision.IsBusy && !Report.IsBusy;
        SaveButton.IsEnabled = SkipButton.IsEnabled = canStart;
        Vision.UpdateQuickSetup(canStart, quickSetupTask == ModelTask.Vision);
        Report.UpdateQuickSetup(canStart, quickSetupTask == ModelTask.Report);
        VisionTab.IsEnabled = quickSetupTask is null or ModelTask.Vision;
        ReportTab.IsEnabled = quickSetupTask is null or ModelTask.Report;
    }

    private async void ConfigureOllama(ModelTask task)
    {
        if (quickSetup is not null || Vision.IsBusy || Report.IsBusy) return;
        using var attempt = new CancellationTokenSource();
        quickSetup = attempt;
        quickSetupTask = task;
        UpdateButtons();
        var progress = new Progress<string>(message =>
        {
            if (quickSetup == attempt && !attempt.IsCancellationRequested) SaveStatus.Text = message;
        });
        try
        {
            var profile = await ollama.ConfigureAsync(task, progress, attempt.Token);
            attempt.Token.ThrowIfCancellationRequested();
            SaveStatus.Text = "示例测试通过，正在保存设置…";
            var current = SavedSettings ?? previous;
            var editor = task == ModelTask.Vision ? Vision : Report;
            var settings = task == ModelTask.Vision ? current with { Vision = profile } : current with { Report = profile };
            if (Persist(settings))
            {
                editor.ApplyQuickSetupResult(profile);
                SkipButton.Visibility = Visibility.Collapsed;
                SaveStatus.Text = $"已保存 {profile.Model}，可以继续配置其他模型。";
            }
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested)
        {
            SaveStatus.Text = "已取消配置。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or
            ModelTestException or HttpRequestException or JsonException or InvalidOperationException or PlatformNotSupportedException
            or OperationCanceledException)
        {
            SaveStatus.Text = error switch
            {
                ModelTestException test => $"Ollama 示例测试未通过（{test.Issue}）。可以重试或手动选择模型。",
                InvalidOperationException or PlatformNotSupportedException => error.Message,
                InvalidDataException => error.Message,
                OperationCanceledException => "下载连接超时，请检查网络后重试。",
                _ => "Ollama 配置未完成。请检查网络、磁盘空间和本机访问权限后重试。"
            };
        }
        finally
        {
            quickSetup = null;
            quickSetupTask = null;
            UpdateButtons();
        }
    }

    private void CancelOllamaSetup() => quickSetup?.Cancel();

    private void Save(object sender, RoutedEventArgs args)
    {
        ModelSettings settings;
        try
        {
            settings = new(Vision.ReadProfile(), Report.ReadProfile());
        }
        catch (ArgumentException error)
        {
            SaveStatus.Text = error.Message;
            return;
        }

        var allow = Vision.AllowScheduledCloud;
        if (allow && !settings.Vision.TestPassed)
        {
            SaveStatus.Text = "请先通过当前截图识别模型的示例测试，再保存云端定时截图授权。";
            return;
        }

        if (allow && !confirmScheduledCloud(settings.Vision, Vision.NewKey.Length > 0)) return;
        if (settings.Report is { Provider: ModelProvider.Cloud, CloudReportAllowed: true } report &&
            RequiresReportConsent((SavedSettings ?? previous).Report, report, Report.NewKey.Length > 0) &&
            !NoticeWindow.Confirm(Window.GetWindow(this), "确认云端报告授权",
                $"允许将所选活动文字、标签及模板要求发送至以下接口？\n{report.Endpoint}\n模型：{report.Model}",
                "同意并保存", destructive: true))
            return;
        if (!allow && !saveScheduledCloud(null))
        {
            SaveStatus.Text = "无法保存撤回授权的设置，请检查本机存储权限。";
            return;
        }

        if (!Persist(settings, Vision.NewKey, Report.NewKey)) return;
        if (allow && !saveScheduledCloud(SavedSettings!.Vision))
            NoticeWindow.Inform(Window.GetWindow(this), "AI 模型", "模型已保存，但定时截图的云端授权未能保存。");
        CloseRequested?.Invoke();
    }

    internal static bool RequiresReportConsent(ModelProfile previous, ModelProfile current, bool newKey) =>
        !previous.CloudReportAllowed || previous.Provider != current.Provider ||
        !string.Equals(previous.Endpoint, current.Endpoint, StringComparison.Ordinal) ||
        !string.Equals(previous.Model, current.Model, StringComparison.Ordinal) ||
        previous.CredentialId != current.CredentialId || newKey;

    private void Skip(object sender, RoutedEventArgs args)
    {
        if (Persist(ModelSettings.Empty)) CloseRequested?.Invoke();
    }

    private bool Persist(ModelSettings settings, string visionKey = "", string reportKey = "")
    {
        var created = new List<Guid>();
        try
        {
            settings = new(StageKey(settings.Vision, visionKey, created), StageKey(settings.Report, reportKey, created));
            file.Save(settings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            TryDeleteKeys(created);
            SaveStatus.Text = error is Win32Exception ? "无法保存 API 密钥。请检查 Windows 凭据管理器后重试。"
                : "无法保存设置。请检查本机存储权限后重试。";
            return false;
        }

        var current = SavedSettings ?? previous;
        SavedSettings = settings;
        var retained = new[] { settings.Vision.CredentialId, settings.Report.CredentialId };
        var stale = new[] { current.Vision.CredentialId, current.Report.CredentialId }
            .Except(retained).OfType<Guid>();
        var keysRemoved = TryDeleteKeys(stale);
        SettingsSaved?.Invoke();
        if (!keysRemoved)
        {
            NoticeWindow.Inform(Window.GetWindow(this), "AI 模型", "设置已保存。Windows 未能清理旧密钥，可从凭据管理器中的 TimeTrace 条目手动移除。");
        }

        return true;
    }

    private ModelProfile StageKey(ModelProfile profile, string key, List<Guid> created)
    {
        if (profile.Provider != ModelProvider.Cloud || key.Length == 0)
        {
            return profile;
        }

        var id = Guid.NewGuid();
        credentials.Save(CredentialName(id), key);
        created.Add(id);
        return profile with { CredentialId = id };
    }

    private bool TryDeleteKeys(IEnumerable<Guid> keys)
    {
        var success = true;
        foreach (var id in keys)
        {
            try
            {
                credentials.Delete(CredentialName(id));
            }
            catch (Win32Exception)
            {
                success = false;
            }
        }

        return success;
    }

    private void CloseSettings(object sender, RoutedEventArgs args) => CloseRequested?.Invoke();

    internal void CancelRequests()
    {
        quickSetup?.Cancel();
        Vision.Cancel();
        Report.Cancel();
    }

    internal void CloseView()
    {
        CancelRequests();
        connection.Dispose();
    }
}
