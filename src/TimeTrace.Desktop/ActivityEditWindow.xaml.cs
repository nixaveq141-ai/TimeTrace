using System.Globalization;
using System.Windows;
using TimeTrace.Core;

namespace TimeTrace.Desktop;

public partial class ActivityEditWindow : Window
{
    private const string DisplayFormat = "yyyy-MM-dd HH:mm:ss zzz";
    private readonly TimeZoneInfo zone;
    private readonly DateTimeOffset initialStart;
    private readonly DateTimeOffset initialEnd;
    private readonly Func<ActivityChanges, bool> save;
    private readonly bool allowPoint;

    internal ActivityEditWindow(ActivityRecord? activity, DateOnly date, TimeZoneInfo zone, Func<ActivityChanges, bool> save,
        bool overlaps = false)
    {
        this.zone = zone;
        this.save = save;
        allowPoint = activity is not null && activity.Start == activity.End;
        var range = TimelineStatistics.GetDayRange(date, zone);
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.Now, zone);
        initialEnd = activity?.End ?? (DateOnly.FromDateTime(now.DateTime) == date ? now : range.Start.AddHours(9.5));
        var start = initialEnd.AddMinutes(-30);
        initialStart = activity?.Start ?? (start < range.Start ? range.Start : start);
        if (activity is null && initialStart == initialEnd) initialEnd = initialStart.AddMinutes(30);

        InitializeComponent();
        Title = activity is null ? "补录活动 · TimeTrace" : "编辑活动 · TimeTrace";
        SourceDetails.Text = activity is null ? "来源 · 人工补录" :
            $"来源 · {ActivityTimelineWindow.OriginLabel(activity.Origin)}    当前修订 · {activity.Revision}";
        if (overlaps) SourceDetails.Text += "\n该时段与其他活动重叠，统计按修订优先级分配时长。";
        StartInput.Text = DisplayTime(initialStart);
        EndInput.Text = DisplayTime(initialEnd);
        TimeHelp.Text = $"使用 {zone.DisplayName}。示例 2026-12-08 09:30。夏令时的重复时间需保留偏移量。";
        if (allowPoint) TimeHelp.Text += " 本条为采样点，可保留原时间或填写明确的起止时间。";
        CategoryInput.ItemsSource = ActivityTimelineWindow.CategoryOptions;
        CategoryInput.SelectedValuePath = nameof(ActivityTimelineWindow.FilterOption.Value);
        CategoryInput.SelectedValue = activity?.Category is ActivityCategories.Work or ActivityCategories.Study or ActivityCategories.Life
            ? activity.Category : ActivityCategories.Unclassified;

        var tags = (activity?.Tags ?? []).Concat(BuiltInActivityTags.All).DistinctBy(tag => tag.Id).ToArray();
        TagsInput.ItemsSource = tags;
        if (activity is not null)
        {
            foreach (var tag in tags.Where(tag => activity.Tags.Any(selected => selected.Id == tag.Id)))
                TagsInput.SelectedItems.Add(tag);
        }

        SummaryInput.Text = activity?.Summary ?? "";
        EvidenceDetails.Text = activity?.Evidence is { Length: > 0 } evidence ? $"原始识别依据 · {evidence}" : "";
    }

    private void SaveClicked(object sender, RoutedEventArgs args)
    {
        try
        {
            var start = ReadTime(StartInput.Text, initialStart, "开始时间");
            var end = ReadTime(EndInput.Text, initialEnd, "结束时间");
            var changes = new ActivityChanges(start, end, zone.Id,
                (string?)CategoryInput.SelectedValue ?? ActivityCategories.Unclassified, SummaryInput.Text,
                TagsInput.SelectedItems.Cast<ActivityTag>().ToArray());
            changes.Validate(allowPoint && start == initialStart && end == initialEnd);
            if (!save(changes))
            {
                EditStatus.Text = "记录已更改或删除。请关闭编辑并刷新后重新打开。";
                return;
            }

            DialogResult = true;
        }
        catch (Exception error) when (error is ArgumentException || ActivityTimelineWindow.IsStoreFailure(error))
        {
            EditStatus.Text = error is ArgumentException ? error.Message : "暂时无法保存活动，请重试。";
        }
    }

    private string DisplayTime(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, zone)
        .ToString(DisplayFormat, CultureInfo.InvariantCulture);

    private DateTimeOffset ReadTime(string value, DateTimeOffset original, string label)
    {
        var input = value.Trim();
        if (input == DisplayTime(original)) return original;
        if (DateTimeOffset.TryParseExact(input, [DisplayFormat, "yyyy-MM-dd HH:mm zzz"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var withOffset) && zone.GetUtcOffset(withOffset) == withOffset.Offset)
            return withOffset;

        if (!DateTime.TryParseExact(input, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local) || zone.IsInvalidTime(local))
            throw new ArgumentException($"{label}无效。请按提示填写本地日期和时间。");
        if (zone.IsAmbiguousTime(local))
            throw new ArgumentException($"{label}处于夏令时重复时段，请附上有效的 UTC 偏移量。");

        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
