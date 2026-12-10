using System.ComponentModel;
using System.IO;
using System.Windows;
using TimeTrace.Core;
using TimeTrace.Models;
using TimeTrace.Windows.Security;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private ReportPreviewWindow? reportPreviewWindow;
    private ReportHistoryWindow? reportHistoryWindow;

    private void OpenReportPreview(object sender, RoutedEventArgs args) => ShowReportPreview();

    private bool ShowReportPreview(ReportRetry? retry = null)
    {
        if (reportPreviewWindow is { } existing)
        {
            if (retry is null || existing.IsGenerating)
            {
                BringForward(existing);
                return retry is null;
            }
            existing.Close();
        }

        try
        {
            RefreshDesktopStatus();
            var zone = retry is null ? TimeZoneInfo.Local : ReportHistoryWindow.StoredZone(retry.Report.TimeZone);
            var window = new ReportPreviewWindow(History, zone, GenerateAiReportAsync, retry) { Owner = this };
            reportPreviewWindow = window;
            window.ReportHistoryChanged += () => reportHistoryWindow?.Refresh();
            window.Closed += (_, _) =>
            {
                reportPreviewWindow = null;
                reportHistoryWindow?.Refresh();
            };
            window.Show();
            return true;
        }
        catch (Exception error) when (IsHistoryFailure(error))
        {
            System.Windows.MessageBox.Show(this, "暂时无法打开本地活动库，请重试。", "生成报告",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
    }

    private void OpenReportHistory(object sender, RoutedEventArgs args)
    {
        if (reportHistoryWindow is { } existing)
        {
            BringForward(existing);
            return;
        }

        try
        {
            var window = new ReportHistoryWindow(History, () => reportPreviewWindow?.ActiveReportId,
                item => ShowReportPreview(item), ShowReportSourceAsync) { Owner = this };
            reportHistoryWindow = window;
            window.Closed += (_, _) => reportHistoryWindow = null;
            window.Show();
        }
        catch (Exception error) when (IsHistoryFailure(error))
        {
            System.Windows.MessageBox.Show(this, "暂时无法打开本地报告库，请重试。", "报告历史",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async Task<bool> ShowReportSourceAsync(string id)
    {
        var store = History;
        if (await Task.Run(() => store.GetActivity(id)) is not { } activity) return false;

        var zone = TimeZoneInfo.Local;
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(activity.Start, zone).DateTime);
        ShowTimeline(date, zone, reviewOnly: false, activityId: id);
        return true;
    }

    private static void BringForward(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private async Task<(string? Body, string Status)> GenerateAiReportAsync(ReportPreviewWindow owner, ReportDraft draft,
        string requirements, CancellationToken token)
    {
        if (modelSettingsReadFailed || modelSettings?.Report is not { TestPassed: true, Provider: not ModelProvider.None } profile)
        {
            return (await Task.Run(() => draft.Render(), token),
                "没有可用的报告模型，已生成本地事实汇总。可在「设置 · AI 模型」配置模型后重试。");
        }

        var declined = false;
        try
        {
            await ollama.EnsureRunningAsync(profile, token);
            var key = profile.Provider == ModelProvider.Cloud && profile.CredentialId is { } id
                ? new WindowsCredentialStore().Read(ModelSettingsWindow.CredentialName(id)) : null;
            using var models = new ModelConnectionTest();
            var body = await models.GenerateReportAsync(profile, draft, requirements, key, Authorize, token);
            return (body, "AI 生成完成。可按编号在「活动依据」中核对来源。");
        }
        catch (OperationCanceledException) when (declined && !token.IsCancellationRequested)
        {
            return (null, "已取消外发。可选择「本地事实汇总」。");
        }
        catch (Exception error) when (error is ModelTestException or Win32Exception or ArgumentException or
            InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            var reason = error switch
            {
                ModelTestException { Issue: ModelTestIssue.Timeout } => "模型响应超时",
                ModelTestException { Issue: ModelTestIssue.InvalidKey } => "云端接口拒绝了密钥",
                ModelTestException { Issue: ModelTestIssue.RateLimited } => "模型服务限流",
                ModelTestException { Issue: ModelTestIssue.InvalidResponse } => "模型返回的依据分组无效",
                ModelTestException { Issue: ModelTestIssue.ReportInputTooLarge } => "文字依据超出模型输入上限，可缩小范围",
                _ => "报告模型暂不可用，请检查模型设置"
            };
            return (await Task.Run(() => draft.Render(), token), $"AI 生成失败（{reason}）。已生成本地事实汇总，可重试。");
        }

        void Authorize()
        {
            token.ThrowIfCancellationRequested();
            if (modelSettingsReadFailed || modelSettings?.Report != profile)
                throw new InvalidOperationException("报告模型设置已更改。");

            if (profile.Provider == ModelProvider.Cloud)
            {
                var destination = ModelEndpoint.Chat(profile.Provider, ModelEndpoint.Parse(profile.Provider, profile.Endpoint));
                declined = System.Windows.MessageBox.Show(owner,
                    $"将向以下地址发送本次所选活动的文字主题、日期、标签和补充要求。服务商可能计费。\n\n{destination}",
                    "确认发送报告文字", MessageBoxButton.OKCancel, MessageBoxImage.Information,
                    MessageBoxResult.Cancel) != MessageBoxResult.OK;
                if (declined) throw new OperationCanceledException();
            }
        }
    }
}
