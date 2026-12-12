using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TimeTrace.Core;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class ReportPreviewView
{
    private static readonly TemplateOption[] BuiltInTemplates = Enum.GetValues<ReportTemplate>()
        .Select(template => new TemplateOption(template, ReportDraft.TemplateLabel(template))).ToArray();
    private readonly ReportTemplateFile? templateFile;
    private IReadOnlyList<CustomReportTemplate> customTemplates = [];
    private Guid? editingTemplate;
    private bool templateReadFailed;

    private void LoadTemplates()
    {
        TemplateBase.ItemsSource = BuiltInTemplates;
        try { customTemplates = templateFile?.Read() ?? []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            templateReadFailed = true;
            TemplateManager.IsExpanded = true;
            TemplateStatus.Text = "无法读取自定义模板。可以继续使用内置模板。";
        }
        TemplateManager.IsEnabled = templateFile is not null && retry is null && !templateReadFailed;
        RefreshTemplatePicker();
    }

    private void RefreshTemplatePicker(Guid? selected = null)
    {
        var options = BuiltInTemplates.Concat(customTemplates.Select(item => new TemplateOption(item.BaseTemplate, item.Name, item))).ToArray();
        TemplatePicker.ItemsSource = options;
        TemplatePicker.SelectedItem = options.FirstOrDefault(item => item.Custom?.Id == selected) ?? options[0];
    }

    private void TemplateChanged(object sender, SelectionChangedEventArgs args)
    {
        if (EditTemplateButton is null || DeleteTemplateButton is null) return;
        EditTemplateButton.IsEnabled = DeleteTemplateButton.IsEnabled =
            TemplatePicker.SelectedItem is TemplateOption { Custom: not null };
    }

    private void NewTemplateClicked(object sender, RoutedEventArgs args) =>
        OpenTemplateEditor(((TemplateOption)TemplatePicker.SelectedItem).Value);

    private void CopyTemplateClicked(object sender, RoutedEventArgs args)
    {
        var item = (TemplateOption)TemplatePicker.SelectedItem;
        var name = $"{item.Label[..Math.Min(item.Label.Length, 57)]} 副本";
        OpenTemplateEditor(item.Value, name, item.Custom?.Instructions ?? "");
    }

    private void EditTemplateClicked(object sender, RoutedEventArgs args)
    {
        if (TemplatePicker.SelectedItem is TemplateOption { Custom: { } item })
            OpenTemplateEditor(item.BaseTemplate, item.Name, item.Instructions, item.Id);
    }

    private void OpenTemplateEditor(ReportTemplate basis, string name = "", string instructions = "", Guid? id = null)
    {
        editingTemplate = id;
        TemplateName.Text = name;
        TemplateBase.SelectedItem = BuiltInTemplates[(int)basis];
        TemplateInstructions.Text = instructions;
        TemplateStatus.Text = "";
        TemplateEditor.Visibility = Visibility.Visible;
        TemplateName.Focus();
        TemplateName.SelectAll();
    }

    private void SaveTemplateClicked(object sender, RoutedEventArgs args)
    {
        var name = TemplateName.Text.Trim();
        if (name.Length is 0 or > 60 || name.Contains('\r') || name.Contains('\n'))
        {
            TemplateStatus.Text = "请输入 1 至 60 个字符的单行模板名称。";
            return;
        }
        if (BuiltInTemplates.Any(item => item.Label.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
            customTemplates.Any(item => item.Id != editingTemplate && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            TemplateStatus.Text = "已有同名模板，请更换名称。";
            return;
        }

        var template = new CustomReportTemplate(editingTemplate ?? Guid.NewGuid(), name,
            ((TemplateOption)TemplateBase.SelectedItem).Value, TemplateInstructions.Text.Trim());
        var updated = editingTemplate is null ? customTemplates.Append(template)
            : customTemplates.Select(item => item.Id == template.Id ? template : item);
        if (!SaveTemplates(updated.ToArray(), template.Id)) return;
        TemplateStatus.Text = "模板已保存并选中。";
        CloseTemplateEditor();
    }

    private void DeleteTemplateClicked(object sender, RoutedEventArgs args)
    {
        if (TemplatePicker.SelectedItem is not TemplateOption { Custom: { } selected } ||
            !NoticeWindow.Confirm(Window.GetWindow(this), "删除模板", $"删除「{selected.Name}」？已生成的报告将保留。",
                "删除模板", destructive: true))
            return;
        if (!SaveTemplates(customTemplates.Where(item => item.Id != selected.Id).ToArray(), null)) return;
        TemplateStatus.Text = "模板已删除。";
        CloseTemplateEditor();
    }

    private bool SaveTemplates(IReadOnlyList<CustomReportTemplate> updated, Guid? selected)
    {
        if (templateFile is null || templateReadFailed || retry is not null || IsGenerating) return false;
        try { templateFile.Save(updated); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TemplateStatus.Text = "暂时无法保存模板，请重试。";
            return false;
        }
        customTemplates = updated;
        RefreshTemplatePicker(selected);
        return true;
    }

    private void CancelTemplateClicked(object sender, RoutedEventArgs args) => CloseTemplateEditor();

    private void CloseTemplateEditor()
    {
        TemplateEditor.Visibility = Visibility.Collapsed;
        editingTemplate = null;
    }
}
