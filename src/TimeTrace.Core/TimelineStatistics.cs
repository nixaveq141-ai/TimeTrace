namespace TimeTrace.Core;

public sealed record TimelineAnchor(string ObservationId, DateTimeOffset At, string Status, ActivityRecord? Activity = null,
    bool IsScheduledForeground = false);

public sealed record TimelineSlice(DateTimeOffset Start, DateTimeOffset End, string Status,
    string Category, string? Application, string? Summary, IReadOnlyList<ActivityTag> Tags,
    string? ObservationId, IReadOnlyList<string> ActivityIds);

public sealed record ActivityDay(TimelineDay Day, IReadOnlyList<ActivityRecord> Activities, IReadOnlyList<TimelineSlice> IndividualSlices);

public sealed record TimelineDay(DateOnly Date, IReadOnlyList<TimelineSlice> Slices)
{
    public IReadOnlyDictionary<string, TimeSpan> ByCategory => Slices
        .Where(slice => slice.Status == ActivityStatuses.Completed)
        .GroupBy(slice => slice.Category)
        .ToDictionary(group => group.Key, group => Duration(group));

    public IReadOnlyDictionary<string, TimeSpan> ByStatus => Slices
        .GroupBy(slice => slice.Status)
        .ToDictionary(group => group.Key, group => Duration(group));

    public TimeSpan ActiveObservationDuration => Duration(Slices.Where(slice =>
        slice.Status is ActivityStatuses.Completed or ActivityStatuses.NeedsReview or ActivityStatuses.Unknown or
            ActivityStatuses.CaptureFailed or ActivityStatuses.AnalysisFailed));

    private static TimeSpan Duration(IEnumerable<TimelineSlice> slices) =>
        TimeSpan.FromTicks(slices.Sum(slice => (slice.End - slice.Start).Ticks));
}

public static class TimelineStatistics
{
    public static readonly TimeSpan MaximumEvidenceAge = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MaximumLeadingEstimate = TimeSpan.FromMinutes(2);

    public static (DateTimeOffset Start, DateTimeOffset End) GetDayRange(DateOnly date, TimeZoneInfo zone) =>
        (Midnight(date, zone), Midnight(date.AddDays(1), zone));

    public static IReadOnlyList<TimelineSlice> Project(DateTimeOffset start, DateTimeOffset end,
        IEnumerable<TimelineObservation> observations, IEnumerable<TimelineAnchor> anchors, IEnumerable<ActivityRecord> activities,
        bool mergeActivities = true)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);
        var byObservation = anchors.ToLookup(anchor => anchor.ObservationId, StringComparer.Ordinal);
        var candidates = new List<Candidate>();
        foreach (var observation in observations)
        {
            var left = Max(start, observation.Start);
            var right = Min(end, observation.End);
            if (left >= right) continue;

            if (observation.Status != ActivityStatuses.Unknown)
            {
                Add(left, right, observation.Status, null);
                continue;
            }

            var cursor = left;
            var evidence = byObservation[observation.Id]
                .Where(anchor => anchor.At >= observation.Start && anchor.At <= observation.End)
                .OrderBy(anchor => anchor.At).ThenBy(anchor => anchor.Activity?.Id, StringComparer.Ordinal);
            // Only the first successful foreground sample can cover time before itself in this window.
            if (evidence.FirstOrDefault() is { IsScheduledForeground: true, Activity: { } first } firstAnchor &&
                firstAnchor.At - observation.Start <= MaximumLeadingEstimate &&
                first.Start == first.End && GetStatus(first) == ActivityStatuses.Completed)
            {
                var finish = Min(right, firstAnchor.At);
                Add(left, finish, ActivityStatuses.Completed, first);
                cursor = Max(left, finish);
            }

            var ordered = evidence.Where(anchor => anchor.At < right)
                .DistinctBy(anchor => anchor.At).ToArray();
            for (var index = 0; index < ordered.Length; index++)
            {
                var entry = ordered[index];
                var next = index + 1 < ordered.Length ? ordered[index + 1].At : right;
                var begin = Max(cursor, entry.At);
                var finish = Min(next, entry.At + MaximumEvidenceAge);
                Add(cursor, begin, ActivityStatuses.Unknown, null);
                if (entry.Activity is { } activity && activity.End > activity.Start)
                {
                    Add(begin, finish, ActivityStatuses.Unknown, null);
                }
                else
                {
                    Add(begin, finish, entry.Activity is { } point ? GetStatus(point) : entry.Status, entry.Activity);
                }
                cursor = Max(begin, finish);
            }
            Add(cursor, right, ActivityStatuses.Unknown, null);

            void Add(DateTimeOffset from, DateTimeOffset to, string status, ActivityRecord? activity)
            {
                if (from >= to) return;
                var priority = observation.Status == ActivityStatuses.Unknown ? 0 : 1;
                candidates.Add(new Candidate(ToSlice(from, to, status, observation.Application, observation.Id, activity),
                    priority, observation.Id));
            }
        }

        foreach (var activity in activities)
        {
            var left = Max(start, activity.Start);
            var right = Min(end, activity.End);
            if (left >= right) continue;
            var rank = activity.IsUserRevised ? 4 : activity.Origin == ActivityOrigins.Manual ? 3 : 2;
            candidates.Add(new Candidate(ToSlice(left, right, GetStatus(activity), null, null, activity), rank, activity.Id));
        }

        return ResolveOverlaps(start, end, candidates, mergeActivities);
    }

    private static IReadOnlyList<TimelineSlice> ResolveOverlaps(DateTimeOffset start, DateTimeOffset end, List<Candidate> candidates,
        bool mergeActivities)
    {
        var ordered = candidates.OrderByDescending(candidate => candidate.Priority)
            .ThenBy(candidate => candidate.Id, StringComparer.Ordinal).ThenBy(candidate => candidate.Slice.Start).ToArray();
        var edges = ordered.SelectMany((candidate, index) => new[]
        {
            new Edge(candidate.Slice.Start, index, true), new Edge(candidate.Slice.End, index, false)
        }).GroupBy(edge => edge.At).OrderBy(group => group.Key);
        var active = new SortedSet<int>();
        var result = new List<TimelineSlice>();
        var cursor = start;
        foreach (var edge in edges)
        {
            Append(cursor, edge.Key);
            foreach (var change in edge)
            {
                if (change.Begins) active.Add(change.Index);
                else active.Remove(change.Index);
            }
            cursor = edge.Key;
        }
        Append(cursor, end);
        return result;

        void Append(DateTimeOffset from, DateTimeOffset to)
        {
            if (from >= to) return;
            var slice = active.Count == 0 ? ToSlice(from, to, ActivityStatuses.Unobserved, null, null, null)
                : ordered[active.Min].Slice with { Start = from, End = to };
            if (result.Count > 0 && CanMerge(result[^1], slice) &&
                (mergeActivities || result[^1].ActivityIds.SequenceEqual(slice.ActivityIds)))
            {
                var previous = result[^1];
                result[^1] = previous with { End = to, ActivityIds = previous.ActivityIds.Union(slice.ActivityIds).ToArray() };
            }
            else
            {
                result.Add(slice);
            }
        }
    }

    private static bool CanMerge(TimelineSlice first, TimelineSlice second) =>
        first.End == second.Start && first.Status == second.Status && first.Category == second.Category &&
        first.ObservationId == second.ObservationId && first.Application == second.Application && first.Summary == second.Summary &&
        first.Tags.Select(tag => tag.Id).SequenceEqual(second.Tags.Select(tag => tag.Id));

    private static string GetStatus(ActivityRecord activity) =>
        activity.Status == ActivityStatuses.Completed &&
        activity.Category is not (ActivityCategories.Work or ActivityCategories.Study or ActivityCategories.Life)
            ? ActivityStatuses.Unknown : activity.Status;

    private static TimelineSlice ToSlice(DateTimeOffset from, DateTimeOffset to, string status, string? application,
        string? observation, ActivityRecord? activity) =>
        new(from, to, status, status == ActivityStatuses.Completed ? activity!.Category : ActivityCategories.Unclassified,
            application, activity?.Summary, activity?.Tags.OrderBy(tag => tag.Id, StringComparer.Ordinal).ToArray() ?? [],
            observation, activity is null ? [] : [activity.Id]);

    private static DateTimeOffset Midnight(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;
    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right) => left > right ? left : right;
    private sealed record Candidate(TimelineSlice Slice, int Priority, string Id);
    private readonly record struct Edge(DateTimeOffset At, int Index, bool Begins);
}
