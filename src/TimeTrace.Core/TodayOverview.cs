namespace TimeTrace.Core;

public sealed record TodayOverview(TimelineDay Timeline, int ActivityCount, int NeedsReviewCount)
{
    public static TodayOverview Create(ActivityDay day, DateTimeOffset start, DateTimeOffset end)
    {
        var covered = day.Day.Slices.SelectMany(slice => slice.ActivityIds).ToHashSet(StringComparer.Ordinal);
        var visible = day.Activities.Where(activity => covered.Contains(activity.Id) ||
            (activity.Start < end && (activity.Start == activity.End ? activity.Start >= start : activity.End > start))).ToArray();
        return new TodayOverview(day.Day, visible.Length, visible.Count(activity => activity.Status == ActivityStatuses.NeedsReview));
    }
}
