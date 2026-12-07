using System.Runtime.InteropServices;
using Windows.Graphics.Capture;

namespace TimeTrace.Windows.Capture;

internal static class CaptureItemFactory
{
    internal static GraphicsCaptureItem Create(CaptureTarget target)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        var interopId = typeof(ICaptureItemInterop).GUID;
        var itemId = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");

        Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out var name));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, in interopId, out var factory));
            try
            {
                var interop = (ICaptureItemInterop)Marshal.GetObjectForIUnknown(factory);
                try
                {
                    var item = target.Monitor is null
                        ? interop.CreateForWindow(target.Handle, in itemId)
                        : interop.CreateForMonitor(target.Handle, in itemId);
                    try
                    {
                        return GraphicsCaptureItem.FromAbi(item);
                    }
                    finally
                    {
                        Marshal.Release(item);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(interop);
                }
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureItemInterop
    {
        nint CreateForWindow(nint window, in Guid iid);
        nint CreateForMonitor(nint monitor, in Guid iid);
    }

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out nint name);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint name);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
}
