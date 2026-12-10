namespace TimeTrace.Core;

public sealed record ActivityTag(string Id, string Name, bool IsBuiltIn);

public static class ActivityCategories
{
    public const string Work = "Work";
    public const string Study = "Study";
    public const string Life = "Life";
    public const string Other = "Other";
    public const string Unclassified = "Unclassified";

    public static bool IsClassified(string? category) => category is Work or Study or Life or Other;
}

public static class ActivityStatuses
{
    public const string Completed = "Completed";
    public const string NeedsReview = "NeedsReview";
    public const string Unknown = "Unknown";
    public const string Idle = "Idle";
    public const string Paused = "Paused";
    public const string CaptureFailed = "CaptureFailed";
    public const string AnalysisFailed = "AnalysisFailed";
    public const string Locked = "Locked";
    public const string Suspended = "Suspended";
    public const string DesktopUnavailable = "DesktopUnavailable";
    public const string PrivacyBlocked = "PrivacyBlocked";
    public const string Unobserved = "Unobserved";
}

public static class ActivityOrigins
{
    public const string Screenshot = "Screenshot";
    public const string Foreground = "Foreground";
    public const string Manual = "Manual";
}

public static class CaptureEventTypes
{
    public const string Sample = "Sample";
    public const string ForegroundChanged = "ForegroundChanged";
    public const string Skipped = "Skipped";
    public const string Failed = "Failed";
    public const string Paused = "Paused";
    public const string Resumed = "Resumed";
}

public sealed record CaptureEvent(
    string Id, DateTimeOffset OccurredAt, string TimeZone, string Type, string Origin,
    string? Application = null, string? ScreenId = null, string? ReasonCode = null)
{
    public string? ActivityId { get; init; }
    public string? ObservationId { get; init; }
}

public sealed record ActivityRecord(
    string Id, DateTimeOffset Start, DateTimeOffset End, string TimeZone,
    string Origin, string Category, string Summary, string Status, IReadOnlyList<ActivityTag> Tags,
    int Revision = 1)
{
    public bool IsUserRevised { get; init; }
    public string? Evidence { get; init; }
}

public sealed record ReportRecord(
    string Id, DateTimeOffset Start, DateTimeOffset End, string TimeZone, string FilterJson,
    string TemplateVersion, string Body, string Status);

public sealed record ReportSource(string OriginalActivityId, string? ActivityId, int ActivityRevision);

public sealed record StoredReport(ReportRecord Report, IReadOnlyList<ReportSource> Sources);
