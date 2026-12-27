using System.Runtime.InteropServices;
using System.Text;

namespace TimeTrace.Windows.Capture;

public sealed class CaptureTarget
{
    internal CaptureTarget(nint handle, string label, MonitorIdentity? monitor, uint processId = 0)
    {
        Handle = handle;
        Label = label;
        Monitor = monitor;
        ProcessId = processId;
    }

    public string Label { get; }
    public string? DisplayId => Monitor?.InterfaceId;
    internal nint Handle { get; }
    internal MonitorIdentity? Monitor { get; }
    internal uint ProcessId { get; }
}

internal sealed record MonitorIdentity(string Device, int Left, int Top, int Right, int Bottom, bool IsPrimary,
    string? InterfaceId = null);

public static class CaptureTargets
{
    public static IReadOnlyList<CaptureTarget> ListDisplays()
    {
        var targets = new List<CaptureTarget>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            if (ReadMonitor(monitor) is { } display)
            {
                var device = display.Device.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase)
                    ? display.Device[@"\\.\DISPLAY".Length..]
                    : display.Device;
                var primary = display.IsPrimary ? " · 主显示器" : "";
                targets.Add(new CaptureTarget(monitor,
                    $"显示器 {device} · {display.Right - display.Left} × {display.Bottom - display.Top}{primary}", display));
            }

            return true;
        }, 0);
        return targets;
    }

    public static IReadOnlyList<CaptureTarget> SelectDisplays(IEnumerable<CaptureTarget> available, IEnumerable<string> ids)
    {
        var selected = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return available.Where(target => target.DisplayId is not null)
            .GroupBy(target => target.DisplayId!, StringComparer.OrdinalIgnoreCase)
            .Where(group => selected.Contains(group.Key) && group.Count() == 1)
            .Select(group => group.Single())
            .ToArray();
    }

    public static IReadOnlyList<CaptureTarget> ListWindows()
    {
        var targets = new List<CaptureTarget>();
        EnumWindows((window, _) =>
        {
            if (ReadWindow(window) is { } target)
            {
                targets.Add(target);
            }

            return true;
        }, 0);
        return targets;
    }

    internal static bool IsCurrent(CaptureTarget target) => target.Monitor is { } display
        ? ReadMonitor(target.Handle) == display
        : ReadWindow(target.Handle)?.ProcessId == target.ProcessId;

    internal static bool CoversMonitor(nint window, nint monitor)
    {
        const int extendedFrameBounds = 9;
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return monitor != 0 && GetMonitorInfoW(monitor, ref info) &&
            DwmGetWindowAttribute(window, extendedFrameBounds, out Rect bounds, Marshal.SizeOf<Rect>()) == 0 &&
            bounds.Covers(info.Bounds);
    }

    private static MonitorIdentity? ReadMonitor(nint monitor)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(monitor, ref info)
            ? new MonitorIdentity(info.Device, info.Bounds.Left, info.Bounds.Top, info.Bounds.Right,
                info.Bounds.Bottom, (info.Flags & 1) != 0, ReadDisplayInterface(info.Device))
            : null;
    }

    private static string? ReadDisplayInterface(string adapter)
    {
        const uint active = 1;
        const uint mirror = 8;
        const uint getInterfaceName = 1;
        string? result = null;
        for (uint index = 0; ; index++)
        {
            var device = new DisplayDevice { Size = (uint)Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevicesW(adapter, index, ref device, getInterfaceName))
            {
                return result;
            }

            if ((device.Flags & active) == 0)
            {
                continue;
            }

            if (result is not null || (device.Flags & mirror) != 0 ||
                device.Id.Length >= 127 ||
                !device.Id.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                return null;
            }

            result = device.Id;
        }
    }

    private static CaptureTarget? ReadWindow(nint window)
    {
        if (!IsVisibleWindow(window))
        {
            return null;
        }

        var title = new StringBuilder(256);
        GetWindowThreadProcessId(window, out var processId);
        if (processId == 0 || GetWindowTextW(window, title, title.Capacity) == 0)
        {
            return null;
        }

        return new CaptureTarget(window, $"窗口 · {title}", null, processId);
    }

    internal static bool IsVisibleWindow(nint window)
    {
        const int cloakedAttribute = 14;
        return IsWindowVisible(window) && !IsIconic(window) &&
            (DwmGetWindowAttribute(window, cloakedAttribute, out int cloaked, sizeof(int)) < 0 || cloaked == 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        internal int Left, Top, Right, Bottom;
        internal readonly bool HasArea => Left < Right && Top < Bottom;
        internal readonly bool Covers(Rect other) =>
            HasArea && other.HasArea && Left <= other.Left && Top <= other.Top &&
            Right >= other.Right && Bottom >= other.Bottom;
        internal readonly bool Intersects(Rect other) =>
            HasArea && other.HasArea && Left < other.Right && other.Left < Right &&
            Top < other.Bottom && other.Top < Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal Rect Bounds, WorkArea;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        internal uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Description;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Key;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool MonitorCallback(nint monitor, nint dc, nint rectangle, nint data);
    [return: MarshalAs(UnmanagedType.Bool)]
    internal delegate bool WindowCallback(nint window, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc, nint rectangle, MonitorCallback callback, nint data);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(string device, uint index, ref DisplayDevice info, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint window, StringBuilder text, int maximum);
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);
}
