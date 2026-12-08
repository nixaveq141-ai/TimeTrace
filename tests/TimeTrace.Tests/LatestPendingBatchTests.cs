using TimeTrace.Core;
using Xunit;

namespace TimeTrace.Tests;

public sealed class LatestPendingBatchTests
{
    [Fact]
    public async Task SlowWorkerReceivesOnlyTheLatestBatchAndOldBuffersAreCleared()
    {
        var queue = new LatestPendingBatch<ProbeBatch>();
        var slowModel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new ProbeBatch(1);
        var replaced = new ProbeBatch(2);
        var latest = new ProbeBatch(3);
        var sent = new List<byte>();
        queue.Replace(first, 30);
        var run = SendAvailableAsync();

        queue.Replace(replaced, 40);
        queue.Replace(latest, 50);
        Assert.Equal([1], sent);
        Assert.Equal(0, replaced.Buffer[0]);
        Assert.Equal(1, first.Buffer[0]);
        Assert.Equal(3, latest.Buffer[0]);

        slowModel.SetResult();
        await run.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal([1, 3], sent);
        Assert.Equal(0, first.Buffer[0]);
        Assert.Equal(0, latest.Buffer[0]);
        Assert.Null(queue.Take(25));

        async Task SendAvailableAsync()
        {
            while (queue.Take(25) is { } batch)
            {
                using (batch)
                {
                    sent.Add(batch.Buffer[0]);
                    await slowModel.Task;
                }
            }
        }
    }

    [Fact]
    public void ExpiryAndCancellationReleasePendingBuffersWithoutTakingThem()
    {
        var queue = new LatestPendingBatch<ProbeBatch>();
        var expired = new ProbeBatch(1);
        queue.Replace(expired, 100);
        queue.DiscardExpired(99);
        Assert.Equal(1, expired.Buffer[0]);
        Assert.Null(queue.Take(100));
        Assert.Equal(0, expired.Buffer[0]);

        var cancelled = new ProbeBatch(2);
        queue.Replace(cancelled, 200);
        queue.Clear();
        Assert.Equal(0, cancelled.Buffer[0]);
        Assert.Null(queue.Take(101));
    }

    private sealed class ProbeBatch(byte value) : IDisposable
    {
        internal byte[] Buffer { get; } = [value];
        public void Dispose() => Array.Clear(Buffer);
    }
}
