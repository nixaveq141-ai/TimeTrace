using System.Windows;
using TimeTrace.Core;

namespace TimeTrace.Desktop;

public partial class ReportPreviewWindow
{
    internal delegate Task<(string? Body, string Status)> ReportGenerator(ReportPreviewWindow owner, ReportDraft draft,
        string requirements, CancellationToken token);

    private readonly ReportGenerator generateReport;
    private ReportPreview? currentPreview;
    private CancellationTokenSource? generation;

    private async void GenerateAiClicked(object sender, RoutedEventArgs args) => await GenerateAsync(useAi: true);

    private async void GenerateLocalClicked(object sender, RoutedEventArgs args) => await GenerateAsync(useAi: false);

    private async Task GenerateAsync(bool useAi)
    {
        if (generation is not null || currentPreview is not { Evidence.Count: > 0 } preview) return;

        using var request = new CancellationTokenSource();
        generation = request;
        PeriodFields.IsEnabled = CustomFields.IsEnabled = FilterFields.IsEnabled =
            GenerationFields.IsEnabled = Requirements.IsEnabled = false;
        ClearDraft();
        GenerationStatus.Text = "正在生成报告…";
        try
        {
            var template = ((TemplateOption)TemplatePicker.SelectedItem).Value;
            var requirements = Requirements.Text.Trim();
            var draft = await Task.Run(() => new ReportDraft(preview, template, zone), request.Token);
            request.Token.ThrowIfCancellationRequested();

            var (body, status) = useAi
                ? await generateReport(this, draft, requirements, request.Token)
                : (await Task.Run(() => draft.Render(), request.Token), "已生成本地事实汇总。");
            request.Token.ThrowIfCancellationRequested();
            GenerationStatus.Text = status;
            if (body is null) return;

            ReportText.Text = body;
            ResultTab.IsEnabled = true;
            ReportTabs.SelectedItem = ResultTab;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            generation = null;
            if (!request.IsCancellationRequested)
                PeriodFields.IsEnabled = CustomFields.IsEnabled = FilterFields.IsEnabled =
                    GenerationFields.IsEnabled = Requirements.IsEnabled = true;
        }
    }

    private void ClearDraft()
    {
        ReportTabs.SelectedItem = EvidenceTab;
        ResultTab.IsEnabled = false;
        ReportText.Clear();
        GenerationStatus.Text = "";
    }

    private sealed record TemplateOption(ReportTemplate Value, string Label);
}
