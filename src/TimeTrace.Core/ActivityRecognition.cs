namespace TimeTrace.Core;

public sealed record ActivityRecognition(string Category, IReadOnlyList<ActivityTag> Tags, string Summary,
    string Evidence, bool NeedsReview);

public sealed record RecognizedSample(CaptureEvent Source, ActivityRecognition? Recognition);

public static class RecognitionBatch
{
    public static ActivityRecord CreateActivity(string id, IReadOnlyList<RecognizedSample> samples)
    {
        var first = samples.MinBy(sample => sample.Source.OccurredAt)?.Source ??
            throw new ArgumentException("A recognition batch requires a source.", nameof(samples));
        var recognized = samples.Select(sample => sample.Recognition).OfType<ActivityRecognition>().ToArray();
        var categories = recognized.Select(item => item.Category).Distinct(StringComparer.Ordinal).ToArray();
        var needsReview = categories.Length != 1 || recognized.Any(item => item.NeedsReview);
        var category = needsReview ? ActivityCategories.Unclassified : categories[0];
        var summary = recognized.Length switch
        {
            0 => "截图识别失败。",
            _ when categories.Length > 1 => "同批画面提供了不同的活动线索，需确认主要归属。",
            _ => recognized[0].Summary
        };
        var status = recognized.Length == 0 ? ActivityStatuses.AnalysisFailed :
            needsReview ? ActivityStatuses.NeedsReview : ActivityStatuses.Completed;
        var tags = recognized.SelectMany(item => item.Tags).DistinctBy(tag => tag.Id).ToArray();
        return new ActivityRecord(id, first.OccurredAt, first.OccurredAt, first.TimeZone,
            ActivityOrigins.Screenshot, category, summary, status, tags)
        {
            Evidence = recognized.Length == 0 ? null : recognized[0].Evidence
        };
    }
}
