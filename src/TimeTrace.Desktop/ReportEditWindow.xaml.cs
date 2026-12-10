using System.Windows;
using TimeTrace.Core;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class ReportEditWindow : Window
{
    private readonly SqliteHistory history;
    private readonly ReportRecord report;
    private bool saving;
    private bool closed;

    internal ReportEditWindow(SqliteHistory history, ReportRecord report, string displayTitle)
    {
        this.history = history;
        this.report = report;
        InitializeComponent();
        TitleInput.Text = displayTitle;
        BodyInput.Text = report.Body;
        Loaded += (_, _) => TitleInput.Focus();
        Closing += (_, args) => args.Cancel = saving;
        Closed += (_, _) => closed = true;
    }

    private async void SaveClicked(object sender, RoutedEventArgs args)
    {
        if (saving) return;

        var title = TitleInput.Text.Trim();
        var body = BodyInput.Text;
        if (string.IsNullOrWhiteSpace(title) || title.Length > 120 || title.Contains('\r') || title.Contains('\n'))
        {
            SaveStatus.Text = "请输入 1 至 120 个字符的单行标题。";
            TitleInput.Focus();
            return;
        }

        saving = true;
        SaveButton.IsEnabled = CancelButton.IsEnabled = false;
        TitleInput.IsReadOnly = BodyInput.IsReadOnly = true;
        SaveStatus.Text = "正在保存…";
        bool saved;
        try
        {
            saved = await Task.Run(() => history.TryEditReport(report, title, body));
            if (!saved) SaveStatus.Text = "报告已被更改或删除。当前输入仍可复制。";
        }
        catch (Exception error) when (ActivityTimelineWindow.IsStoreFailure(error))
        {
            SaveStatus.Text = "暂时无法保存报告，请重试。";
            saved = false;
        }
        finally
        {
            saving = false;
            SaveButton.IsEnabled = CancelButton.IsEnabled = true;
            TitleInput.IsReadOnly = BodyInput.IsReadOnly = false;
        }
        if (saved && !closed) DialogResult = true;
    }
}
