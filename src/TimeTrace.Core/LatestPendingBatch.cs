namespace TimeTrace.Core;

// Used on the desktop dispatcher. The queue owns the batch until it is taken by the worker.
public sealed class LatestPendingBatch<T> where T : class, IDisposable
{
    private T? pending;
    private long expiresAt;

    public void Replace(T batch, long expiry)
    {
        Clear();
        pending = batch;
        expiresAt = expiry;
    }

    public void DiscardExpired(long now)
    {
        if (pending is not null && now >= expiresAt)
        {
            Clear();
        }
    }

    public T? Take(long now)
    {
        DiscardExpired(now);
        var batch = pending;
        pending = null;
        return batch;
    }

    public void Clear()
    {
        var batch = pending;
        pending = null;
        batch?.Dispose();
    }
}
