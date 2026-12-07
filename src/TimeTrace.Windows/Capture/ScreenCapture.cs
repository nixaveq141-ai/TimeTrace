using TimeTrace.Windows.Desktop;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using WinRT.Interop;

namespace TimeTrace.Windows.Capture;

public static class ScreenCapture
{
    public static async Task<Screenshot?> PickAndCaptureAsync(nint owner, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        EnsureInputDesktopAvailable();
        if (!GraphicsCaptureSession.IsSupported())
        {
            throw new NotSupportedException("当前 Windows 会话不支持屏幕截图。");
        }

        var picker = new GraphicsCapturePicker();
        InitializeWithWindow.Initialize(picker, owner);
        var item = await AwaitSelectionAsync(picker.PickSingleItemAsync().AsTask(), cancellation);
        if (item is null)
        {
            return null;
        }

        using var bitmap = await CaptureFrameAsync(item, cancellation).ConfigureAwait(false);
        return await ScreenshotEncoder.EncodeAsync(bitmap, cancellation).ConfigureAwait(false);
    }

    internal static async Task<T> AwaitSelectionAsync<T>(Task<T> selection, CancellationToken cancellation)
    {
        // Cancelling the managed wait can leave the Windows picker visible.
        // Keep the caller busy until the picker exits, then reject any invalidated selection.
        try
        {
            return await selection.ConfigureAwait(false);
        }
        finally
        {
            cancellation.ThrowIfCancellationRequested();
        }
    }

    internal static async Task<SoftwareBitmap> CaptureFrameAsync(
        GraphicsCaptureItem item, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        EnsureInputDesktopAvailable();
        var size = item.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new InvalidOperationException("所选目标的尺寸无效，请重新选择。");
        }

        using var device = CaptureDevice.Create();
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        using var session = pool.CreateCaptureSession(item);
        var frameReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pool.FrameArrived += OnFrameArrived;
        item.Closed += OnTargetClosed;

        try
        {
            cancellation.ThrowIfCancellationRequested();
            EnsureInputDesktopAvailable();
            session.StartCapture();
            await frameReady.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation).ConfigureAwait(false);
            using var frame = pool.TryGetNextFrame();
            if (frame is null)
            {
                throw new InvalidOperationException("没有取得有效画面，请重试。");
            }

            if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
            {
                throw new InvalidOperationException("截图时目标尺寸发生变化，请重试。");
            }

            using var surface = frame.Surface;
            return await SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, BitmapAlphaMode.Ignore)
                .AsTask(cancellation).ConfigureAwait(false);
        }
        finally
        {
            pool.FrameArrived -= OnFrameArrived;
            item.Closed -= OnTargetClosed;
        }

        void OnFrameArrived(Direct3D11CaptureFramePool sender, object args) => frameReady.TrySetResult();

        void OnTargetClosed(GraphicsCaptureItem sender, object args) =>
            frameReady.TrySetException(new InvalidOperationException("截图目标已关闭。"));
    }

    private static void EnsureInputDesktopAvailable()
    {
        if (!WindowsDesktopMonitor.CanReadInputDesktop())
        {
            throw new InvalidOperationException("当前无法访问 Windows 输入桌面，请解锁后重试。");
        }
    }
}
