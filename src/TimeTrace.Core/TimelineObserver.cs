namespace TimeTrace.Core;

public sealed record TimelineObservation(string Id, DateTimeOffset Start, DateTimeOffset End, string TimeZone,
    string Status, string? Application);

public sealed class TimelineObserver
{
    private TimelineObservation? current;
    private nint currentWindow;
    private long lastTick;
    private long lastWrite;

    public string? CurrentId => current?.Id;

    public IReadOnlyList<TimelineObservation> Observe(DateTimeOffset now, long tick, string timeZone, string? status,
        nint window = 0, string? application = null, bool boundary = false)
    {
        var writes = new List<TimelineObservation>(2);
        if (current is { } existing)
        {
            var elapsed = tick - lastTick;
            var gap = now < existing.End || (existing.Status is ActivityStatuses.Unknown or ActivityStatuses.Idle or ActivityStatuses.PrivacyBlocked &&
                (elapsed > 5000 || Math.Abs((now - existing.End).TotalMilliseconds - elapsed) > 2000));
            var end = gap ? existing.End : now;
            current = existing with { End = end };
            if (gap || current.Status != status || current.TimeZone != timeZone ||
                (status == ActivityStatuses.Unknown && (boundary || currentWindow != window || current.Application != application)))
            {
                writes.Add(current);
                current = null;
            }
        }

        lastTick = tick;
        if (current is null && status is not null)
        {
            current = new TimelineObservation(Guid.NewGuid().ToString("N"), now, now, timeZone, status, application);
            currentWindow = window;
            writes.Add(current);
            lastWrite = tick;
        }
        else if (current is not null && tick - lastWrite >= 5000)
        {
            writes.Add(current);
            lastWrite = tick;
        }

        return writes;
    }
}
