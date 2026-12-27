using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Rect = TimeTrace.Windows.Capture.CaptureTargets.Rect;

namespace TimeTrace.Windows.Capture;

public sealed class CapturePrivacyException : InvalidOperationException
{
    internal CapturePrivacyException(string message) : base(message) { }
}

public sealed class CapturePrivacyGuard : IDisposable
{
    private readonly HashSet<string> excluded;
    private readonly string[] excludedWebsites;
    private readonly WindowChanged callback;
    private readonly List<nint> hooks = [];
    private int invalidated;
    private Dictionary<nint, string>? websiteSnapshot;

    // Create and dispose on the window's message-loop thread, which receives the WinEvents.
    public CapturePrivacyGuard(CaptureTarget target, IEnumerable<string> excludedApplications,
        IEnumerable<string>? excludedWebsites = null)
    {
        Target = target;
        excluded = excludedApplications.Select(NormalizeApplication)
            .Where(name => name.Length != 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        this.excludedWebsites = WebsiteExclusions.Parse(excludedWebsites ?? []);
        callback = OnWindowChanged;
        if (excluded.Count == 0 && this.excludedWebsites.Length == 0)
        {
            return;
        }

        try
        {
            Register(0x0003, 0x0003); // Foreground.
            Register(0x0016, 0x0017); // Minimize/restore.
            Register(0x8000, 0x8003); // Create/destroy/show/hide.
            Register(0x800B, 0x800B); // Location change.
            Register(0x8017, 0x8018); // Cloak/uncloak.
            if (this.excludedWebsites.Length > 0)
            {
                Register(0x8006, 0x8009); // Selection changes.
                Register(0x800C, 0x800C); // Name (including window title).
            }
            EnsureAllowed();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal CaptureTarget Target { get; }

    public static string NormalizeApplication(string text)
    {
        var name = text.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    public void EnsureAllowed()
    {
        if (excluded.Count == 0 && excludedWebsites.Length == 0)
        {
            return;
        }

        if (Volatile.Read(ref invalidated) != 0)
        {
            throw Blocked();
        }

        var bounds = TargetBounds();
        if (!bounds.HasArea)
        {
            throw Unverified();
        }

        if (Target.ProcessId != 0 && IsExcludedOrUnknown(Target.ProcessId))
        {
            throw Blocked();
        }

        var names = new Dictionary<uint, string?>();
        var websites = new Dictionary<nint, string>();
        var websiteBlocked = false;
        var blocked = false;
        var complete = CaptureTargets.EnumWindows((window, _) =>
        {
            if (!CaptureTargets.IsVisibleWindow(window))
            {
                return true;
            }

            var windowBounds = ReadBounds(window);
            if (windowBounds.HasArea && !windowBounds.Intersects(bounds))
            {
                return true;
            }

            CaptureTargets.GetWindowThreadProcessId(window, out var pid);
            if (!names.TryGetValue(pid, out var name))
            {
                names[pid] = name = ReadApplication(pid);
            }

            // Some Windows apps render inside a host-owned top-level window.
            blocked = name is null || excluded.Contains(name) ||
                (name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && HasExcludedChild(window, names));
            if (!blocked && excludedWebsites.Length > 0 && BrowserWebsiteProbe.IsKnownBrowser(name!))
            {
                var host = BrowserWebsiteProbe.ReadHost(window, pid, name!);
                websiteBlocked = host is null || excludedWebsites.Any(rule => WebsiteExclusions.Matches(host, rule));
                if (host is not null) websites.Add(window, host);
            }
            return !blocked && !websiteBlocked;
        }, 0);
        if (websiteBlocked)
        {
            Interlocked.Exchange(ref invalidated, 1);
            throw WebsiteBlocked();
        }
        if (blocked || Volatile.Read(ref invalidated) != 0)
        {
            throw Blocked();
        }

        if (!complete)
        {
            throw Unverified();
        }

        if (excludedWebsites.Length > 0)
        {
            var before = Interlocked.CompareExchange(ref websiteSnapshot, websites, null);
            if (before is not null && (before.Count != websites.Count ||
                websites.Any(item => !before.TryGetValue(item.Key, out var old) || old != item.Value)))
            {
                Interlocked.Exchange(ref invalidated, 1);
                throw WebsiteBlocked();
            }
        }
    }

    private bool HasExcludedChild(nint host, Dictionary<uint, string?> names)
    {
        var blocked = false;
        EnumChildWindows(host, (child, _) =>
        {
            if (!IsWindowVisible(child))
            {
                return true;
            }

            CaptureTargets.GetWindowThreadProcessId(child, out var pid);
            if (!names.TryGetValue(pid, out var name))
            {
                names[pid] = name = ReadApplication(pid);
            }

            blocked = name is null || excluded.Contains(name);
            return !blocked;
        }, 0);
        return blocked;
    }

    private void OnWindowChanged(nint hook, uint eventId, nint window, int objectId, int childId, uint threadId, uint timestamp)
    {
        if (window == 0 || Volatile.Read(ref invalidated) != 0)
        {
            return;
        }

        // Child/host events can affect the pixels of a top-level window.
        var root = GetAncestor(window, 2);
        var rootWindow = root != 0 ? root : window;
        var windowEvent = objectId == 0 && childId == 0;
        var browserContentEvent = eventId is >= 0x8006 and <= 0x8009 or 0x800C;
        if (excludedWebsites.Length > 0 &&
            (windowEvent || browserContentEvent) &&
            Volatile.Read(ref websiteSnapshot)?.ContainsKey(rootWindow) == true)
        {
            Interlocked.Exchange(ref invalidated, 1);
            return;
        }
        if (!windowEvent && (!browserContentEvent || excludedWebsites.Length == 0)) return;

        CaptureTargets.GetWindowThreadProcessId(window, out var pid);
        if (pid == 0 && threadId != 0)
        {
            using var thread = OpenThread(0x0800, false, threadId);
            if (!thread.IsInvalid)
            {
                pid = GetProcessIdOfThread(thread);
            }
        }

        // Use a latch, since a window can move or disappear before the next snapshot.
        var name = ReadApplication(pid);
        var bounds = ReadBounds(rootWindow);
        if ((windowEvent && excluded.Count > 0 && (name is null || excluded.Contains(name))) ||
            (excludedWebsites.Length > 0 && (name is null || BrowserWebsiteProbe.IsKnownBrowser(name)) &&
                (!bounds.HasArea || bounds.Intersects(TargetBounds()))))
        {
            Interlocked.Exchange(ref invalidated, 1);
        }
        else if (windowEvent && excluded.Count > 0 && root != 0 && root != window)
        {
            CaptureTargets.GetWindowThreadProcessId(root, out var rootPid);
            if (IsExcludedOrUnknown(rootPid))
            {
                Interlocked.Exchange(ref invalidated, 1);
            }
        }
    }

    private bool IsExcludedOrUnknown(uint pid) =>
        ReadApplication(pid) is not { } name || excluded.Contains(name);

    private Rect TargetBounds() => Target.Monitor is { } monitor
        ? new Rect { Left = monitor.Left, Top = monitor.Top, Right = monitor.Right, Bottom = monitor.Bottom }
        : ReadBounds(Target.Handle);

    private static string? ReadApplication(uint pid)
    {
        if (pid == 0)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return NormalizeApplication(process.ProcessName);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Rect ReadBounds(nint window)
    {
        var hasWindow = GetWindowRect(window, out var windowRect) && windowRect.HasArea;
        var hasFrame = DwmGetWindowAttribute(window, 9, out var frame, Marshal.SizeOf<Rect>()) >= 0 && frame.HasArea;
        if (!hasWindow || !hasFrame)
        {
            return hasWindow ? windowRect : hasFrame ? frame : default;
        }

        return new Rect
        {
            Left = Math.Min(windowRect.Left, frame.Left),
            Top = Math.Min(windowRect.Top, frame.Top),
            Right = Math.Max(windowRect.Right, frame.Right),
            Bottom = Math.Max(windowRect.Bottom, frame.Bottom)
        };
    }

    private static CapturePrivacyException Blocked() =>
        new("隐私拦截：排除规则命中或窗口状态发生变化，已跳过整帧。");

    private static CapturePrivacyException WebsiteBlocked() =>
        new("隐私拦截：画面可能含有排除网站，或无法确认浏览器域名，已跳过整帧。");

    private static CapturePrivacyException Unverified() =>
        new("隐私拦截：无法确认截图目标或窗口状态，已跳过整帧。");

    private void Register(uint first, uint last)
    {
        var hook = SetWinEventHook(first, last, 0, callback, 0, 0, 0);
        if (hook == 0)
        {
            throw Unverified();
        }

        hooks.Add(hook);
    }

    public void Dispose()
    {
        foreach (var hook in hooks)
        {
            UnhookWinEvent(hook);
        }

        hooks.Clear();
    }

    private delegate void WindowChanged(nint hook, uint evt, nint window, int objectId, int childId, uint threadId, uint timestamp);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect bounds);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(nint parent, CaptureTargets.WindowCallback callback, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WindowChanged callback, uint pid, uint tid, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeWaitHandle OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint id);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetProcessIdOfThread(Microsoft.Win32.SafeHandles.SafeWaitHandle thread);
}
