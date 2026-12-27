using System.Text.Json;
using System.Windows;
using TimeTrace.Core;
using FilterOption = TimeTrace.Desktop.ActivityTimelineView.FilterOption;

namespace TimeTrace.Desktop;

internal sealed record ReportRetry(ReportRecord Report, ReportSelection Selection, ReportTemplate Template);

public partial class ReportPreviewView
{
    internal delegate Task<(string? Body, string Status)> ReportGenerator(ReportDraft draft,
        string requirements, CancellationToken token);

    private readonly ReportGenerator generateReport;
    private readonly ReportRetry? retry;
    private ReportPreview? currentPreview;
    private CancellationTokenSource? generation;
    private ReportRecord? unfinished;
    private bool retryCompleted;

    internal bool IsGenerating => generation is not null;
    internal Task GenerationTask { get; private set; } = Task.CompletedTask;
    internal string? ActiveReportId { get; private set; }
    internal event Action? ReportHistoryChanged;
    internal event Action? NewReportRequested;

    private void NewReportClicked(object sender, RoutedEventArgs args) => NewReportRequested?.Invoke();
    private async void GenerateAiClicked(object sender, RoutedEventArgs args) => await StartGenerationAsync(useAi: true);

    private async void GenerateLocalClicked(object sender, RoutedEventArgs args) => await StartGenerationAsync(useAi: false);
    private void CancelGenerationClicked(object sender, RoutedEventArgs args) => generation?.Cancel();

    private Task StartGenerationAsync(bool useAi) => GenerationTask.IsCompleted
        ? GenerationTask = GenerateAsync(useAi) : GenerationTask;

    private async Task GenerateAsync(bool useAi)
    {
        if (generation is not null || retryCompleted || currentPreview is not { Evidence.Count: > 0 } preview) return;

        using var request = new CancellationTokenSource();
        generation = request;
        SetGenerating(true);
        ClearDraft();
        GenerationStatus.Text = "正在生成报告…";

        var template = (TemplateOption)TemplatePicker.SelectedItem;
        var action = (FilterOption)Action.SelectedItem;
        var selection = retry?.Selection ?? new ReportSelection(((PeriodOption)Period.SelectedItem).Value,
            Selected(Category.SelectedItem), action.Value, action.Value is null ? null : action.Label, IncludePending.IsChecked == true)
        {
            CustomTemplate = template.Custom
        };
        var localStart = TimeZoneInfo.ConvertTime(preview.Range.Start, zone);
        var report = new ReportRecord(Guid.NewGuid().ToString("N"), preview.Range.Start, preview.Range.End,
            retry?.Report.TimeZone ?? zone.Id, JsonSerializer.Serialize(selection),
            template.Custom is { } custom ? CustomTemplateVersion(custom) : TemplateVersion(template.Value), "", ReportStatuses.Generating)
        {
            Title = $"{template.Label} · {localStart:yyyy-MM-dd}"
        };
        if (unfinished is { } prior && prior.Start == report.Start && prior.End == report.End &&
            prior.FilterJson == report.FilterJson && prior.TemplateVersion == report.TemplateVersion)
            report = report with { Id = prior.Id, AttemptId = prior.AttemptId };

        var attempt = Guid.NewGuid().ToString("N");
        var requirements = Requirements.Text.Trim();
        if (!string.IsNullOrWhiteSpace(template.Custom?.Instructions))
            requirements = requirements.Length == 0 ? template.Custom.Instructions
                : $"模板要求：{template.Custom.Instructions}\n本次补充要求：{requirements}";
        string? body = null;
        var began = false;
        try
        {
            ActiveReportId = report.Id;
            began = await Task.Run(() => history.TryBeginReport(report, attempt, DateTimeOffset.UtcNow, preview.Evidence,
                report.AttemptId), request.Token);
            if (!began)
            {
                if (!request.IsCancellationRequested)
                {
                    unfinished = null;
                    currentPreview = null;
                    GenerationStatus.Text = "报告任务或活动依据已变化，请更新预览后重新生成。";
                }
                return;
            }

            unfinished = report with { AttemptId = attempt };
            ReportHistoryChanged?.Invoke();
            request.Token.ThrowIfCancellationRequested();
            var draft = await Task.Run(() => new ReportDraft(preview, template.Value, zone, template.Custom?.Name), request.Token);
            var result = useAi
                ? await generateReport(draft, requirements, request.Token)
                : (await Task.Run(() => draft.Render(), request.Token), "已生成本地事实汇总。");
            request.Token.ThrowIfCancellationRequested();

            body = result.Item1;
            var saved = await Task.Run(() => history.TryFinishReport(report.Id, attempt, body, DateTimeOffset.UtcNow), request.Token);
            if (!saved)
            {
                if (!request.IsCancellationRequested) GenerationStatus.Text = "本次任务已更新，请在报告历史查看最新状态。";
                return;
            }

            if (body is not null)
            {
                unfinished = null;
                retryCompleted = retry is not null;
            }

            if (!request.IsCancellationRequested)
            {
                GenerationStatus.Text = result.Item2;
                if (body is not null)
                {
                    GenerationStatus.Text += " 已保存到报告历史。";
                    DisplayBody(body);
                }
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (began)
            {
                try { await Task.Run(() => history.TryFinishReport(report.Id, attempt, null, DateTimeOffset.UtcNow)); }
                catch (Exception error) when (ActivityTimelineView.IsStoreFailure(error)) { }
            }
            GenerationStatus.Text = "已取消生成。";
        }
        catch (Exception error) when (ActivityTimelineView.IsStoreFailure(error))
        {
            if (!request.IsCancellationRequested)
            {
                GenerationStatus.Text = body is null ? "报告任务保存失败，请重试。" : "成稿暂未保存。可重试生成并保存到同一任务。";
                if (body is not null) DisplayBody(body);
            }
        }
        finally
        {
            ActiveReportId = null;
            generation = null;
            ReportHistoryChanged?.Invoke();
            SetGenerating(false);
        }
    }

    private void DisplayBody(string body)
    {
        ReportText.Text = body;
        ResultTab.IsEnabled = true;
        ReportTabs.SelectedItem = ResultTab;
    }

    private void SetGenerating(bool active)
    {
        PeriodFields.IsEnabled = CustomFields.IsEnabled = Category.IsEnabled = Action.IsEnabled =
            IncludePending.IsEnabled = TemplatePicker.IsEnabled = !active && retry is null;
        PreviewButton.IsEnabled = !active;
        Requirements.IsReadOnly = active || retryCompleted;
        TemplateManager.IsEnabled = !active && retry is null && templateFile is not null;
        CancelGeneration.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        NewReport.IsEnabled = !active;
        AiButton.IsEnabled = LocalButton.IsEnabled = !active && !retryCompleted && currentPreview?.Evidence.Count > 0;
    }

    private void ConfigureRetry(ReportRetry item)
    {
        var start = TimeZoneInfo.ConvertTime(item.Report.Start, zone);
        var end = TimeZoneInfo.ConvertTime(item.Report.End, zone);
        Period.SelectedIndex = (int)ReportPeriod.Custom;
        ReferenceDateFields.Visibility = Visibility.Collapsed;
        CustomFields.Visibility = Visibility.Visible;
        StartDate.SelectedDate = start.Date;
        EndDate.SelectedDate = end.Date;
        StartClock.Text = start.ToString("HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture);
        EndClock.Text = end.ToString("HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture);
        Category.SelectedItem = new[] { All }.Concat(Categories).FirstOrDefault(option => option.Value == item.Selection.Category) ?? All;
        if (item.Selection.ActionId is { } action)
        {
            var option = new FilterOption(action, item.Selection.ActionLabel ?? action);
            Action.ItemsSource = new[] { All, option };
            Action.SelectedItem = option;
        }
        IncludePending.IsChecked = item.Selection.IncludePending;
        if (item.Selection.CustomTemplate is { } custom)
        {
            var snapshot = new TemplateOption(item.Template, custom.Name, custom);
            TemplatePicker.ItemsSource = new[] { snapshot };
            TemplatePicker.SelectedItem = snapshot;
        }
        else TemplatePicker.SelectedIndex = (int)item.Template;
        Heading.Text = "重新预览并生成新报告";
        NewReport.Visibility = Visibility.Visible;
        SetGenerating(false);
    }

    private void ClearDraft()
    {
        ReportTabs.SelectedItem = EvidenceTab;
        ResultTab.IsEnabled = false;
        ReportText.Clear();
        GenerationStatus.Text = "";
    }

    internal static string TemplateVersion(ReportTemplate template) => $"{template}/1";

    internal static string CustomTemplateVersion(CustomReportTemplate template) => $"custom/{template.Id:N}/{template.Name}";

    private sealed record TemplateOption(ReportTemplate Value, string Label, CustomReportTemplate? Custom = null)
    {
        public string Description => Custom is { } custom
            ? $"{ReportDraft.TemplateLabel(custom.BaseTemplate)}结构{(string.IsNullOrWhiteSpace(custom.Instructions) ? "" : " · 含固定 AI 要求")}"
            : Value switch
            {
                ReportTemplate.Work => "整理观察到的工作事项和活动依据",
                ReportTemplate.Study => "整理学习内容和课程练习",
                _ => "按归属和动作汇总估算时长"
            };
    }
}
