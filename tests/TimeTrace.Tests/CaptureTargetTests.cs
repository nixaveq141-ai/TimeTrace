using TimeTrace.Windows.Capture;
using Xunit;

namespace TimeTrace.Tests;

public sealed class CaptureTargetTests
{
    [Fact]
    public void ADisconnectedDisplayCannotProceedToCapture()
    {
        var display = new MonitorIdentity("Disconnected", 0, 0, 640, 480, false);

        Assert.Throws<InvalidOperationException>(() =>
            ScreenCapture.EnsureCurrentTarget(new CaptureTarget(0, "已断开的屏幕", display)));
    }

    [Fact]
    public void AClosedWindowCannotProceedToCapture()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ScreenCapture.EnsureCurrentTarget(new CaptureTarget(0, "已关闭的窗口", null, 1)));
    }

    [Fact]
    public async Task AnInvalidatedSelectionIsCancelledBeforeRequestingCapture()
    {
        var token = new CancellationToken(canceled: true);

        using var guard = new CapturePrivacyGuard(new CaptureTarget(0, "已关闭的窗口", null, 1), []);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ScreenCapture.CaptureAsync(guard, token));
    }
}
