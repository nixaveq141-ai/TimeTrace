using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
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
    private bool detected;
    private bool runtimeFound;
    private bool managed;
    private bool localOnlyConfirmed;
    private bool modelMissing;
    private bool installedModelsLackVision;
    private bool visionDownloadOffered;
    private string configuredModel = "";

    public ModelProfileEditor() => InitializeComponent();

    internal bool IsBusy => request is not null;
    internal event Action? BusyChanged;
    internal event Action<ModelTask>? QuickSetupRequested;
    internal event Action? QuickSetupCanceled;
    internal string NewKey => CloudUseAllowed ? ApiKey.Password.Trim() : "";
    private bool CloudUseAllowed => Provider == ModelProvider.Cloud && CloudConsent.IsChecked == true;
    internal bool AllowScheduledCloud
    {
        get => task == ModelTask.Vision && CloudUseAllowed;
        set => CloudConsent.IsChecked = value;
    }
    private ModelProvider Provider => (ModelProvider)Math.Max(0, Source.SelectedIndex);

    internal void Initialize(ModelTask modelTask, ModelProfile profile, ModelConnectionTest tester, Func<Guid, string?> lookup,
        ManagedOllama managedOllama)
    {
        task = modelTask;
        connection = tester;
        ollama = managedOllama;
        readKey = lookup;
        Purpose.Text = task == ModelTask.Vision ? "截图识别需要接受图片输入的模型。" : "报告生成使用用户选定的文字活动依据。";
        QuickSetup.Content = task == ModelTask.Vision ? "一键配置截图识别模型" : "一键配置报告生成模型";
        CloudPrivacyWarning.Text = task == ModelTask.Vision
            ? "隐私与安全提示：使用云端识别可能泄露隐私或敏感信息。定时识别会发送真实截图、应用名及少量近期活动标签。"
            : "隐私与安全提示：使用云端生成报告可能泄露隐私或敏感信息。同意并保存后，生成报告时会将选中的活动文字、日期、标签和补充要求发往该云端接口。";
        CloudConsent.Content = task == ModelTask.Vision ? "我同意使用云端进行定时截图识别"
            : "我同意将所选活动信息发送至云端生成报告";
        Unconfigured.Text = task == ModelTask.Vision ? "暂时无法自动识别截图。你可以随时返回此处配置。"
            : "暂时无法生成 AI 报告。可在相应功能中使用本地事实汇总。";
        ApplySavedProfile(profile);
    }

    internal void ApplyQuickSetupResult(ModelProfile profile)
    {
        ApplySavedProfile(profile);
        detected = runtimeFound = true;
        InstallStatus.Text = $"已连接 Ollama，已选择 {profile.Model}。";
        TestStatus.Text = "本次示例测试通过";
        UpdateLocalActions();
    }

    private void ApplySavedProfile(ModelProfile profile)
    {
        saved = profile;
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
        QuickSetupPanel.Visibility = LocalSetup.Visibility = ollama ? Visibility.Visible : Visibility.Collapsed;
        CloudCredentials.Visibility = cloud ? Visibility.Visible : Visibility.Collapsed;
        ForgetKeyButton.Visibility = cloud ? Visibility.Visible : Visibility.Collapsed;
        CloudPrivacy.Visibility = cloud ? Visibility.Visible : Visibility.Collapsed;
        CloudConsent.IsChecked = cloud && useSaved && task == ModelTask.Report && saved.CloudReportAllowed;
        UpdateModelInputs();
        EndpointLabel.Content = cloud ? "兼容接口基址（HTTPS，通常以 /v1 结尾）" : "本机 Ollama 地址";
        Endpoint.Text = useSaved ? saved.Endpoint : ollama ? ModelEndpoint.DefaultOllama : "";
        ModelName.ItemsSource = null;
        ModelName.Text = useSaved ? saved.Model : ollama ? ModelEndpoint.SuggestedOllamaModel : "";
        configuredModel = ModelName.Text.Trim();
        detected = runtimeFound = modelMissing = false;
        installedModelsLackVision = visionDownloadOffered = false;
        managed = ollama && useSaved && saved.ManagedLocally;
        localOnlyConfirmed = ollama && useSaved && saved.LocalOnlyConfirmed;
        InstallStatus.Text = "点击「检测 Ollama」检查本机安装和模型。";
        RunTest.Content = task == ModelTask.Vision ? "用合成图片测试截图识别" : "用示例活动测试报告生成";
        ApiKey.Clear();
        forgetKey = false;
        UpdateLocalActions();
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

    private void CloudConsentChanged(object sender, RoutedEventArgs args) => UpdateModelInputs();

    private void UpdateModelInputs()
    {
        if (ModelInputs is not null) ModelInputs.IsEnabled = Provider != ModelProvider.Cloud || CloudUseAllowed;
    }

    private void ModelNameChanged(object sender, RoutedEventArgs args)
    {
        if (updating || ModelName is null) return;
        var model = ModelName.Text.Trim();
        if (model == configuredModel) return;
        configuredModel = model;
        ConfigurationChanged(sender, args);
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
        managed = localOnlyConfirmed = modelMissing = false;
        installedModelsLackVision = visionDownloadOffered = false;
        var model = ModelName.Text;
        ModelName.ItemsSource = null;
        ModelName.Text = model;
        InstallStatus.Text = "地址已修改，请重新检测 Ollama。";
        updating = false;
        UpdateLocalActions();
        ConfigurationChanged(sender, args);
    }

    private void UpdateDestination()
    {
        Location.Text = Provider switch
        {
            ModelProvider.Ollama => "测试使用示例数据，发送到此电脑上的 Ollama。",
            ModelProvider.Cloud when task == ModelTask.Vision =>
                "测试将向所填接口发送合成图片，费用由服务商计收。使用真实截图前需要另行确认数据去向。",
            ModelProvider.Cloud =>
                "测试将向所填接口发送示例活动文字，费用由服务商计收。实际报告使用选定的文字依据。",
            _ => ""
        };
        var hasSavedKey = SavedKeyId(Endpoint.Text.Trim()) is not null;
        CredentialStatus.Text = hasSavedKey ? "留空可沿用已保存密钥。输入新密钥可替换。"
            : "密钥保存在 Windows 凭据管理器。";
        ForgetKeyButton.IsEnabled = !forgetKey && saved.Provider == ModelProvider.Cloud && saved.CredentialId.HasValue;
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
        if (Provider == ModelProvider.Cloud && !CloudUseAllowed)
            return saved.Provider == ModelProvider.Cloud
                ? saved with { CloudReportAllowed = false, CredentialId = forgetKey ? null : saved.CredentialId,
                    TestPassed = !forgetKey && saved.TestPassed }
                : ModelProfile.Unconfigured;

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
            Provider == ModelProvider.Ollama && localOnlyConfirmed, SavedKeyId(endpoint), passed,
            Provider == ModelProvider.Ollama && managed)
        {
            CloudReportAllowed = task == ModelTask.Report && CloudUseAllowed
        };
    }

    private async void DetectOllama(object sender, RoutedEventArgs args)
    {
        detected = true;
        installedModelsLackVision = false;
        await RunRequestAsync(InstallStatus, "正在检查 Ollama 和本机模型…", async token =>
        {
            runtimeFound = ollama.IsInstalled;
            var address = Endpoint.Text.Trim();
            if (managed && runtimeFound)
            {
                try
                {
                    await ollama.EnableLocalOnlyAsync(token);
                }
                catch
                {
                    localOnlyConfirmed = passed = false;
                    TestStatus.Text = TestPending();
                    throw;
                }
                SetLocalMode();
                return await FillModelsAsync(ManagedOllama.Address, token);
            }
            if (managed && !runtimeFound)
            {
                managed = localOnlyConfirmed = passed = false;
                TestStatus.Text = TestPending();
            }

            var models = await TryDetectModelsAsync(address, token);
            if (models is null && address != ModelEndpoint.DefaultOllama)
            {
                address = ModelEndpoint.DefaultOllama;
                models = await TryDetectModelsAsync(address, token);
            }
            if (models is not null)
                return await FillModelsAsync(address, token, models);
            if (ollama.HasLocalServer)
            {
                await ollama.EnableLocalOnlyAsync(token);
                SetLocalMode();
                return await FillModelsAsync(ManagedOllama.Address, token);
            }

            return runtimeFound ? "已找到 Ollama。点击「关闭云端功能」启动 TimeTrace 使用的本机服务。"
                : "未检测到 Ollama。点击「安装 Ollama」，在 TimeTrace 内下载并校验运行时。";
        });
        await OfferVisionDownloadAsync();
    }

    private async void InstallOllama(object sender, RoutedEventArgs args) =>
        await RunRequestAsync(InstallStatus, "正在准备安装 Ollama…", async token =>
        {
            await ollama.InstallAsync(SetupProgress(token), token);
            return "Ollama 已安装。接下来点击「关闭云端功能」。";
        });

    private async void DisableOllamaCloud(object sender, RoutedEventArgs args)
    {
        await RunRequestAsync(InstallStatus, "正在启动并核验纯本机 Ollama…", async token =>
        {
            await ollama.EnableLocalOnlyAsync(token);
            SetLocalMode();
            return await FillModelsAsync(ManagedOllama.Address, token);
        });
        await OfferVisionDownloadAsync();
    }

    private async void DownloadOllamaModel(object sender, RoutedEventArgs args)
    {
        if (runtimeFound || task != ModelTask.Vision || ConfirmVisionDownload())
            await DownloadOllamaModelAsync();
    }

    private async Task DownloadOllamaModelAsync() =>
        await RunRequestAsync(InstallStatus, "正在检查已安装的兼容模型…", async token =>
        {
            if (!runtimeFound) await ollama.InstallAsync(SetupProgress(token), token);
            await ollama.EnsureCompatibleModelAsync(task, SetupProgress(token), token);
            SetLocalMode();
            return await FillModelsAsync(ManagedOllama.Address, token);
        });

    private async Task OfferVisionDownloadAsync()
    {
        if (!installedModelsLackVision || visionDownloadOffered || !IsVisible || IsBusy) return;
        visionDownloadOffered = true;
        if (ConfirmVisionDownload()) await DownloadOllamaModelAsync();
    }

    private bool ConfirmVisionDownload()
    {
        var size = $"{ModelEndpoint.SuggestedOllamaModel}（约 3.35 GB）";
        var action = runtimeFound ? $"先检查已有视觉模型，缺少时下载 {size}。"
            : $"安装 TimeTrace 所用的本机 Ollama，然后检查已有视觉模型，缺少时下载 {size}。";
        return NoticeWindow.Confirm(Window.GetWindow(this), "下载视觉模型",
            $"当前本机配置缺少可用于截图识别的模型。\n\n{action}", "下载视觉模型");
    }

    private IProgress<string> SetupProgress(CancellationToken token) => new Progress<string>(message =>
    {
        if (request?.Token == token && !token.IsCancellationRequested) InstallStatus.Text = message;
    });

    private async Task<IReadOnlyList<string>?> TryDetectModelsAsync(string address, CancellationToken token)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
        probe.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            return await connection.ListInstalledAsync(address, probe.Token);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is ModelTestException or ArgumentException or OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<string> FillModelsAsync(string address, CancellationToken token,
        IReadOnlyList<string>? models = null)
    {
        models ??= await connection.ListInstalledAsync(address, token);
        var previous = ModelName.Text.Trim();
        var selected = await connection.FindCompatibleLocalModelAsync(address, models, task, previous, token);
        token.ThrowIfCancellationRequested();
        var selection = selected ?? previous;
        var changed = Endpoint.Text.Trim() != address || selection != previous;
        if (Endpoint.Text.Trim() != address) managed = localOnlyConfirmed = false;
        updating = true;
        Endpoint.Text = address;
        ModelName.ItemsSource = models;
        ModelName.Text = selection;
        configuredModel = selection;
        updating = false;
        modelMissing = selected is null;
        installedModelsLackVision = task == ModelTask.Vision && modelMissing && models.Count > 0;
        if (changed) ConfigurationChanged(this, new RoutedEventArgs());
        if (installedModelsLackVision)
            return "检测到已安装的模型，但没有支持图片输入的模型。请选择「下载视觉模型」。";
        if (selected is null)
            return managed ? $"已连接本机 Ollama。点击「{DownloadModel.Content}」，下载后运行示例测试。"
                : "已连接 Ollama，暂未找到适合当前任务的本机模型。启用纯本机服务后可下载推荐模型。";
        return $"已连接 Ollama，已选择 {selected}。";
    }

    private void SetLocalMode()
    {
        var changed = !managed || !localOnlyConfirmed || Endpoint.Text.Trim() != ManagedOllama.Address;
        updating = true;
        Endpoint.Text = ManagedOllama.Address;
        updating = false;
        managed = localOnlyConfirmed = true;
        if (changed) ConfigurationChanged(this, new RoutedEventArgs());
    }

    private void UpdateLocalActions()
    {
        var local = Provider == ModelProvider.Ollama;
        InstallRuntime.Visibility = local && detected && !runtimeFound ? Visibility.Visible : Visibility.Collapsed;
        DisableCloud.IsEnabled = local && runtimeFound && !(managed && localOnlyConfirmed);
        DownloadModel.Content = task == ModelTask.Vision ? "下载视觉模型" : "下载推荐模型";
        DownloadModel.Visibility = local && (installedModelsLackVision || managed && localOnlyConfirmed && modelMissing)
            ? Visibility.Visible : Visibility.Collapsed;
        RunTest.IsEnabled = !local || localOnlyConfirmed;
        LocalModeStatus.Text = !local ? "" : managed && localOnlyConfirmed
            ? "TimeTrace 使用的 Ollama 已关闭云端功能。"
            : localOnlyConfirmed ? "已沿用上次确认的 Ollama 本机配置。"
            : "「关闭云端功能」将启用 TimeTrace 管理的纯本机 Ollama。";
    }

    private async void TestModel(object sender, RoutedEventArgs args)
    {
        if (Provider == ModelProvider.Cloud && !CloudUseAllowed) return;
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

        if (profile.Provider == ModelProvider.Cloud && task == ModelTask.Vision)
        {
            var destination = ModelEndpoint.Chat(profile.Provider, new Uri(profile.Endpoint));
            var sample = task == ModelTask.Vision ? "合成图片" : "示例活动文字";
            if (!NoticeWindow.Confirm(Window.GetWindow(this), "确认云端模型测试",
                    $"将向以下接口发送{sample}和已配置的 API 密钥进行测试，服务商可能计费。\n\n{destination}",
                    "发送示例并测试"))
            {
                return;
            }
        }

        passed = false;
        var lacksVision = false;
        await RunRequestAsync(TestStatus, "正在测试当前模型…", async token =>
        {
            string? key = null;
            if (profile.Provider == ModelProvider.Cloud)
            {
                key = NewKey.Length != 0 ? NewKey : profile.CredentialId is { } id ? readKey(id) : null;
            }

            await ollama.EnsureRunningAsync(profile, token);
            try
            {
                await connection.RunAsync(profile, task, key, token);
            }
            catch (ModelTestException error) when (profile.Provider == ModelProvider.Ollama && error.Issue == ModelTestIssue.NoVision)
            {
                lacksVision = true;
                throw;
            }
            token.ThrowIfCancellationRequested();
            passed = true;
            installedModelsLackVision = false;
            return "测试通过";
        });
        if (lacksVision && IsVisible)
        {
            installedModelsLackVision = true;
            visionDownloadOffered = true;
            UpdateLocalActions();
            if (ConfirmVisionDownload()) await DownloadOllamaModelAsync();
        }
    }

    private async Task RunRequestAsync(TextBlock status, string progress, Func<CancellationToken, Task<string>> operation)
    {
        if (IsBusy) return;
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
        catch (OperationCanceledException) when (attempt.IsCancellationRequested)
        {
            status.Text = "已取消请求。";
        }
        catch (OperationCanceledException)
        {
            status.Text = "连接超时，请检查本机服务或下载网络后重试。";
        }
        catch (ModelTestException error)
        {
            status.Text = error.Issue switch
            {
                ModelTestIssue.CannotConnect when Provider == ModelProvider.Ollama =>
                    "无法连接 Ollama。请重新检测本机服务和地址。",
                ModelTestIssue.CannotConnect => "无法连接云端接口。请检查网络、证书和接口地址。",
                ModelTestIssue.MissingModel when Provider == ModelProvider.Ollama =>
                    $"未找到所选本机模型。请重新检测或点击「{DownloadModel.Content}」。",
                ModelTestIssue.MissingModel => "接口或模型不存在。请核对基址和模型名称。",
                ModelTestIssue.NoVision => "模型不支持图片输入。请为截图识别选择视觉模型。",
                ModelTestIssue.LocalUnverified => "无法确认模型在本机推理。请启用纯本机 Ollama，并选择已下载的模型。",
                ModelTestIssue.InvalidKey => "密钥无效或权限不足。请检查 API 密钥及模型访问权限。",
                ModelTestIssue.Timeout => "请求超时。请确认服务可用，或选择响应更快的模型后重试。",
                ModelTestIssue.RateLimited => "服务限流。请稍后重试或检查账号配额。",
                ModelTestIssue.Redirect => "接口返回重定向。请直接填写服务商提供的 HTTPS 接口地址。",
                ModelTestIssue.InvalidResponse => "返回内容未通过示例验证。请检查模型能力或换用已通过测试的模型。",
                _ => "服务拒绝请求。请检查模型名称、接口版本及服务状态。"
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or PlatformNotSupportedException or InvalidDataException)
        {
            status.Text = error.Message;
        }
        catch (Win32Exception)
        {
            status.Text = Provider == ModelProvider.Ollama
                ? "无法启动本机 Ollama。请检查 Windows 权限后重试。"
                : "无法读取保存的密钥。请重新输入密钥或检查 Windows 凭据管理器。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or JsonException)
        {
            status.Text = "Ollama 操作未完成。请检查网络、磁盘空间和本机访问权限后重试。";
        }
        finally
        {
            if (Provider == ModelProvider.Ollama) runtimeFound = ollama.IsInstalled;
            UpdateLocalActions();
            request = null;
            Fields.IsEnabled = true;
            CancelTest.Visibility = Visibility.Collapsed;
            BusyChanged?.Invoke();
        }
    }

    internal void Cancel() => request?.Cancel();
    private void CancelRequest(object sender, RoutedEventArgs args) => Cancel();

    internal void UpdateQuickSetup(bool canStart, bool isActive)
    {
        QuickSetup.IsEnabled = canStart;
        CancelQuickSetup.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
        Source.IsEnabled = ConfiguredFields.IsEnabled = !isActive;
    }

    private void StartQuickSetup(object sender, RoutedEventArgs args) => QuickSetupRequested?.Invoke(task);
    private void StopQuickSetup(object sender, RoutedEventArgs args) => QuickSetupCanceled?.Invoke();
}
