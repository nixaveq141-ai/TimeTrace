using TimeTrace.Windows.Capture;
using Xunit;

namespace TimeTrace.Tests;

public sealed class CaptureTargetTests
{
    [Fact]
    public void ScheduledSelectionUsesDeviceIdentityAndRejectsAmbiguousMappings()
    {
        var first = new MonitorIdentity("DISPLAY2", 0, 0, 640, 480, true, "selected");
        var selected = new CaptureTarget(2, "selected", first);
        var reusedDisplayNumber = new CaptureTarget(3, "other", first with { InterfaceId = "replacement" });
        var unknown = new CaptureTarget(4, "unverified", first with { InterfaceId = null });
        Assert.Same(selected, Assert.Single(CaptureTargets.SelectDisplays(
            [selected, reusedDisplayNumber, unknown], ["SELECTED", "missing"])));

        var duplicate = new CaptureTarget(5, "clone", first with { Device = "DISPLAY3" });
        Assert.Empty(CaptureTargets.SelectDisplays([selected, duplicate], ["selected"]));
        Assert.Empty(CaptureTargets.SelectDisplays([reusedDisplayNumber, unknown], ["selected"]));
    }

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
