using TimeTrace.Windows;
using Xunit;

namespace TimeTrace.Tests;

public sealed class SingleInstanceTests
{
    [Fact]
    public void LaterLaunchesNotifyThePrimaryAndExitReleasesOwnership()
    {
        var applicationName = $"TimeTrace.Tests.{Guid.NewGuid():N}";
        using (var activationCount = new SemaphoreSlim(0))
        using (var primary = new SingleInstance(applicationName))
        {
            Assert.True(primary.IsPrimary);
            primary.Listen(() => activationCount.Release());

            for (var launch = 0; launch < 2; launch++)
            {
                Assert.False(LaunchOnAnotherThread(applicationName));
                Assert.True(
                    activationCount.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken),
                    "The primary did not receive activation.");
            }
        }

        Assert.True(LaunchOnAnotherThread(applicationName));
    }

    private static bool LaunchOnAnotherThread(string applicationName)
    {
        var launch = new Task<(bool IsPrimary, bool Activated)>(() =>
        {
            using var instance = new SingleInstance(applicationName);
            return (instance.IsPrimary, instance.IsPrimary || instance.TryActivatePrimary());
        });
        var launcher = new Thread(() => launch.RunSynchronously()) { IsBackground = true };
        launcher.Start();
        Assert.True(launcher.Join(TimeSpan.FromSeconds(5)), "The secondary launch did not exit.");
        var result = launch.GetAwaiter().GetResult();
        Assert.True(result.Activated, "The secondary launch could not request activation.");
        return result.IsPrimary;
    }
}
