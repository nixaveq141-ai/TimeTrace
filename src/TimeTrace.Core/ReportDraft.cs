using System.Globalization;
using System.Text;

namespace TimeTrace.Core;

public enum ReportTemplate { Work, Study, TimeDistribution }

public sealed record CustomReportTemplate(Guid Id, string Name, ReportTemplate BaseTemplate, string Instructions);

public sealed record ReportTopic(int Number, string Section, string Category, IReadOnlyList<DateOnly> Days, string Summary,
    IReadOnlyList<string> Actions, IReadOnlyList<int> Sources, bool HasUserRecord);

public sealed class ReportDraft(ReportPreview preview, ReportTemplate template, TimeZoneInfo zone, string? customTitle = null)
{
    public ReportTemplate Template { get; } = template;
    public string Title { get; } = customTitle ?? TemplateLabel(template);

    public static string TemplateLabel(ReportTemplate template) => template switch
    {
        ReportTemplate.Work => "工作汇报",
        ReportTemplate.Study => "学习复盘",
        _ => "时间分布"
    };

    public IReadOnlyList<ReportTopic> Topics { get; } = preview.Evidence
        .Select((row, index) => (row, Source: index + 1))
        .GroupBy(item => (
            Section: SectionFor(template, item.row.Activity),
            item.row.Activity.Category,
            Summary: OneLine(item.row.Activity.Summary)))
        .Select((group, index) => new ReportTopic(index + 1, group.Key.Section, group.Key.Category,
            group.Select(item => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.row.FirstInRange, zone).DateTime))
                .Distinct().Order().ToArray(),
            group.Key.Summary, group.SelectMany(item => item.row.Activity.Tags).Select(tag => OneLine(tag.Name))
                .Distinct(StringComparer.Ordinal).ToArray(),
            group.Select(item => item.Source).ToArray(),
            group.Any(item => item.row.Activity.Origin == ActivityOrigins.Manual || item.row.Activity.IsUserRevised))).ToArray();

    public string Render(IReadOnlyList<IReadOnlyList<ReportTopic>>? organized = null)
    {
        var output = new StringBuilder()
            .AppendLine(Title)
            .AppendLine($"{Clock(preview.Range.Start)} 至 {Clock(preview.Range.End)}（结束时间不含）")
            .AppendLine($"活动依据 {preview.Evidence.Count} 条，纳入待确认 {preview.IncludedPendingCount}/{preview.PendingCount} 条。");
        if (Topics.Count == 0) return output.AppendLine("此范围没有符合筛选条件的活动。").ToString();

        var covered = preview.ByCategory.Values.Aggregate(TimeSpan.Zero, (total, duration) => total + duration);
        output.AppendLine().AppendLine("估算时长")
            .AppendLine($"纳入活动 {Duration(covered)}。");
        foreach (var (category, duration) in preview.ByCategory)
            output.AppendLine($"{CategoryLabel(category)}  {Duration(duration)}");

        if (Template == ReportTemplate.TimeDistribution)
        {
            var totals = preview.ByStatus;
            var unobserved = totals.GetValueOrDefault(ActivityStatuses.Unobserved);
            var unknown = totals.GetValueOrDefault(ActivityStatuses.Unknown) +
                totals.GetValueOrDefault(ActivityStatuses.NeedsReview) +
                totals.GetValueOrDefault(ActivityStatuses.CaptureFailed) +
                totals.GetValueOrDefault(ActivityStatuses.AnalysisFailed);
            output.AppendLine($"所选时段内归属未知／待确认 {Duration(unknown)}，未观察 {Duration(unobserved)}。");
            var actionTimes = preview.Evidence.Where(row => row.EstimatedDuration > TimeSpan.Zero)
                .SelectMany(row => row.Activity.Tags.DistinctBy(tag => tag.Id)
                    .Select(tag => (tag, row.EstimatedDuration)))
                .GroupBy(item => item.tag.Id).ToArray();
            if (actionTimes.Length > 0)
            {
                output.AppendLine("按动作估算（同一时段可关联多个动作）");
                foreach (var action in actionTimes)
                    output.AppendLine($"{OneLine(action.First().tag.Name)}  {Duration(TimeSpan.FromTicks(action.Sum(item => item.EstimatedDuration.Ticks)))}");
            }
        }

        var groups = organized ?? SeparateTopics(Topics).ToArray();
        foreach (var section in groups.GroupBy(group => group[0].Section)
                     .OrderBy(group => group.Key == "待确认记录"))
        {
            output.AppendLine().AppendLine(section.Key);
            foreach (var group in section)
            {
                var activities = string.Join("；", group.Select(topic => topic.HasUserRecord ? $"〔含人工记录〕{topic.Summary}" : topic.Summary));
                var actions = string.Join("、", group.SelectMany(topic => topic.Actions).Distinct(StringComparer.Ordinal));
                var sources = string.Join("、", group.SelectMany(topic => topic.Sources).Order());
                var actionText = actions.Length == 0 ? "" : $"（{actions}）";
                var dates = Template == ReportTemplate.TimeDistribution
                    ? string.Join("、", group.SelectMany(topic => topic.Days).Distinct().Order()
                        .Select(day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))) + " · "
                    : "";
                output.AppendLine($"• {dates}{activities}{actionText}  [依据 {sources}]");
            }
        }
        return output.ToString();
    }

    public static IEnumerable<IReadOnlyList<ReportTopic>> SeparateTopics(IEnumerable<ReportTopic> topics) =>
        topics.Select(topic => (IReadOnlyList<ReportTopic>)[topic]);

    private string Clock(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, zone).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private static string Duration(TimeSpan duration) =>
        $"{(long)duration.TotalHours} 小时 {duration.Minutes} 分 {duration.Seconds} 秒";

    private static string OneLine(string value) => string.Join(" ",
        value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string SectionFor(ReportTemplate template, ActivityRecord activity)
    {
        if (activity.Status == ActivityStatuses.NeedsReview) return "待确认记录";
        return template switch
        {
            ReportTemplate.Work when activity.Category == ActivityCategories.Work => "观察到的工作事项",
            ReportTemplate.Study when activity.Category == ActivityCategories.Study =>
                activity.Tags.Any(tag => tag.Id == "practice") ? "观察到的练习" : "课程与学习主题",
            ReportTemplate.TimeDistribution => CategoryLabel(activity.Category) + "活动片段",
            _ => "其余纳入的活动"
        };
    }

    private static string CategoryLabel(string category) => category switch
    {
        ActivityCategories.Work => "工作",
        ActivityCategories.Study => "学习",
        ActivityCategories.Life => "娱乐／生活",
        ActivityCategories.Other => "其他",
        _ => "未归类"
    };
}
