using System.Windows;
using TimeTrace.Core;
using TimeTrace.Models;
using TimeTrace.Windows.Capture;
using TimeTrace.Windows.Desktop;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private readonly SamplingSchedule samplingSchedule = new();
    private bool displaySettingsNeedRefresh;
    private const string FullscreenCapturePause = "退出全屏后将自动恢复定时截图和识别。";

    private void InitializeSamplingDisplays()
    {
        if (recordingPreferences.DisplayIds is not null) return;

        var displayIds = ListAvailableSamplingDisplays().Select(target => target.DisplayId!).ToArray();
        if (displayIds.Length == 0) return;

        recordingPreferences = recordingPreferences with
        {
            DisplayIds = displayIds, CloudConsent = null, CloudContextConfirmed = false
        };
        SaveRecordingPreferences(recordingPreferences);
    }

    private static IReadOnlyList<CaptureTarget> ListAvailableSamplingDisplays()
    {
        var displays = CaptureTargets.ListDisplays();
        return CaptureTargets.SelectDisplays(displays, displays.Select(target => target.DisplayId).OfType<string>());
    }

    private async Task TickSamplingAsync()
    {
        var now = Environment.TickCount64;
        RefreshCapturePlanWindow();
        if (displaySettingsNeedRefresh && now >= displayReadyAt)
            InitializeSamplingDisplays();
        pendingSamples.DiscardExpired(now);
        if (displaySettingsNeedRefresh && SamplingSettings.IsExpanded && IsVisible && now >= displayReadyAt)
        {
            RefreshSamplingDisplays(SamplingDisplays.SelectedItems.OfType<CaptureTarget>().Select(target => target.DisplayId!).ToArray());
        }

        var profile = modelSettings?.Vision;
        var reason = AutomaticBlockReason(profile);
        var interruption = automaticCapture ? reason : recognizing ? IdleBlockReason() : null;
        if (interruption is not null)
        {
            InterruptCapture(interruption);
        }

        if (reason is not null)
        {
            fingerprints.Clear();
        }

        var busy = collectingSamples || (Recording.IsBusy && (!automaticCapture || Recording.IsCancelling)) ||
            CaptureSelection.Visibility == Visibility.Visible;
        if (!samplingSchedule.TryTakeSample(now, recordingPreferences.SamplingSeconds, reason is null, busy) ||
            profile is null || excludedApplications is not { } rules)
        {
            return;
        }

        var targets = CaptureTargets.SelectDisplays(CaptureTargets.ListDisplays(), recordingPreferences.DisplayIds ?? []);
        if (targets.Count == 0)
        {
            AutomaticResult.Text = "上次采样已跳过 · 当前无法确认已选显示器。";
            NoteCaptureOutcome(CaptureOutcome.CaptureFailed, now);
            return;
        }

        var foregroundTarget = targets.FirstOrDefault(target => desktopMonitor?.MatchesForegroundTarget(target) == true);
        if (foregroundTarget is null)
        {
            AutomaticResult.Text = "上次采样已跳过 · 前台窗口不在已选显示器上。";
            return;
        }

        await CollectScheduledBatchAsync(foregroundTarget, profile, rules, now);
    }

    private string? AutomaticBlockReason(ModelProfile? profile) => AutomaticBlock(profile)?.Detail;

    private CaptureIndicator? AutomaticBlock(ModelProfile? profile)
    {
        if (Recording.State != RecordingState.Recording)
        {
            return new("定时采集未运行", "定时采集未运行。");
        }

        if (!IsCapturePlanOpen(DateTimeOffset.UtcNow))
            return new("计划时段外", "定时采集将在下一个计划时段继续。");

        if (desktopMonitor is not { Availability: DesktopAvailability.Ready })
        {
            var availability = desktopMonitor?.Availability;
            return new(availability == DesktopAvailability.Locked ? "Windows 已锁屏" :
                availability == DesktopAvailability.Suspended ? "Windows 休眠中" : "Windows 桌面不可用",
                "桌面恢复可用后会重新采样。", BlocksManual: true);
        }

        if (Environment.TickCount64 < displayReadyAt)
        {
            return new("正在更新显示配置", "显示配置稳定后会重新检查采集目标。", BlocksManual: true);
        }

        if (IdleBlockReason() is { } idle)
        {
            return new(desktopMonitor?.GetIdleDuration() is null ? "无法确认键鼠活动" : "键鼠闲置",
                idle, BlocksManual: true);
        }

        if (excludedApplications is null || exclusionsDirty)
        {
            return new("等待保存排除规则", "保存排除规则后会重新检查画面。", BlocksManual: true);
        }

        if (recordingPreferences.DisplayIds is not { Length: > 0 })
        {
            return new("等待选择显示器", "请在「定时采集设置」中选择并保存显示器。");
        }

        if (modelSettingsReadFailed || profile is not { TestPassed: true, Provider: not ModelProvider.None })
        {
            return new("等待配置视觉模型", "请在「设置 → 配置 AI 模型」中测试并保存截图识别模型。");
        }

        if (recordingPreferences.AllowsAutomaticCapture(profile))
            return desktopMonitor.HasFullscreenForeground()
                ? new("全屏期间暂停采集", FullscreenCapturePause)
                : null;

        return profile.Provider == ModelProvider.Cloud
                ? new("等待确认云端截图去向", "请在「配置 AI 模型 → 截图识别 → 自定义云端」中确认。")
                : new("等待确认本机推理", "请在模型设置中确认本机推理。");
    }

    private string? IdleBlockReason()
    {
        var idle = desktopMonitor?.GetIdleDuration();
        if (SamplingSchedule.InputRecentlyActive(idle, recordingPreferences.IdleSeconds))
        {
            return null;
        }

        return idle is null ? "采集暂停 · 无法确认键鼠活动。" : "采集暂停 · 键鼠闲置。";
    }

    private void OpenSamplingSettings(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, args.OriginalSource))
        {
            RefreshSamplingDisplays(recordingPreferences.DisplayIds ?? []);
            UpdateSamplingDestination();
        }
    }

    private void RefreshSamplingDisplays(string[] selection)
    {
        displaySettingsNeedRefresh = false;
        var available = ListAvailableSamplingDisplays();
        SamplingDisplays.ItemsSource = available;
        foreach (var target in CaptureTargets.SelectDisplays(available, selection))
        {
            SamplingDisplays.SelectedItems.Add(target);
        }

        var missing = (recordingPreferences.DisplayIds?.Length ?? 0) -
            CaptureTargets.SelectDisplays(available, recordingPreferences.DisplayIds ?? []).Count;
        SamplingDisplaysStatus.Text = missing > 0 ? $"{missing} 块已保存的显示器暂不可用。"
            : available.Count == 0 ? "当前没有能够可靠识别的显示器。" : "";
    }

    private void UpdateSamplingDestination()
    {
        var profile = modelSettingsReadFailed ? null : modelSettings?.Vision;
        SamplingDestination.Text = profile switch
        {
            { Provider: ModelProvider.Ollama } => "",
            { Provider: ModelProvider.Cloud, TestPassed: true } => recordingPreferences.AllowsAutomaticCapture(profile)
                ? $"已允许定时截图发送至 {profile.Endpoint}。更改显示器后需重新授权。"
                : "定时截图尚未获准发送。授权入口在「配置 AI 模型 → 截图识别 → 自定义云端」。",
            _ => "定时采集使用当前截图识别模型。"
        };
        SamplingDestination.Visibility = SamplingDestination.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SaveSamplingSettings(object sender, RoutedEventArgs args)
    {
        if (!int.TryParse(SamplingInterval.Text, out var interval) || !int.TryParse(IdleThreshold.Text, out var idle) ||
            !SamplingSchedule.ValidIntervals(interval, idle))
        {
            SamplingSettingsStatus.Text = "采样间隔可设为 5–3600 秒，闲置阈值可设为 30–86400 秒。";
            return;
        }

        var ids = SamplingDisplays.SelectedItems.OfType<CaptureTarget>().Select(target => target.DisplayId!).ToArray();
        var selected = CaptureTargets.SelectDisplays(CaptureTargets.ListDisplays(), ids);
        if (selected.Count != ids.Length || (ids.Length > 0 && Environment.TickCount64 < displayReadyAt))
        {
            RefreshSamplingDisplays(ids);
            SamplingSettingsStatus.Text = "显示配置已变化，请确认选择后重新保存。";
            return;
        }

        var sameSelection = ids.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(recordingPreferences.DisplayIds ?? []);
        var consent = sameSelection ? recordingPreferences.CloudConsent : null;
        var next = recordingPreferences with
        {
            SamplingSeconds = interval, IdleSeconds = idle, DisplayIds = ids,
            CloudConsent = consent, CloudContextConfirmed = sameSelection && recordingPreferences.CloudContextConfirmed
        };
        if (!SaveRecordingPreferences(next))
        {
            SamplingSettingsStatus.Text = "无法保存定时采集设置，当前设置仍在生效。";
            return;
        }

        ResetSampling();
        if (automaticCapture)
        {
            InterruptCapture("定时采集设置已更改，本轮采样已取消。");
        }

        RefreshSamplingDisplays(ids);
        UpdateSamplingDestination();
        SamplingSettingsStatus.Text = "定时采集设置已保存。";
        RefreshCapturePresentation();
    }

    private bool ConfirmScheduledCloudCapture(ModelProfile profile, bool newKey)
    {
        if (!newKey && recordingPreferences.AllowsAutomaticCapture(profile)) return true;
        var endpoint = ModelEndpoint.Chat(profile.Provider, ModelEndpoint.Parse(profile.Provider, profile.Endpoint));
        return NoticeWindow.Confirm(this, "确认定时发送真实截图",
            $"开始记录后，定时识别会向以下接口发送所选显示器的真实截图、可用的应用名及少量近期归属和动作标签。当前已选 {recordingPreferences.DisplayIds?.Length ?? 0} 块显示器，变更选择后需重新授权。服务商可能计费。\n\n{endpoint}",
            "允许定时发送");
    }

    private bool SaveScheduledCloudConsent(ModelProfile? profile)
    {
        var confirmed = profile is not null;
        if (recordingPreferences.CloudConsent == profile && recordingPreferences.CloudContextConfirmed == confirmed)
            return true;

        var next = recordingPreferences with { CloudConsent = profile, CloudContextConfirmed = confirmed };
        if (!SaveRecordingPreferences(next)) return false;

        ResetSampling();
        if (automaticCapture) InterruptCapture("云端定时截图授权已更改，本轮采样已取消。");
        UpdateSamplingDestination();
        RefreshCapturePresentation();
        return true;
    }
}
