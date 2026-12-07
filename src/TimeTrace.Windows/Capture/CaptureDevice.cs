using System.Runtime.InteropServices;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace TimeTrace.Windows.Capture;

internal static class CaptureDevice
{
    private const uint HardwareDriver = 1;
    private const uint BgraSupport = 0x20;
    private const uint D3D11SdkVersion = 7;
    private static readonly Guid DxgiDeviceInterface = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");

    internal static IDirect3DDevice Create()
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(
            0, HardwareDriver, 0, BgraSupport, 0, 0, D3D11SdkVersion, out var device, 0, 0));
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in DxgiDeviceInterface, out var dxgiDevice));
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectable));
                try
                {
                    return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
                }
                finally
                {
                    Marshal.Release(inspectable);
                }
            }
            finally
            {
                Marshal.Release(dxgiDevice);
            }
        }
        finally
        {
            Marshal.Release(device);
        }
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(
        nint adapter, uint driverType, nint software, uint flags, nint featureLevels,
        uint featureLevelCount, uint sdkVersion, out nint device, nint featureLevel, nint immediateContext);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
}
