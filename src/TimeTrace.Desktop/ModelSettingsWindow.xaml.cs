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

public partial class ModelSettingsWindow : Window
{
    private readonly ModelConnectionTest connection = new();
    private readonly WindowsCredentialStore credentials = new();
    private readonly ModelSettingsFile file;
    private readonly ModelSettings previous;
    private readonly ManagedOllama ollama;
    private CancellationTokenSource? quickSetup;

    internal ModelSettingsWindow(ModelSettingsFile file, ModelSettings? settings, bool readFailed, ManagedOllama ollama)
    {
        this.file = file;
        previous = settings ?? ModelSettings.Empty;
        this.ollama = ollama;
        InitializeComponent();
        if (settings is null && !readFailed)
        {
            Heading.Text = "首次配置";
            SkipButton.Visibility = Visibility.Visible;
        }

        if (readFailed)
        {
            SaveStatus.Text = "无法读取已保存的模型设置。保存将用当前选择替换设置文件。";
        }

        Vision.Initialize(ModelTask.Vision, previous.Vision, connection, ReadKey, ollama);
        Report.Initialize(ModelTask.Report, previous.Report, connection, ReadKey, ollama);
        Vision.BusyChanged += UpdateButtons;
        Report.BusyChanged += UpdateButtons;
    }

    internal ModelSettings? SavedSettings { get; private set; }

    internal static string CredentialName(Guid id) => $"model-{id:N}";
    private string? ReadKey(Guid id) => credentials.Read(CredentialName(id));

    private void UpdateButtons()
    {
        SaveButton.IsEnabled = SkipButton.IsEnabled = QuickSetup.IsEnabled =
            quickSetup is null && !Vision.IsBusy && !Report.IsBusy;
        ModelTabs.IsEnabled = quickSetup is null;
        CancelQuickSetup.Visibility = quickSetup is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ConfigureOllama(object sender, RoutedEventArgs args)
    {
        var task = ModelTabs.SelectedIndex == 0 ? ModelTask.Vision : ModelTask.Report;
        using var attempt = new CancellationTokenSource();
        quickSetup = attempt;
        UpdateButtons();
        var progress = new Progress<string>(message =>
        {
            if (quickSetup == attempt && !attempt.IsCancellationRequested) SaveStatus.Text = message;
        });
        try
        {
            var profile = await ollama.ConfigureAsync(task, progress, attempt.Token);
            attempt.Token.ThrowIfCancellationRequested();
            quickSetup = null;
            SaveStatus.Text = "示例测试通过，正在保存设置…";
            Persist(task == ModelTask.Vision ? previous with { Vision = profile } : previous with { Report = profile });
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
            UpdateButtons();
        }
    }

    private void CancelOllamaSetup(object sender, RoutedEventArgs args) => quickSetup?.Cancel();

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

        Persist(settings, Vision.NewKey, Report.NewKey);
    }

    private void Skip(object sender, RoutedEventArgs args) => Persist(ModelSettings.Empty);

    private void Persist(ModelSettings settings, string visionKey = "", string reportKey = "")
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
            return;
        }

        SavedSettings = settings;
        var retained = new[] { settings.Vision.CredentialId, settings.Report.CredentialId };
        var stale = new[] { previous.Vision.CredentialId, previous.Report.CredentialId }
            .Except(retained).OfType<Guid>();
        if (!TryDeleteKeys(stale))
        {
            System.Windows.MessageBox.Show(this, "设置已保存。Windows 未能清理旧密钥，可从凭据管理器中的 TimeTrace 条目手动移除。",
                "AI 模型", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        Close();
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

    private void CloseSettings(object sender, RoutedEventArgs args) => Close();

    internal void CancelRequests()
    {
        quickSetup?.Cancel();
        Vision.Cancel();
        Report.Cancel();
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelRequests();
        connection.Dispose();
        base.OnClosed(e);
    }
}
