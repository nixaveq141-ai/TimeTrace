namespace TimeTrace.Core;

public sealed record ActivityTimelineFilter(string? Category = null, string? TagId = null, string? Origin = null,
    bool NeedsReview = false, string? Keyword = null)
{
    public bool IsActive => Category is not null || TagId is not null || Origin is not null ||
        NeedsReview || !string.IsNullOrWhiteSpace(Keyword);

    public bool Matches(ActivityRecord activity) =>
        (Category is null || activity.Category == Category) &&
        (TagId is null || activity.Tags.Any(tag => tag.Id == TagId)) &&
        (Origin is null || activity.Origin == Origin) &&
        (!NeedsReview || activity.Status == ActivityStatuses.NeedsReview) &&
        (string.IsNullOrWhiteSpace(Keyword) || activity.Summary.Contains(Keyword.Trim(), StringComparison.CurrentCultureIgnoreCase));
}

public sealed record ActivityTimelineEntry(DateTimeOffset Start, DateTimeOffset End, string Category,
    string Status, string? Summary, string? Application, IReadOnlyList<ActivityTag> Tags,
    IReadOnlyList<ActivityRecord> Records, bool IsCounted);

public static class ActivityTimeline
{
    public static IReadOnlyList<ActivityTimelineEntry> Build(ActivityDay snapshot, TimeZoneInfo zone, ActivityTimelineFilter filter)
    {
        var (start, end) = TimelineStatistics.GetDayRange(snapshot.Day.Date, zone);
        var records = snapshot.Activities.Where(filter.Matches).ToDictionary(record => record.Id, StringComparer.Ordinal);
        var presented = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<ActivityTimelineEntry>();
        var slices = filter.IsActive ? snapshot.IndividualSlices : snapshot.Day.Slices;
        var showObservation = filter.Origin is null or ActivityOrigins.Foreground &&
            filter.Category is null && filter.TagId is null && !filter.NeedsReview && string.IsNullOrWhiteSpace(filter.Keyword);
        foreach (var slice in slices)
        {
            if (slice.ActivityIds.Count == 0)
            {
                if (slice.Status != ActivityStatuses.Unobserved && showObservation)
                    entries.Add(FromSlice(slice, []));
                continue;
            }

            var matches = slice.ActivityIds.Where(records.ContainsKey).Select(id => records[id]).ToArray();
            if (matches.Length == 0) continue;
            presented.UnionWith(matches.Select(record => record.Id));
            entries.Add(FromSlice(slice, matches));
        }

        foreach (var record in records.Values)
        {
            if (presented.Contains(record.Id) || record.Start >= end ||
                (record.Start == record.End ? record.Start < start : record.End <= start)) continue;
            entries.Add(new ActivityTimelineEntry(record.Start < start ? start : record.Start, record.End > end ? end : record.End,
                record.Category, record.Status, record.Summary, null, record.Tags, [record], false));
        }

        return entries.OrderByDescending(entry => entry.Start).ThenByDescending(entry => entry.End).ToArray();
    }

    private static ActivityTimelineEntry FromSlice(TimelineSlice slice, IReadOnlyList<ActivityRecord> matches) =>
        new(slice.Start, slice.End, matches.Count == 1 ? matches[0].Category : slice.Category,
            slice.Status, slice.Summary, slice.Application, slice.Tags,
            matches, slice.Status == ActivityStatuses.Completed);
}
