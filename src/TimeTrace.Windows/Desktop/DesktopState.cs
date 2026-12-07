namespace TimeTrace.Windows.Desktop;

public enum DesktopAvailability
{
    Ready,
    SessionNotificationsUnavailable,
    Locked,
    Disconnected,
    Suspended,
    InputDesktopUnavailable
}

public enum DesktopChange
{
    None,
    Foreground,
    Session,
    Power,
    Display
}

internal sealed class DesktopState
{
    private bool locked;
    private bool disconnected;
    private bool suspended;

    internal DesktopChange HandleMessage(int message, nint parameter)
    {
        switch (message)
        {
            case 0x02B1: // WM_WTSSESSION_CHANGE
                switch (parameter)
                {
                    case 0x1 or 0x3 or 0x5: // Console/remote connect, logon.
                        disconnected = false;
                        return DesktopChange.Session;
                    case 0x2 or 0x4 or 0x6: // Console/remote disconnect, logoff.
                        disconnected = true;
                        return DesktopChange.Session;
                    case 0x7: // WTS_SESSION_LOCK
                        locked = true;
                        return DesktopChange.Session;
                    case 0x8: // WTS_SESSION_UNLOCK
                        locked = false;
                        return DesktopChange.Session;
                    default:
                        return DesktopChange.None;
                }
            case 0x0218: // WM_POWERBROADCAST
                switch (parameter)
                {
                    case 0x4: // PBT_APMSUSPEND
                        suspended = true;
                        return DesktopChange.Power;
                    case 0x7 or 0x12: // User-triggered or automatic resume.
                        suspended = false;
                        return DesktopChange.Power;
                    default:
                        return DesktopChange.None;
                }
            case 0x007E or 0x02E0: // WM_DISPLAYCHANGE, WM_DPICHANGED.
                return DesktopChange.Display;
            default:
                return DesktopChange.None;
        }
    }

    internal DesktopAvailability GetAvailability(bool sessionNotificationsRegistered, Func<bool> canReadInputDesktop)
    {
        if (!sessionNotificationsRegistered)
        {
            return DesktopAvailability.SessionNotificationsUnavailable;
        }

        if (suspended)
        {
            return DesktopAvailability.Suspended;
        }

        if (disconnected)
        {
            return DesktopAvailability.Disconnected;
        }

        if (locked)
        {
            return DesktopAvailability.Locked;
        }

        return canReadInputDesktop() ? DesktopAvailability.Ready : DesktopAvailability.InputDesktopUnavailable;
    }

    internal static TimeSpan GetIdleDuration(uint currentTick, uint lastInputTick) =>
        TimeSpan.FromMilliseconds(unchecked(currentTick - lastInputTick));
}
