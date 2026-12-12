using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace TimeTrace.Windows.Capture;

internal static class BrowserWebsiteProbe
{
    private static readonly SemaphoreSlim ProbeGate = new(1, 1);

    internal static bool IsKnownBrowser(string name) => name.ToLowerInvariant() is
        "msedge" or "chrome" or "firefox" or "brave" or "opera" or "opera_gx" or "vivaldi" or "iexplore"
        or "chromium" or "waterfox" or "librewolf" or "arc" or "zen" or "qqbrowser" or "360chrome" or "sogouexplorer";

    internal static string? ReadHost(nint window, uint processId, string browser)
    {
        var id = browser.ToLowerInvariant() switch
        {
            "chrome" => "view_1012",
            "msedge" => "view_1017",
            _ => null
        };
        if (id is null || !ProbeGate.Wait(0)) return null;

        // UIA calls run on a worker thread. A hung provider must not hold the capture pipeline open.
        var read = Task.Run(() =>
        {
            try
            {
                var root = AutomationElement.FromHandle(window);
                var matches = root.FindAll(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.AutomationIdProperty, id),
                    new PropertyCondition(AutomationElement.ClassNameProperty, "OmniboxViewViews"),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.ProcessIdProperty, (int)processId)));
                if (matches.Count != 1) return null;
                var address = matches[0];
                if (address.Current.IsOffscreen || address.Current.HasKeyboardFocus ||
                    !address.TryGetCurrentPattern(ValuePattern.Pattern, out var patternObject) ||
                    patternObject is not ValuePattern pattern)
                    return null;
                var addressHost = WebsiteExclusions.FromBrowserAddress(pattern.Current.Value);
                if (addressHost is null) return null;

                // An unfocused address field can still contain uncommitted text. Verify the active document.
                var documents = root.FindAll(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "RootWebArea"),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
                var topLevel = documents.Cast<AutomationElement>()
                    .Where(document => IsTopLevelDocument(root, document)).Take(2).ToArray();
                if (topLevel.Length != 1 ||
                    !topLevel[0].TryGetCurrentPattern(ValuePattern.Pattern, out var documentObject) ||
                    documentObject is not ValuePattern document)
                    return null;

                var committedHost = WebsiteExclusions.FromBrowserAddress(document.Current.Value);
                return committedHost == addressHost && !address.Current.HasKeyboardFocus ? committedHost : null;
            }
            catch (Exception error) when (error is COMException or ElementNotAvailableException or
                InvalidOperationException or ArgumentException or UnauthorizedAccessException or TimeoutException)
            {
                return null;
            }
            finally { ProbeGate.Release(); }
        });
        return read.Wait(TimeSpan.FromMilliseconds(750)) ? read.GetAwaiter().GetResult() : null;
    }

    private static bool IsTopLevelDocument(AutomationElement root, AutomationElement document)
    {
        var walker = TreeWalker.RawViewWalker;
        for (var parent = walker.GetParent(document); parent is not null; parent = walker.GetParent(parent))
        {
            if (parent.Current.ControlType == ControlType.Document) return false;
            if (parent.Equals(root)) return true;
        }
        return false;
    }
}
