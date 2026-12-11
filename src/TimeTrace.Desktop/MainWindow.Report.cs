using System.ComponentModel;
using System.IO;
using System.Windows;
using TimeTrace.Core;
using TimeTrace.Models;
using TimeTrace.Windows.Security;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private ReportPreviewView? reportPreviewView;
    private ReportHistoryView? reportHistoryView;

    private void OpenReportPreview(object sender, RoutedEventArgs args) => ShowReportPreview();

    private void ReportPreviewHostResized(object sender, SizeChangedEventArgs args) =>
        ReportPreviewPage.MinHeight = args.NewSize.Width < 640 ? 900 : 690;

    private bool ShowReportPreview(ReportRetry? retry = null, bool startNew = false)
    {
        if (reportPreviewView is { } existing)
        {
            if (existing.IsGenerating || (retry is null && !startNew))
            {
                ReportPreviewButton.IsChecked = true;
                return retry is null;
            }
        }

        try
        {
            RefreshDesktopStatus();
            var zone = retry is null ? TimeZoneInfo.Local : ReportHistoryView.StoredZone(retry.Report.TimeZone);
            var view = new ReportPreviewView(History, zone, GenerateAiReportAsync, retry);
            reportPreviewView?.CloseView();
            reportPreviewView = view;
            view.ReportHistoryChanged += () => reportHistoryView?.Refresh();
            view.NewReportRequested += () => ShowReportPreview(startNew: true);
            ReportPreviewPage.Content = view;
            ReportPreviewButton.IsChecked = true;
            return true;
        }
        catch (Exception error) when (IsHistoryFailure(error))
        {
            if (reportPreviewView is null && ReportPreviewButton.IsChecked == true) OverviewNavigation.IsChecked = true;
            NoticeWindow.Inform(this, "生成报告", "暂时无法打开本地活动库，请重试。");
            return false;
        }
    }

    private void OpenReportHistory(object sender, RoutedEventArgs args)
    {
        try
        {
            reportHistoryView ??= new ReportHistoryView(History, () => reportPreviewView?.ActiveReportId,
                item => ShowReportPreview(item), ShowReportSourceAsync);
            ReportHistoryPage.Content = reportHistoryView;
            reportHistoryView.Refresh();
        }
        catch (Exception error) when (IsHistoryFailure(error))
        {
            OverviewNavigation.IsChecked = true;
            NoticeWindow.Inform(this, "报告历史", "暂时无法打开本地报告库，请重试。");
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

    private async Task<(string? Body, string Status)> GenerateAiReportAsync(ReportDraft draft,
        string requirements, CancellationToken token)
    {
        if (modelSettingsReadFailed || modelSettings?.Report is not { TestPassed: true, Provider: not ModelProvider.None } profile)
        {
            return (await Task.Run(() => draft.Render(), token),
                "没有可用的报告模型，已生成本地事实汇总。可在「设置 → 配置 AI 模型」配置模型后重试。");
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
                declined = !NoticeWindow.Confirm(this, "确认发送报告文字",
                    $"将向以下地址发送本次所选活动的文字主题、日期、标签和补充要求。服务商可能计费。\n\n{destination}",
                    "发送并生成");
                if (declined) throw new OperationCanceledException();
            }
        }
    }
}
