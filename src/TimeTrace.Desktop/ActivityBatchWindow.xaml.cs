using System.Windows;
using TimeTrace.Core;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class ActivityBatchWindow : Window
{
    private enum BatchOperation { Category, AddTag, RemoveTag, Confirm, Replace }
    private readonly SqliteHistory history;
    private readonly IReadOnlyList<ActivityRecord> records;
    private bool saving;

    internal int UpdatedCount { get; private set; }
    internal bool HasConflict { get; private set; }

    internal ActivityBatchWindow(SqliteHistory history, IReadOnlyList<ActivityRecord> records)
    {
        this.history = history;
        this.records = records;
        InitializeComponent();
        SelectionSummary.Text = $"将处理选中行中的 {records.Count} 条原始活动。";
        Category.ItemsSource = ActivityTimelineView.CategoryOptions;
        ActionTag.ItemsSource = BuiltInActivityTags.All.Concat(records.SelectMany(record => record.Tags)).DistinctBy(tag => tag.Id).ToArray();
        Operation.SelectedIndex = 0;
        Loaded += (_, _) => Operation.Focus();
        Closing += (_, args) => args.Cancel = saving;
    }

    private void OperationChanged(object sender, RoutedEventArgs args)
    {
        if (CategoryFields is null || ReplaceFields is null) return;
        var operation = (BatchOperation)Operation.SelectedIndex;
        CategoryFields.Visibility = operation == BatchOperation.Category ? Visibility.Visible : Visibility.Collapsed;
        TagFields.Visibility = operation is BatchOperation.AddTag or BatchOperation.RemoveTag ? Visibility.Visible : Visibility.Collapsed;
        ConfirmHint.Visibility = operation == BatchOperation.Confirm ? Visibility.Visible : Visibility.Collapsed;
        ReplaceFields.Visibility = operation == BatchOperation.Replace ? Visibility.Visible : Visibility.Collapsed;
        if (!HasConflict) Status.Text = "";
    }

    private async void ApplyClicked(object sender, RoutedEventArgs args)
    {
        if (saving || HasConflict) return;
        ActivityRevision[] revisions;
        try
        {
            revisions = BuildRevisions();
            if (revisions.Length == 0)
            {
                Status.Text = "选中的活动没有需要应用的修改。";
                return;
            }
        }
        catch (ArgumentException error)
        {
            Status.Text = error.Message;
            return;
        }

        saving = true;
        ApplyButton.IsEnabled = CancelButton.IsEnabled = false;
        Status.Text = "正在保存…";
        var saved = false;
        try
        {
            saved = await Task.Run(() => history.TryReviseActivities(revisions));
            if (!saved)
            {
                HasConflict = true;
                Status.Text = "有活动已更改或删除，本批修改未保存。关闭后重新选择活动。";
            }
        }
        catch (Exception error) when (ActivityTimelineView.IsStoreFailure(error))
        {
            Status.Text = "暂时无法保存批量修改，请重试。";
        }
        finally
        {
            saving = false;
            ApplyButton.IsEnabled = !HasConflict;
            CancelButton.IsEnabled = true;
        }
        if (!saved) return;
        UpdatedCount = revisions.Length;
        DialogResult = true;
    }

    private ActivityRevision[] BuildRevisions()
    {
        var operation = (BatchOperation)Operation.SelectedIndex;
        var category = (Category.SelectedItem as ActivityTimelineView.FilterOption)?.Value;
        var tag = ActionTag.SelectedItem as ActivityTag;
        var find = FindText.Text;
        if (operation == BatchOperation.Category && category is null) throw new ArgumentException("请选择目标归属。");
        if (operation is BatchOperation.AddTag or BatchOperation.RemoveTag && tag is null)
            throw new ArgumentException("请选择动作标签。");
        if (operation == BatchOperation.Replace && find.Length == 0) throw new ArgumentException("请输入要查找的文字。");
        if (operation == BatchOperation.Confirm && records.Any(record => record.Status == ActivityStatuses.NeedsReview &&
                !ActivityCategories.IsClassified(record.Category)))
            throw new ArgumentException("选中项包含未归类的待确认活动，请先修改归属。");

        var revisions = new List<ActivityRevision>();
        foreach (var record in records)
        {
            var targetCategory = operation == BatchOperation.Category ? category! : record.Category;
            var summary = operation == BatchOperation.Replace && record.Summary.Contains(find, StringComparison.Ordinal)
                ? record.Summary.Replace(find, Replacement.Text, StringComparison.Ordinal).Trim() : record.Summary;
            var tags = operation switch
            {
                BatchOperation.AddTag when !record.Tags.Any(item => item.Id == tag!.Id) => record.Tags.Append(tag!).ToArray(),
                BatchOperation.RemoveTag => record.Tags.Where(item => item.Id != tag!.Id).ToArray(),
                _ => record.Tags
            };
            var changes = new ActivityChanges(record.Start, record.End, record.TimeZone, targetCategory, summary, tags);
            var status = targetCategory != record.Category || operation == BatchOperation.Confirm && record.Status == ActivityStatuses.NeedsReview
                ? changes.Status : record.Status;
            if (targetCategory == record.Category && summary == record.Summary && status == record.Status && tags.SequenceEqual(record.Tags))
                continue;
            changes.Validate(allowPoint: true);
            revisions.Add(new ActivityRevision(record.Id, record.Revision, changes, status));
        }
        return revisions.ToArray();
    }
}
