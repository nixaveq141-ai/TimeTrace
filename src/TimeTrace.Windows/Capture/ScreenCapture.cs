using TimeTrace.Windows.Desktop;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;

namespace TimeTrace.Windows.Capture;

public static class ScreenCapture
{
    public static async Task<Screenshot> CaptureAsync(CapturePrivacyGuard privacy, CancellationToken cancellation = default,
        bool scheduled = false)
    {
        cancellation.ThrowIfCancellationRequested();
        EnsureInputDesktopAvailable();
        if (!GraphicsCaptureSession.IsSupported())
        {
            throw new NotSupportedException("当前 Windows 会话不支持屏幕截图。");
        }

        EnsureCurrentTarget(privacy.Target);
        privacy.EnsureAllowed();
        var item = CaptureItemFactory.Create(privacy.Target);
        EnsureCurrentTarget(privacy.Target);
        using var bitmap = await CaptureFrameAsync(item, privacy, cancellation, scheduled);
        privacy.EnsureAllowed();
        var result = await ScreenshotEncoder.EncodeAsync(bitmap, cancellation, includeFingerprint: scheduled);
        try
        {
            ValidateForDelivery(privacy, cancellation);
            return result;
        }
        catch
        {
            Array.Clear(result.Jpeg);
            throw;
        }
    }

    public static void ValidateForDelivery(CapturePrivacyGuard privacy, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        EnsureInputDesktopAvailable();
        EnsureCurrentTarget(privacy.Target);
        privacy.EnsureAllowed();
    }

    internal static void EnsureCurrentTarget(CaptureTarget target)
    {
        if (!CaptureTargets.IsCurrent(target))
        {
            throw new InvalidOperationException("所选屏幕或窗口已不可用，请重新选择。");
        }
    }

    internal static async Task<SoftwareBitmap> CaptureFrameAsync(
        GraphicsCaptureItem item, CapturePrivacyGuard privacy, CancellationToken cancellation, bool withoutCursor = false)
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
        if (withoutCursor)
        {
            session.IsCursorCaptureEnabled = false;
        }
        var frameReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int targetClosed = 0;
        pool.FrameArrived += OnFrameArrived;
        item.Closed += OnTargetClosed;

        try
        {
            cancellation.ThrowIfCancellationRequested();
            EnsureInputDesktopAvailable();
            EnsureCurrentTarget(privacy.Target);
            privacy.EnsureAllowed();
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

            privacy.EnsureAllowed();
            using var surface = frame.Surface;
            var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, BitmapAlphaMode.Ignore)
                .AsTask(cancellation).ConfigureAwait(false);
            if (Volatile.Read(ref targetClosed) == 0) return bitmap;
            bitmap.Dispose();
            throw new InvalidOperationException("截图目标已关闭。");
        }
        finally
        {
            pool.FrameArrived -= OnFrameArrived;
            item.Closed -= OnTargetClosed;
        }

        void OnFrameArrived(Direct3D11CaptureFramePool sender, object args) => frameReady.TrySetResult();

        void OnTargetClosed(GraphicsCaptureItem sender, object args)
        {
            Interlocked.Exchange(ref targetClosed, 1);
            frameReady.TrySetException(new InvalidOperationException("截图目标已关闭。"));
        }
    }

    private static void EnsureInputDesktopAvailable()
    {
        if (!WindowsDesktopMonitor.CanReadInputDesktop())
        {
            throw new InvalidOperationException("当前无法访问 Windows 输入桌面，请解锁后重试。");
        }
    }
}
