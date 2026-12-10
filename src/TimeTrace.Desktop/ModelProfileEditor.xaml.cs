using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using TimeTrace.Core;
using TimeTrace.Models;

namespace TimeTrace.Desktop;

public partial class ModelProfileEditor : System.Windows.Controls.UserControl
{
    private ModelTask task;
    private ModelProfile saved = ModelProfile.Unconfigured;
    private ModelConnectionTest connection = null!;
    private ManagedOllama ollama = null!;
    private Func<Guid, string?> readKey = null!;
    private CancellationTokenSource? request;
    private bool updating;
    private bool forgetKey;
    private bool passed;

    public ModelProfileEditor() => InitializeComponent();

    internal bool IsBusy => request is not null;
    internal event Action? BusyChanged;
    internal string NewKey => ApiKey.Password.Trim();
    private ModelProvider Provider => (ModelProvider)Math.Max(0, Source.SelectedIndex);

    internal void Initialize(ModelTask modelTask, ModelProfile profile, ModelConnectionTest tester, Func<Guid, string?> lookup,
        ManagedOllama managedOllama)
    {
        task = modelTask;
        saved = profile;
        connection = tester;
        ollama = managedOllama;
        readKey = lookup;
        Purpose.Text = task == ModelTask.Vision ? "截图识别需要接受图片输入的模型。" : "报告生成使用用户选定的文字活动依据。";
        Unconfigured.Text = task == ModelTask.Vision ? "暂时无法自动识别截图。你可以随时返回此处配置。"
            : "暂时无法生成 AI 报告。可在相应功能中使用本地事实汇总。";
        updating = true;
        Source.SelectedIndex = (int)profile.Provider;
        ApplyProvider();
        updating = false;
        passed = profile.TestPassed;
        TestStatus.Text = profile.TestPassed ? "上次测试通过" : TestPending();
    }

    private void ProviderChanged(object sender, SelectionChangedEventArgs args)
    {
        if (updating || Endpoint is null)
        {
            return;
        }

        updating = true;
        ApplyProvider();
        updating = false;
        ConfigurationChanged(sender, args);
    }

    private void ApplyProvider()
    {
        var ollama = Provider == ModelProvider.Ollama;
        var cloud = Provider == ModelProvider.Cloud;
        var useSaved = saved.Provider == Provider;
        ConfiguredFields.Visibility = Provider == ModelProvider.None ? Visibility.Collapsed : Visibility.Visible;
        Unconfigured.Visibility = Provider == ModelProvider.None ? Visibility.Visible : Visibility.Collapsed;
        LocalGuide.Visibility = LocalDiscovery.Visibility = ollama ? Visibility.Visible : Visibility.Collapsed;
        CloudCredentials.Visibility = cloud ? Visibility.Visible : Visibility.Collapsed;
        EndpointLabel.Content = cloud ? "兼容接口基址（HTTPS，通常以 /v1 结尾）" : "本机 Ollama 地址";
        Endpoint.Text = useSaved ? saved.Endpoint : ollama ? ModelEndpoint.DefaultOllama : "";
        ModelName.ItemsSource = null;
        ModelName.Text = useSaved ? saved.Model : ollama ? ModelEndpoint.SuggestedOllamaModel : "";
        LocalOnly.IsChecked = useSaved && saved.LocalOnlyConfirmed;
        InstallStatus.Text = "尚未检查 Ollama 与已下载的模型。";
        RunTest.Content = task == ModelTask.Vision ? "用合成图片测试截图识别" : "用示例活动测试报告生成";
        ApiKey.Clear();
        forgetKey = false;
        UpdateDestination();
    }

    private void ConfigurationChanged(object sender, RoutedEventArgs args)
    {
        if (updating || TestStatus is null)
        {
            return;
        }

        passed = false;
        TestStatus.Text = TestPending();
        UpdateDestination();
    }

    private string TestPending() => Provider == ModelProvider.None ? "" : "尚未测试当前配置";

    private void EndpointChanged(object sender, TextChangedEventArgs args)
    {
        if (updating || TestStatus is null)
        {
            return;
        }

        updating = true;
        ApiKey.Clear();
        LocalOnly.IsChecked = false;
        var model = ModelName.Text;
        ModelName.ItemsSource = null;
        ModelName.Text = model;
        InstallStatus.Text = "尚未检查 Ollama 与已下载的模型。";
        updating = false;
        ConfigurationChanged(sender, args);
    }

    private void UpdateDestination()
    {
        Location.Text = Provider switch
        {
            ModelProvider.Ollama => "测试数据发送到此电脑的 Ollama。请先刷新列表确认服务已启动。",
            ModelProvider.Cloud when task == ModelTask.Vision =>
                "测试将向所填接口发送合成图片，费用由服务商计收。使用真实截图前需要另行确认数据去向。",
            ModelProvider.Cloud =>
                "测试将向所填接口发送示例活动文字，费用由服务商计收。实际报告使用选定的文字依据。",
            _ => ""
        };
        var hasSavedKey = SavedKeyId(Endpoint.Text.Trim()) is not null;
        CredentialStatus.Text = hasSavedKey ? "留空可沿用已保存密钥。输入新密钥可替换。"
            : "密钥保存在 Windows 凭据管理器。";
        ForgetKeyButton.IsEnabled = hasSavedKey;
    }

    private Guid? SavedKeyId(string address) =>
        Provider == ModelProvider.Cloud && saved.Provider == ModelProvider.Cloud && !forgetKey &&
        Uri.TryCreate(address, UriKind.Absolute, out var current) &&
        Uri.TryCreate(saved.Endpoint, UriKind.Absolute, out var previous) &&
        Uri.Compare(current, previous, UriComponents.AbsoluteUri, UriFormat.UriEscaped, StringComparison.Ordinal) == 0
            ? saved.CredentialId : null;

    private void ForgetKey(object sender, RoutedEventArgs args)
    {
        forgetKey = true;
        ApiKey.Clear();
        ConfigurationChanged(sender, args);
        CredentialStatus.Text = "保存后将移除旧密钥。";
    }

    internal ModelProfile ReadProfile()
    {
        if (Provider == ModelProvider.None)
        {
            return ModelProfile.Unconfigured;
        }

        var endpoint = Endpoint.Text.Trim();
        var parsed = ModelEndpoint.Parse(Provider, endpoint);
        var model = ModelName.Text.Trim();
        if (model.Length == 0)
        {
            throw new ArgumentException(task == ModelTask.Vision ? "请输入截图识别模型名称。" : "请输入报告生成模型名称。");
        }

        if (Provider == ModelProvider.Cloud && (NewKey.Length > 2560 || NewKey.Any(ch => ch is < '!' or > '~')))
        {
            throw new ArgumentException("请输入服务商提供的 API 密钥，去掉空格或换行后重试。");
        }

        return new ModelProfile(Provider, Provider == ModelProvider.Ollama ? endpoint : parsed.AbsoluteUri, model,
            Provider == ModelProvider.Ollama && LocalOnly.IsChecked == true, SavedKeyId(endpoint), passed,
            saved.ManagedLocally && Provider == ModelProvider.Ollama && endpoint == saved.Endpoint);
    }

    private async void RefreshModels(object sender, RoutedEventArgs args)
    {
        var address = Endpoint.Text.Trim();
        await RunRequestAsync(InstallStatus, "正在检查 Ollama 和本机模型…", async token =>
        {
            if (saved.ManagedLocally && saved.Endpoint == address) await ollama.EnsureRunningAsync(saved, token);
            var models = await connection.ListInstalledAsync(address, token);
            token.ThrowIfCancellationRequested();
            var model = ModelName.Text;
            updating = true;
            ModelName.ItemsSource = models;
            ModelName.Text = model;
            updating = false;
            return models.Count == 0 ? "Ollama 已连接。请下载本机模型，再刷新列表。"
                : $"Ollama 已连接，找到 {models.Count} 个已下载的本机模型。";
        });
    }

    private async void TestModel(object sender, RoutedEventArgs args)
    {
        ModelProfile profile;
        try
        {
            profile = ReadProfile();
        }
        catch (ArgumentException error)
        {
            TestStatus.Text = error.Message;
            return;
        }

        if (profile.Provider == ModelProvider.Cloud)
        {
            var destination = ModelEndpoint.Chat(profile.Provider, new Uri(profile.Endpoint));
            var sample = task == ModelTask.Vision ? "合成图片" : "示例活动文字";
            if (System.Windows.MessageBox.Show(Window.GetWindow(this),
                    $"将向以下接口发送{sample}和已配置的 API 密钥进行测试，服务商可能计费。\n\n{destination}",
                    "确认云端模型测试", MessageBoxButton.OKCancel, MessageBoxImage.Information,
                    MessageBoxResult.Cancel) != MessageBoxResult.OK)
            {
                return;
            }
        }

        passed = false;
        await RunRequestAsync(TestStatus, "正在测试当前模型…", async token =>
        {
            string? key = null;
            if (profile.Provider == ModelProvider.Cloud)
            {
                key = NewKey.Length != 0 ? NewKey : profile.CredentialId is { } id ? readKey(id) : null;
            }

            await ollama.EnsureRunningAsync(profile, token);
            await connection.RunAsync(profile, task, key, token);
            token.ThrowIfCancellationRequested();
            passed = true;
            return "测试通过";
        });
    }

    private async Task RunRequestAsync(TextBlock status, string progress, Func<CancellationToken, Task<string>> operation)
    {
        using var attempt = new CancellationTokenSource();
        request = attempt;
        Fields.IsEnabled = false;
        CancelTest.Visibility = Visibility.Visible;
        BusyChanged?.Invoke();
        status.Text = progress;
        try
        {
            status.Text = await operation(attempt.Token);
        }
        catch (OperationCanceledException)
        {
            status.Text = "已取消请求。";
        }
        catch (ModelTestException error)
        {
            status.Text = error.Issue switch
            {
                ModelTestIssue.CannotConnect when Provider == ModelProvider.Ollama =>
                    "无法连接 Ollama。请安装或启动 Ollama，并检查本机地址。",
                ModelTestIssue.CannotConnect => "无法连接云端接口。请检查网络、证书和接口地址。",
                ModelTestIssue.MissingModel when Provider == ModelProvider.Ollama =>
                    "未找到已下载的本机模型。请下载模型并刷新列表，或选择已安装的模型。",
                ModelTestIssue.MissingModel => "接口或模型不存在。请核对基址和模型名称。",
                ModelTestIssue.NoVision => "模型不支持图片输入。请为截图识别选择视觉模型。",
                ModelTestIssue.LocalUnverified => "无法确认本机推理。请关闭 Ollama 云端功能并重启，再选择本机已下载的模型。",
                ModelTestIssue.InvalidKey => "密钥无效或权限不足。请检查 API 密钥及模型访问权限。",
                ModelTestIssue.Timeout => "请求超时。请确认服务可用，或选择响应更快的模型后重试。",
                ModelTestIssue.RateLimited => "服务限流。请稍后重试或检查账号配额。",
                ModelTestIssue.Redirect => "接口返回重定向。请直接填写服务商提供的 HTTPS 接口地址。",
                ModelTestIssue.InvalidResponse => "返回内容未通过示例验证。请检查模型能力或换用已通过测试的模型。",
                _ => "服务拒绝请求。请检查模型名称、接口版本及服务状态。"
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            status.Text = error.Message;
        }
        catch (Win32Exception)
        {
            status.Text = Provider == ModelProvider.Ollama
                ? "无法启动本机 Ollama。请检查 Windows 权限后重试。"
                : "无法读取保存的密钥。请重新输入密钥或检查 Windows 凭据管理器。";
        }
        finally
        {
            request = null;
            Fields.IsEnabled = true;
            CancelTest.Visibility = Visibility.Collapsed;
            BusyChanged?.Invoke();
        }
    }

    internal void Cancel() => request?.Cancel();
    private void CancelRequest(object sender, RoutedEventArgs args) => Cancel();

    private void OpenDownload(object sender, RoutedEventArgs args) => OpenLink("https://ollama.com/download/windows");
    private void OpenRequirements(object sender, RoutedEventArgs args) => OpenLink("https://docs.ollama.com/windows");
    private void OpenLocalOnlyGuide(object sender, RoutedEventArgs args) =>
        OpenLink("https://docs.ollama.com/faq#how-do-i-disable-ollamas-cloud-features");

    private void OpenLink(string url)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            InstallStatus.Text = $"无法打开浏览器。请在浏览器中访问 {url}";
        }
    }

    private void CopyPullCommand(object sender, RoutedEventArgs args)
    {
        try
        {
            System.Windows.Clipboard.SetText($"ollama pull {ModelEndpoint.SuggestedOllamaModel}");
            InstallStatus.Text = "已复制命令。请在 Windows 终端粘贴并运行。";
        }
        catch (ExternalException)
        {
            InstallStatus.Text = "剪贴板正忙。可以选中命令手动复制。";
        }
    }
}
