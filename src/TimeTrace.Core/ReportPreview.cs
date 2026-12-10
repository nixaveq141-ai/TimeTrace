namespace TimeTrace.Core;

public enum ReportPeriod { Day, Week, Month, Custom }

public sealed record ReportRange
{
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }

    public ReportRange(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start) throw new ArgumentException("结束时间必须晚于开始时间。");
        Start = start;
        End = end;
    }

    public static ReportRange ForDate(ReportPeriod period, DateOnly date, TimeZoneInfo zone)
    {
        var mondayOffset = ((int)date.DayOfWeek + 6) % 7;
        var (first, last) = period switch
        {
            ReportPeriod.Day => (date, date),
            ReportPeriod.Week => (date.AddDays(-mondayOffset), date.AddDays(6 - mondayOffset)),
            ReportPeriod.Month => (new DateOnly(date.Year, date.Month, 1),
                new DateOnly(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month))),
            _ => throw new ArgumentException("请填写自定义起止时间。", nameof(period))
        };
        return new(TimelineStatistics.GetDayRange(first, zone).Start, TimelineStatistics.GetDayRange(last, zone).End);
    }

    public static ReportRange FromLocal(DateTime start, DateTime end, TimeZoneInfo zone,
        TimeSpan? startOffset = null, TimeSpan? endOffset = null) =>
        new(ToInstant(start, zone, startOffset), ToInstant(end, zone, endOffset));

    private static DateTimeOffset ToInstant(DateTime value, TimeZoneInfo zone, TimeSpan? offset)
    {
        var local = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) throw new ArgumentException("所选本地时间因夏令时跳转而不存在，请调整时间。");
        if (offset is { } supplied)
        {
            var instant = new DateTimeOffset(local, supplied);
            if (zone.GetUtcOffset(instant) != supplied) throw new ArgumentException("输入的 UTC 偏移量与本地时区不符。");
            return instant;
        }
        if (zone.IsAmbiguousTime(local)) throw new ArgumentException("所选本地时间重复出现，请在时间后附上 UTC 偏移量，例如 01:30 -04:00。");
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}

public sealed record ReportEvidence(ActivityRecord Activity, DateTimeOffset FirstInRange, TimeSpan EstimatedDuration);

public sealed record ReportPreview(ReportRange Range, IReadOnlyList<ReportEvidence> Evidence, int PendingCount,
    IReadOnlyDictionary<string, TimeSpan> ByCategory, IReadOnlyList<ActivityTag> ActionTags)
{
    public IReadOnlyDictionary<string, TimeSpan> ByStatus { get; private init; } = new Dictionary<string, TimeSpan>();

    public int IncludedPendingCount => Evidence.Count(item => item.Activity.Status == ActivityStatuses.NeedsReview);

    public static ReportPreview Create(ReportRange range, IEnumerable<ActivityRecord> activities,
        IEnumerable<TimelineSlice> individualSlices, string? category, string? tagId, bool includePending)
    {
        var slices = individualSlices.ToArray();
        var coverage = slices.Where(slice => slice.Status is ActivityStatuses.Completed or ActivityStatuses.NeedsReview)
            .SelectMany(slice => slice.ActivityIds.Select(id => (id, slice)))
            .GroupBy(item => item.id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (
                First: group.Min(item => item.slice.Start),
                Duration: TimeSpan.FromTicks(group.Where(item => item.slice.Status == ActivityStatuses.Completed)
                    .Sum(item => (item.slice.End - item.slice.Start).Ticks))), StringComparer.Ordinal);

        var evidence = new List<ReportEvidence>();
        var actionTags = new Dictionary<string, ActivityTag>(StringComparer.Ordinal);
        var pendingCount = 0;
        foreach (var activity in activities)
        {
            if (activity.Status is not (ActivityStatuses.Completed or ActivityStatuses.NeedsReview)) continue;

            var hasCoverage = coverage.TryGetValue(activity.Id, out var observed);
            var rawInRange = activity.Start < range.End &&
                (activity.Start == activity.End ? activity.Start >= range.Start : activity.End > range.Start);
            if (!hasCoverage && !rawInRange) continue;
            foreach (var tag in activity.Tags) actionTags.TryAdd(tag.Id, tag);
            if (tagId is not null && !activity.Tags.Any(tag => tag.Id == tagId)) continue;

            if (activity.Status == ActivityStatuses.NeedsReview)
            {
                if (category is not null && activity.Category != category &&
                    activity.Category != ActivityCategories.Unclassified) continue;
                pendingCount++;
                if (!includePending) continue;
            }
            else if (category is not null && activity.Category != category) continue;

            var first = hasCoverage ? observed.First : activity.Start < range.Start ? range.Start : activity.Start;
            evidence.Add(new ReportEvidence(activity, first, observed.Duration));
        }

        var totals = evidence.Where(row => row.EstimatedDuration > TimeSpan.Zero)
            .GroupBy(row => row.Activity.Category, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => TimeSpan.FromTicks(group.Sum(row => row.EstimatedDuration.Ticks)),
                StringComparer.Ordinal);
        return new(range, evidence.OrderBy(row => row.FirstInRange).ThenBy(row => row.Activity.Id, StringComparer.Ordinal).ToArray(),
            pendingCount, totals, actionTags.Values.OrderBy(tag => tag.Name, StringComparer.CurrentCulture).ToArray())
        {
            ByStatus = new TimelineDay(default, slices).ByStatus
        };
    }
}
