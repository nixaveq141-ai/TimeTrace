namespace TimeTrace.Core;

public sealed record ActivityRevision(string Id, int ExpectedRevision, ActivityChanges Changes, string Status);

public sealed record ActivityChanges(DateTimeOffset Start, DateTimeOffset End, string TimeZone,
    string Category, string Summary, IReadOnlyList<ActivityTag> Tags)
{
    public string Status => Category == ActivityCategories.Unclassified ? ActivityStatuses.NeedsReview : ActivityStatuses.Completed;

    public void Validate(bool allowPoint)
    {
        if (End < Start || (!allowPoint && End == Start))
            throw new ArgumentException("结束时间应晚于开始时间。");
        if (!ActivityCategories.IsClassified(Category) && Category != ActivityCategories.Unclassified)
            throw new ArgumentException("请选择有效的活动归属。");
        if (Summary.Trim().Length is < 1 or > 500)
            throw new ArgumentException("请填写 1–500 字的活动摘要。");
        ArgumentException.ThrowIfNullOrWhiteSpace(TimeZone);
    }
}
