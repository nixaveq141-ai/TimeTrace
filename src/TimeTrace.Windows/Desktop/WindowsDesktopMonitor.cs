using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using TimeTrace.Windows.Capture;

namespace TimeTrace.Windows.Desktop;

public sealed class WindowsDesktopMonitor : IDisposable
{
    // Out-of-context WinEvent callbacks run on the thread that registered the hook.
    private const uint ForegroundEvent = 0x0003;
    private const int MonitorCountMetric = 80;
    private readonly DesktopState state = new();
    private readonly nint window;
    private readonly ForegroundCallback foregroundCallback;
    private readonly nint foregroundHook;
    private readonly bool sessionNotificationsRegistered;
    private uint foregroundProcessId;
    private string? foregroundApplication;
    private bool disposed;

    public WindowsDesktopMonitor(nint window)
    {
        this.window = window;
        sessionNotificationsRegistered = WTSRegisterSessionNotification(window, 0);
        foregroundCallback = OnForegroundChanged;
        foregroundHook = SetWinEventHook(ForegroundEvent, ForegroundEvent, 0, foregroundCallback, 0, 0, 0);
    }

    public event Action<DesktopChange>? Changed;

    public DesktopAvailability Availability =>
        state.GetAvailability(sessionNotificationsRegistered, CanReadInputDesktop);

    public int DisplayCount => GetSystemMetrics(MonitorCountMetric);
    public nint ForegroundWindow => GetForegroundWindow();
    public (nint Window, string? Application) LastForegroundEvent { get; private set; }

    public bool HasFullscreenForeground()
    {
        var foreground = ForegroundWindow;
        return foreground != 0 && foreground != GetShellWindow() && foreground != GetDesktopWindow() &&
            CaptureTargets.CoversMonitor(foreground, MonitorFromWindow(foreground, 0));
    }

    public string? GetCaptureApplication(CaptureTarget target) =>
        target.ProcessId == 0 ? GetForegroundApplication() : GetProcessName(target.ProcessId);

    public bool MatchesForegroundTarget(CaptureTarget target)
    {
        var foreground = ForegroundWindow;
        return foreground != 0 && (target.Monitor is null
            ? target.Handle == foreground : target.Handle == MonitorFromWindow(foreground, 0));
    }

    public TimeSpan? GetIdleDuration()
    {
        var input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref input)
            ? DesktopState.GetIdleDuration(unchecked((uint)Environment.TickCount), input.Tick)
            : null;
    }

    public string? GetForegroundApplication()
    {
        var foreground = GetForegroundWindow();
        uint processId = 0;
        if (foreground != 0)
        {
            GetWindowThreadProcessId(foreground, out processId);
        }

        if (processId != foregroundProcessId)
        {
            foregroundProcessId = processId;
            foregroundApplication = GetProcessName(processId);
        }

        return foregroundApplication;
    }

    public void ObserveWindowMessage(int message, nint parameter)
    {
        var change = state.HandleMessage(message, parameter);
        if (change != DesktopChange.None)
        {
            Changed?.Invoke(change);
        }
    }

    internal static bool CanReadInputDesktop()
    {
        const uint readDesktopObjects = 0x0001;
        const int desktopName = 2;
        const int desktopReceivesInput = 6;
        var desktop = OpenInputDesktop(0, false, readDesktopObjects);
        if (desktop == 0)
        {
            return false;
        }

        try
        {
            var name = new StringBuilder(128);
            return GetUserObjectInformationW(desktop, desktopName, name, (uint)(name.Capacity * sizeof(char)), out _)
                && name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase)
                && GetUserObjectInformationW(desktop, desktopReceivesInput, out var receivesInput, sizeof(int), out _)
                && receivesInput != 0;
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }

    private static string? GetProcessName(uint processId)
    {
        if (processId == 0)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private void OnForegroundChanged(nint hook, uint eventId, nint foreground, int objectId, int childId, uint threadId, uint timestamp)
    {
        GetWindowThreadProcessId(foreground, out var pid);
        LastForegroundEvent = (foreground, GetProcessName(pid));
        Changed?.Invoke(DesktopChange.Foreground);
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (foregroundHook != 0)
        {
            UnhookWinEvent(foregroundHook);
        }

        if (sessionNotificationsRegistered)
        {
            WTSUnRegisterSessionNotification(window);
        }
    }

    private delegate void ForegroundCallback(nint hook, uint eventId, nint window, int objectId, int childId, uint threadId, uint timestamp);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        internal uint Size;
        internal uint Tick;
    }

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(nint window, uint flags);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWinEventHook(uint minimum, uint maximum, nint module, ForegroundCallback callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetDesktopWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo input);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, StringBuilder buffer, uint bufferLength, out uint needed);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, out int value, uint bufferLength, out uint needed);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);
}
