using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TimeTrace.Core;
using TimeTrace.Models;
using TimeTrace.Storage;
using TimeTrace.Windows;
using TimeTrace.Windows.Capture;
using TimeTrace.Windows.Desktop;
using TimeTrace.Windows.Security;

namespace TimeTrace.Desktop;

public partial class MainWindow : Window
{
    private const int DisplaySettleMilliseconds = 1500;
    private readonly RecordingPreferencesFile recordingPreferencesFile;
    private RecordingPreferences recordingPreferences;
    private readonly StartupRegistration startupRegistration = new(Path.Combine(AppContext.BaseDirectory, "TimeTrace.Desktop.exe"));
    internal CaptureSession Recording { get; }
    private bool recognitionSelection;
    private bool recognizing;
    private string? captureInterruption;
    private WindowsDesktopMonitor? desktopMonitor;
    private HwndSource? windowSource;
    private int? lastDisplayCount;
    private long displayReadyAt;
    private readonly ExcludedApplicationsFile exclusionsFile = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TimeTrace", "excluded-applications.txt"));
    private string[]? excludedApplications;
    private bool exclusionsDirty;
    private readonly ModelSettingsFile modelSettingsFile;
    private ModelSettings? modelSettings;
    private ModelSettingsWindow? modelWindow;
    private bool modelSettingsReadFailed;
    private readonly DispatcherTimer desktopRefresh = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(1)
    };

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TimeTrace", "model-settings.json"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TimeTrace", "recording-preferences.json"))
    {
    }

    internal MainWindow(string modelSettingsPath, string recordingPreferencesPath)
    {
        modelSettingsFile = new ModelSettingsFile(modelSettingsPath);
        recordingPreferencesFile = new RecordingPreferencesFile(recordingPreferencesPath);
        InitializeComponent();
        recordingPreferences = LoadRecordingPreferences();
        Recording = new CaptureSession(recordingPreferences.InitialState);
        Recording.Changed += RefreshRecordingStatus;
        RestoreRecording.IsChecked = recordingPreferences.RestoreState;
        SamplingInterval.Text = recordingPreferences.SamplingSeconds.ToString();
        IdleThreshold.Text = recordingPreferences.IdleSeconds.ToString();
        ReadStartupRegistration();
        LoadExclusions();
        LoadModelSettings();
        RefreshRecordingStatus();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                if (!recognizing)
                {
                    InterruptCapture("本次截图已取消。");
                }
                modelWindow?.Close();
            }

            RefreshDesktopStatus();
        };
        desktopRefresh.Tick += async (_, _) =>
        {
            if (IsVisible || Recording.IsBusy || Recording.State == RecordingState.Recording)
            {
                RefreshDesktopStatus();
            }

            await TickSamplingAsync();
        };
    }

    internal void ToggleRecordingState()
    {
        if (Recording.State == RecordingState.Recording)
        {
            InterruptCapture("记录已暂停，本次请求已取消。");
        }

        Recording.Toggle();
        samplingSchedule.Reset();
        if (recordingPreferences.RestoreState)
        {
            SaveRecordingPreferences(recordingPreferences with { LastState = Recording.State });
        }
    }

    internal Task StopRecording()
    {
        InterruptCapture("正在退出，本次请求已取消。");
        modelWindow?.CancelRequests();
        return Recording.Stop();
    }

    internal string RecordingDescription => Recording.State switch
    {
        RecordingState.Paused => "记录已暂停",
        RecordingState.Exiting => "正在退出",
        RecordingState.Recording when Recording.IsCancelling => "正在取消请求",
        RecordingState.Recording when Recording.IsBusy => "正在处理请求",
        RecordingState.Recording => "记录已开启",
        _ => "记录未开启"
    };

    internal string ToggleRecordingLabel => Recording.State switch
    {
        RecordingState.Recording => "暂停记录",
        RecordingState.Paused => "恢复记录",
        _ => "开始记录"
    };

    private void RefreshRecordingStatus()
    {
        RecordingStatus.Text = RecordingDescription;
        ToggleRecording.Content = ToggleRecordingLabel;
        ToggleRecording.IsEnabled = Recording.State != RecordingState.Exiting;
        RefreshDesktopStatus();
    }

    private void ToggleRecordingClicked(object sender, RoutedEventArgs args) => ToggleRecordingState();

    private RecordingPreferences LoadRecordingPreferences()
    {
        try
        {
            return recordingPreferencesFile.Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            StartupStatus.Text = "无法读取启动偏好，本次从记录未开启状态启动。";
            return new RecordingPreferences();
        }
    }

    private void RestoreRecordingChanged(object sender, RoutedEventArgs args)
    {
        SaveRecordingPreferences(recordingPreferences with { RestoreState = RestoreRecording.IsChecked == true, LastState = Recording.State });
        RestoreRecording.IsChecked = recordingPreferences.RestoreState;
    }

    private bool SaveRecordingPreferences(RecordingPreferences preferences)
    {
        try
        {
            recordingPreferencesFile.Save(preferences);
            recordingPreferences = preferences;
            StartupStatus.Text = "";
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StartupStatus.Text = "无法保存记录偏好。下次启动将使用上次成功保存的设置。";
            return false;
        }
    }

    private void ReadStartupRegistration()
    {
        try
        {
            StartWithWindows.IsChecked = startupRegistration.IsEnabled();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            StartupStatus.Text = "无法读取 Windows 启动项。";
        }
    }

    private void StartWithWindowsChanged(object sender, RoutedEventArgs args)
    {
        try
        {
            startupRegistration.SetEnabled(StartWithWindows.IsChecked == true);
            StartupStatus.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            StartWithWindows.IsChecked = StartWithWindows.IsChecked != true;
            StartupStatus.Text = error is InvalidOperationException ? error.Message : "无法更新 Windows 启动项，请检查启动设置权限。";
        }
    }

    internal void ShowFirstModelSetup()
    {
        if (modelSettings is null && !modelSettingsReadFailed && IsVisible)
        {
            ShowModelSettings();
        }
    }

    private void LoadModelSettings()
    {
        try
        {
            var settings = modelSettingsFile.Read();
            if (recognizing && settings?.Vision != modelSettings?.Vision)
            {
                InterruptCapture("截图识别模型已更改，本次请求已取消。");
            }

            if (settings?.Vision != modelSettings?.Vision)
            {
                samplingSchedule.Reset();
                if (modelSettings is not null && recordingPreferences.CloudConsent is not null)
                {
                    recordingPreferences = recordingPreferences with { CloudConsent = null };
                    SaveRecordingPreferences(recordingPreferences);
                }
            }

            modelSettings = settings;
            modelSettingsReadFailed = false;
            var profiles = modelSettings ?? ModelSettings.Empty;
            ModelStatus.Text = $"截图识别 · {DescribeModel(profiles.Vision)}\n报告生成 · {DescribeModel(profiles.Report)}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            modelSettingsReadFailed = true;
            if (recognizing)
            {
                InterruptCapture("无法读取截图识别模型设置，本次请求已取消。");
            }

            ModelStatus.Text = "无法读取 AI 模型设置。请打开设置检查。";
        }

        UpdateSamplingDestination();
    }

    private static string DescribeModel(ModelProfile profile)
    {
        if (profile.Provider == ModelProvider.None)
        {
            return "暂未配置";
        }

        var provider = profile.Provider == ModelProvider.Ollama ? "本机" : "云端";
        var tested = profile.TestPassed ? "上次测试通过" : "尚未通过测试";
        return $"{provider} · {profile.Model} · {tested}";
    }

    private void OpenModelSettings(object sender, RoutedEventArgs args) => ShowModelSettings();

    internal ModelSettingsWindow ShowModelSettings()
    {
        if (modelWindow is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new ModelSettingsWindow(modelSettingsFile, modelSettings, modelSettingsReadFailed) { Owner = this };
        modelWindow = window;
        window.Closed += (_, _) =>
        {
            modelWindow = null;
            if (window.SavedSettings is not null)
            {
                LoadModelSettings();
            }
        };
        window.Show();
        return window;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        windowSource = HwndSource.FromHwnd(handle);
        if (windowSource is null)
        {
            DesktopStatus.Text = "无法连接到 Windows 窗口，暂不能截图。";
            return;
        }

        desktopMonitor = new WindowsDesktopMonitor(handle);
        desktopMonitor.Changed += OnDesktopChanged;
        windowSource.AddHook(ObserveWindowMessage);
        desktopRefresh.Start();
        RefreshDesktopStatus();
    }

    protected override void OnClosed(EventArgs e)
    {
        desktopRefresh.Stop();
        windowSource?.RemoveHook(ObserveWindowMessage);
        desktopMonitor?.Dispose();
        desktopMonitor = null;
        base.OnClosed(e);
    }

    private nint ObserveWindowMessage(nint window, int message, nint parameter, nint data, ref bool handled)
    {
        desktopMonitor?.ObserveWindowMessage(message, parameter);
        return 0;
    }

    private void OnDesktopChanged(DesktopChange change)
    {
        if (change == DesktopChange.Display)
        {
            InvalidateDisplay("显示配置或缩放发生变化，请重新选择截图目标。");
        }
        else if (change is DesktopChange.Session or DesktopChange.Power)
        {
            samplingSchedule.Reset();
            displayReadyAt = Environment.TickCount64 + DisplaySettleMilliseconds;
            InterruptCapture("Windows 会话或电源状态发生变化，本次请求已取消。");
        }

        var availability = RefreshDesktopStatus();
        var eventDetail = change switch
        {
            DesktopChange.Session => $"Windows 会话变化 · {DescribeAvailability(availability)}",
            DesktopChange.Power => $"Windows 电源状态变化 · {DescribeAvailability(availability)}",
            DesktopChange.Display => "Windows 显示配置或缩放已变化",
            _ => null
        };
        if (eventDetail is not null)
        {
            DesktopEvent.Text = $"最近系统事件 · {DateTime.Now:HH:mm:ss} · {eventDetail}";
        }
    }

    private DesktopAvailability RefreshDesktopStatus()
    {
        if (desktopMonitor is not { } monitor)
        {
            CaptureButton.IsEnabled = false;
            RecognizeNow.IsEnabled = false;
            return DesktopAvailability.SessionNotificationsUnavailable;
        }

        var availability = monitor.Availability;
        if (availability != DesktopAvailability.Ready)
        {
            CaptureButton.IsEnabled = false;
            RecognizeNow.IsEnabled = false;
            DesktopStatus.Text = $"桌面状态 · {DescribeAvailability(availability)}";
            InterruptCapture($"{DescribeAvailability(availability)}，本次截图已取消。");
            return availability;
        }

        var displayCount = monitor.DisplayCount;
        if (lastDisplayCount.HasValue && displayCount != lastDisplayCount.Value)
        {
            InvalidateDisplay("显示器数量发生变化，请重新选择截图目标。");
        }

        lastDisplayCount = displayCount;
        var application = monitor.GetForegroundApplication() ?? "未知";
        var idleDuration = monitor.GetIdleDuration();
        var idle = idleDuration is { } duration ? $"{(long)duration.TotalSeconds} 秒" : "未知";
        var settling = Environment.TickCount64 < displayReadyAt;
        var stability = settling ? " · 正在更新显示配置" : "";
        DesktopStatus.Text = $"桌面可用 · 前台 {application} · 无输入 {idle} · {displayCount} 块显示器{stability}";
        CaptureButton.IsEnabled = excludedApplications is not null && !exclusionsDirty && !Recording.IsBusy &&
            Recording.State is RecordingState.NotStarted or RecordingState.Recording &&
            CaptureSelection.Visibility != Visibility.Visible && !settling;
        RecognizeNow.IsEnabled = CaptureButton.IsEnabled && Recording.State == RecordingState.Recording;
        return availability;
    }

    private void LoadExclusions()
    {
        try
        {
            var saved = exclusionsFile.Read();
            ExcludedApplicationInput.Text = string.Join(Environment.NewLine, saved);
            excludedApplications = ParseExclusions(saved);
            exclusionsDirty = false;
            ShowExclusionsStatus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            PrivacyStatus.Text = "无法读取排除规则。请检查内容并保存规则后再截图。";
            CaptureStatus.Text = PrivacyStatus.Text;
        }
    }

    private void ExclusionsChanged(object sender, RoutedEventArgs args)
    {
        exclusionsDirty = true;
        if (IsLoaded)
        {
            InterruptCapture("排除规则尚未保存，请先保存再截图。");
            PrivacyStatus.Text = "排除规则有未保存的修改。";
            RefreshDesktopStatus();
        }
    }

    private void SaveExclusions(object sender, RoutedEventArgs args)
    {
        if (Recording.IsBusy)
        {
            return;
        }

        try
        {
            var next = ParseExclusions(ExcludedApplicationInput.Text.Split('\n'));
            exclusionsFile.Save(next);
            excludedApplications = next;
            exclusionsDirty = false;
            if (CaptureSelection.Visibility == Visibility.Visible)
            {
                HideCaptureSelection();
            }

            ShowExclusionsStatus();
            CaptureStatus.Text = "排除规则已保存。";
        }
        catch (ArgumentException error)
        {
            PrivacyStatus.Text = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PrivacyStatus.Text = "无法保存排除规则，当前生效的规则未更新。";
        }

        RefreshDesktopStatus();
    }

    private static string[] ParseExclusions(IEnumerable<string> entries)
    {
        var names = entries.Select(entry => entry.Trim()).Where(entry => entry.Length != 0).ToArray();
        if (names.Any(name => name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                              CapturePrivacyGuard.NormalizeApplication(name).Trim().Length == 0 ||
                              name is "." or ".."))
        {
            throw new ArgumentException("每行请输入一个有效的可执行文件名。");
        }

        return names.DistinctBy(CapturePrivacyGuard.NormalizeApplication, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void ShowExclusionsStatus()
    {
        PrivacyStatus.Text = $"生效规则 · {excludedApplications?.Length ?? 0} 条";
    }

    private void InvalidateDisplay(string reason)
    {
        displayReadyAt = Environment.TickCount64 + DisplaySettleMilliseconds;
        samplingSchedule.Reset();
        displaySettingsNeedRefresh = true;
        InterruptCapture(reason);
    }

    private void InterruptCapture(string reason)
    {
        if (CaptureSelection.Visibility == Visibility.Visible)
        {
            HideCaptureSelection();
            CaptureStatus.Text = reason;
        }

        if (Recording.IsBusy && !Recording.IsCancelling)
        {
            captureInterruption = reason;
            CaptureStatus.Text = reason;
            Recording.Cancel();
        }
    }

    private static string DescribeAvailability(DesktopAvailability availability) => availability switch
    {
        DesktopAvailability.Ready => "桌面可用",
        DesktopAvailability.Locked => "Windows 已锁屏",
        DesktopAvailability.Disconnected => "Windows 会话已断开",
        DesktopAvailability.Suspended => "Windows 正在进入睡眠",
        DesktopAvailability.InputDesktopUnavailable => "当前无法访问输入桌面",
        _ => "无法监测 Windows 会话"
    };

    private void OpenCaptureSelection(object sender, RoutedEventArgs args) => BeginTargetSelection(recognition: false);
    private void RecognizeNowClicked(object sender, RoutedEventArgs args) => RequestRecognition();

    internal void RequestRecognition() => BeginTargetSelection(recognition: true);

    private void BeginTargetSelection(bool recognition)
    {
        RefreshDesktopStatus();
        if (!(recognition ? RecognizeNow.IsEnabled : CaptureButton.IsEnabled))
        {
            return;
        }

        if (recognition && (modelSettingsReadFailed || modelSettings?.Vision is not { TestPassed: true, Provider: not ModelProvider.None }))
        {
            CaptureStatus.Text = "请在「设置 · AI 模型」中保存已通过测试的截图识别模型。";
            return;
        }

        recognitionSelection = recognition;
        ConfirmCapture.Content = recognition ? "识别所选目标" : "截取所选目标";
        CaptureTargetList.ItemsSource = CaptureTargets.ListDisplays().Concat(CaptureTargets.ListWindows()).ToArray();
        CaptureSelection.Visibility = Visibility.Visible;
        CaptureStatus.Text = "请选择一块显示器或一个窗口。";
        RefreshDesktopStatus();
        if (CaptureSelection.Visibility == Visibility.Visible)
        {
            CaptureTargetList.Focus();
        }
    }

    private void CaptureTargetChanged(object sender, RoutedEventArgs args) =>
        ConfirmCapture.IsEnabled = CaptureTargetList.SelectedItem is CaptureTarget;

    private void CancelSelection(object sender, RoutedEventArgs args)
    {
        HideCaptureSelection();
        CaptureStatus.Text = "已取消截图。";
        RefreshDesktopStatus();
    }

    private void HideCaptureSelection()
    {
        CaptureSelection.Visibility = Visibility.Collapsed;
        CaptureTargetList.ItemsSource = null;
    }

    private async void CaptureSelected(object sender, RoutedEventArgs args)
    {
        var availability = RefreshDesktopStatus();
        if (Recording.IsBusy || exclusionsDirty || excludedApplications is not { } activeRules ||
            availability != DesktopAvailability.Ready ||
            Environment.TickCount64 < displayReadyAt || CaptureSelection.Visibility != Visibility.Visible ||
            CaptureTargetList.SelectedItem is not CaptureTarget target)
        {
            return;
        }

        var profile = recognitionSelection ? modelSettings?.Vision : null;
        if (recognitionSelection && (profile is not { TestPassed: true, Provider: not ModelProvider.None } ||
            Recording.State != RecordingState.Recording))
        {
            InterruptCapture("请先开始记录并配置已通过测试的截图识别模型。");
            return;
        }

        try
        {
            if (profile is not null && !ConfirmRecognition(profile, target))
            {
                return;
            }
        }
        catch (ArgumentException error)
        {
            InterruptCapture(error.Message);
            return;
        }

        if (CaptureSelection.Visibility != Visibility.Visible || CaptureTargetList.SelectedItem != target ||
            (profile is not null && (modelSettingsReadFailed || profile != modelSettings?.Vision)))
        {
            return;
        }

        HideCaptureSelection();
        await RunCaptureAsync([target], profile, activeRules, scheduled: false);
    }

    private async Task RunCaptureAsync(IReadOnlyList<CaptureTarget> targets, ModelProfile? profile,
        string[] activeRules, bool scheduled)
    {
        captureInterruption = null;
        recognizing = profile is not null;
        automaticCapture = scheduled;
        using var attempt = Recording.TryBegin(requiresRecording: recognizing);
        if (attempt is null)
        {
            recognizing = false;
            automaticCapture = false;
            return;
        }

        var token = attempt.Token;
        var status = scheduled ? AutomaticResult : CaptureStatus;
        ApplyExclusions.IsEnabled = false;
        ExcludedApplicationInput.IsEnabled = false;

        try
        {
            token.ThrowIfCancellationRequested();
            var results = new List<string>();
            foreach (var target in targets)
            {
                status.Text = scheduled ? $"正在采集 · {target.Label}" : "正在截取所选目标。";
                var result = await CaptureTargetAsync(target);
                if (scheduled)
                {
                    results.Add($"{target.Label} · {result}");
                }
                else
                {
                    status.Text = result;
                }
            }

            token.ThrowIfCancellationRequested();
            if (scheduled)
            {
                status.Text = $"最近采样 · {DateTime.Now:HH:mm:ss}\n{string.Join(Environment.NewLine, results)}";
            }
        }
        catch (OperationCanceledException)
        {
            status.Text = captureInterruption ?? "已取消截图。";
        }
        finally
        {
            recognizing = false;
            automaticCapture = false;
            ApplyExclusions.IsEnabled = true;
            ExcludedApplicationInput.IsEnabled = true;
        }

        async Task<string> CaptureTargetAsync(CaptureTarget target)
        {
            try
            {
                EnsureEligible();
                using var privacy = new CapturePrivacyGuard(target, activeRules);
                var result = await ScreenCapture.CaptureAsync(privacy, token);
                try
                {
                    // Give queued window-change notifications a chance to invalidate this frame.
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    ValidateBeforeDelivery();
                    if (profile is null)
                    {
                        return $"截图完成 · {result.Width} × {result.Height} · JPEG {result.Jpeg.Length / 1024.0:0.0} KB";
                    }

                    status.Text = scheduled ? $"正在识别 · {target.Label}" : "正在识别所选目标。";
                    var key = profile.Provider == ModelProvider.Cloud && profile.CredentialId is { } id
                        ? new WindowsCredentialStore().Read(ModelSettingsWindow.CredentialName(id)) : null;
                    using var models = new ModelConnectionTest();
                    var summary = await models.DescribeScreenshotAsync(profile, result.Jpeg, key, ValidateBeforeDelivery, token);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    ValidateBeforeDelivery();
                    return $"识别结果 · {summary}";
                }
                finally
                {
                    Array.Clear(result.Jpeg);
                }

                void ValidateBeforeDelivery()
                {
                    EnsureEligible();
                    ScreenCapture.ValidateForDelivery(privacy, token);
                }
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            catch (TimeoutException)
            {
                return "等待截图超时，请确认目标可见后重试。";
            }
            catch (ModelTestException error)
            {
                return error.Issue switch
                {
                    ModelTestIssue.Timeout => "识别超时。请检查模型响应后重试。",
                    ModelTestIssue.InvalidKey => "识别失败。请在模型设置中检查密钥。",
                    ModelTestIssue.NoVision => "模型不支持图片。请在模型设置中更换视觉模型。",
                    ModelTestIssue.InvalidResponse => "模型没有返回可用的活动摘要。",
                    _ => "识别失败。请在「设置 · AI 模型」中检查并测试当前模型。"
                };
            }
            catch (Win32Exception)
            {
                return "识别失败。请在模型设置中检查 Windows 保存的密钥。";
            }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException
                                          or IOException or COMException or UnauthorizedAccessException or ArgumentException)
            {
                Debug.WriteLine($"Screenshot failed: {error.GetType().Name} (0x{error.HResult:X8})");
                return error is NotSupportedException or InvalidOperationException
                    ? error.Message : "无法截取画面，请重新选择屏幕或窗口。";
            }
        }

        void EnsureEligible()
        {
            RefreshDesktopStatus();
            var reason = scheduled ? AutomaticBlockReason(modelSettings?.Vision) :
                profile is not null ? IdleBlockReason() : null;
            if (reason is not null)
            {
                InterruptCapture(reason);
            }

            token.ThrowIfCancellationRequested();
        }
    }

    private bool ConfirmRecognition(ModelProfile profile, CaptureTarget target)
    {
        var endpoint = ModelEndpoint.Parse(profile.Provider, profile.Endpoint);
        if (profile.Provider != ModelProvider.Cloud)
        {
            return true;
        }

        var destination = ModelEndpoint.Chat(profile.Provider, endpoint);
        return System.Windows.MessageBox.Show(this,
            $"将截取「{target.Label}」的一帧，并将真实截图发送到以下地址进行识别。服务商可能计费。\n\n{destination}",
            "确认发送真实截图", MessageBoxButton.OKCancel, MessageBoxImage.Information,
            MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }
}
