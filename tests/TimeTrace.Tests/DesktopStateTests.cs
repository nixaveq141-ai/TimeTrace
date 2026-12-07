using TimeTrace.Windows.Desktop;
using Xunit;

namespace TimeTrace.Tests;

public sealed class DesktopStateTests
{
    private const int SessionMessage = 0x02B1;
    private const int PowerMessage = 0x0218;

    [Fact]
    public void LockAndUnlockStillRequireAnAccessibleInputDesktop()
    {
        var desktop = new DesktopState();
        Assert.Equal(DesktopAvailability.Ready, desktop.GetAvailability(true, () => true));

        Assert.Equal(DesktopChange.Session, desktop.HandleMessage(SessionMessage, 0x7));
        Assert.Equal(DesktopAvailability.Locked, desktop.GetAvailability(true, () => true));
        Assert.Equal(DesktopChange.Session, desktop.HandleMessage(SessionMessage, 0x8));
        Assert.Equal(DesktopAvailability.InputDesktopUnavailable, desktop.GetAvailability(true, () => false));
        Assert.Equal(DesktopAvailability.Ready, desktop.GetAvailability(true, () => true));
    }

    [Fact]
    public void ResumeDoesNotBypassSessionLock()
    {
        var desktop = new DesktopState();
        desktop.HandleMessage(SessionMessage, 0x7);
        Assert.Equal(DesktopChange.Power, desktop.HandleMessage(PowerMessage, 0x4));
        Assert.Equal(DesktopAvailability.Suspended, desktop.GetAvailability(true, () => true));
        Assert.Equal(DesktopChange.Power, desktop.HandleMessage(PowerMessage, 0x12));
        Assert.Equal(DesktopAvailability.Locked, desktop.GetAvailability(true, () => true));
        desktop.HandleMessage(SessionMessage, 0x8);
        Assert.Equal(DesktopAvailability.Ready, desktop.GetAvailability(true, () => true));
    }

    [Theory]
    [InlineData(0x2, 0x1)]
    [InlineData(0x4, 0x3)]
    public void ReconnectionClearsOnlyTheDisconnectedState(int disconnected, int reconnected)
    {
        var desktop = new DesktopState();
        desktop.HandleMessage(SessionMessage, 0x7);
        Assert.Equal(DesktopChange.Session, desktop.HandleMessage(SessionMessage, disconnected));
        Assert.Equal(DesktopAvailability.Disconnected, desktop.GetAvailability(true, () => true));
        Assert.Equal(DesktopChange.Session, desktop.HandleMessage(SessionMessage, reconnected));
        Assert.Equal(DesktopAvailability.Locked, desktop.GetAvailability(true, () => true));
    }

    [Fact]
    public void SessionRegistrationFailurePreventsCapture()
    {
        var desktop = new DesktopState();
        Assert.Equal(DesktopAvailability.SessionNotificationsUnavailable, desktop.GetAvailability(false, () => true));
    }

    [Theory]
    [InlineData(0x007E, DesktopChange.Display)]
    [InlineData(0x02E0, DesktopChange.Display)]
    [InlineData(0x000F, DesktopChange.None)]
    public void RecognizesDisplayAndDpiMessages(int message, DesktopChange expected)
    {
        var desktop = new DesktopState();
        Assert.Equal(expected, desktop.HandleMessage(message, 0));
        Assert.Equal(DesktopAvailability.Ready, desktop.GetAvailability(true, () => true));
    }

    [Theory]
    [InlineData(1250U, 1000U, 250)]
    [InlineData(5U, uint.MaxValue - 9U, 15)]
    public void IdleDurationUsesTheSessionTickCounter(uint now, uint lastInput, int milliseconds)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), DesktopState.GetIdleDuration(now, lastInput));
    }
}
