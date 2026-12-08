using System.ComponentModel;
using System.IO;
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

    internal ModelSettingsWindow(ModelSettingsFile file, ModelSettings? settings, bool readFailed)
    {
        this.file = file;
        previous = settings ?? ModelSettings.Empty;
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

        Vision.Initialize(ModelTask.Vision, previous.Vision, connection, ReadKey);
        Report.Initialize(ModelTask.Report, previous.Report, connection, ReadKey);
        Vision.BusyChanged += UpdateButtons;
        Report.BusyChanged += UpdateButtons;
    }

    internal ModelSettings? SavedSettings { get; private set; }

    internal static string CredentialName(Guid id) => $"model-{id:N}";
    private string? ReadKey(Guid id) => credentials.Read(CredentialName(id));

    private void UpdateButtons() => SaveButton.IsEnabled = SkipButton.IsEnabled = !Vision.IsBusy && !Report.IsBusy;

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
