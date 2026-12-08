namespace TimeTrace.Core;

public sealed class SamplingSchedule
{
    public const int DefaultIntervalSeconds = 120;
    public const int DefaultIdleSeconds = 300;
    public static bool ValidIntervals(int samplingSeconds, int idleSeconds) =>
        samplingSeconds is >= 5 and <= 3600 && idleSeconds is >= 30 and <= 86400;

    public static bool InputRecentlyActive(TimeSpan? idle, int idleSeconds) =>
        idle is { } elapsed && elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromSeconds(idleSeconds);

    private long? nextSample;

    public bool TryTakeSample(long now, int intervalSeconds, bool eligible, bool busy)
    {
        if (!eligible)
        {
            Reset();
            return false;
        }

        if (nextSample > now)
        {
            return false;
        }

        // A delayed tick or an occupied capture session never creates pending work.
        nextSample = now + intervalSeconds * 1000L;
        return !busy;
    }

    public void Reset() => nextSample = null;
}
