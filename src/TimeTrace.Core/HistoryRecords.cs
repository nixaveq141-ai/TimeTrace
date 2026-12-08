namespace TimeTrace.Core;

public sealed record ActivityTag(string Id, string Name, bool IsBuiltIn);

public sealed record ActivityRecord(
    string Id, DateTimeOffset Start, DateTimeOffset End, string TimeZone,
    string Origin, string Category, string Summary, string Status, IReadOnlyList<ActivityTag> Tags,
    int Revision = 1);

public sealed record ReportRecord(
    string Id, DateTimeOffset Start, DateTimeOffset End, string TimeZone, string FilterJson,
    string TemplateVersion, string Body, string Status);

public sealed record ReportSource(string OriginalActivityId, string? ActivityId, int ActivityRevision);

public sealed record StoredReport(ReportRecord Report, IReadOnlyList<ReportSource> Sources);
