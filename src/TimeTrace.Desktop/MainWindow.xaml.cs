using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using TimeTrace.Windows.Capture;

namespace TimeTrace.Desktop;

public partial class MainWindow : Window
{
    private CancellationTokenSource? capture;

    public MainWindow()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                CancelCapture();
            }
        };
    }

    internal void CancelCapture() => capture?.Cancel();

    private async void CaptureOnce(object sender, RoutedEventArgs args)
    {
        if (capture is not null)
        {
            return;
        }

        using var attempt = new CancellationTokenSource();
        capture = attempt;
        CaptureButton.IsEnabled = false;
        CaptureStatus.Text = "请在 Windows 窗口中选择要截取的屏幕或窗口。";

        try
        {
            var result = await ScreenCapture.PickAndCaptureAsync(new WindowInteropHelper(this).Handle, attempt.Token);
            if (result is null)
            {
                CaptureStatus.Text = "已取消截图。";
                return;
            }

            CaptureStatus.Text = $"截图完成 · {result.Width} × {result.Height} · JPEG {result.Jpeg.Length / 1024.0:0.0} KB";
            Array.Clear(result.Jpeg);
        }
        catch (OperationCanceledException)
        {
            CaptureStatus.Text = "已取消截图。";
        }
        catch (TimeoutException)
        {
            CaptureStatus.Text = "等待截图超时，请确认目标可见后重试。";
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException
                                      or IOException or COMException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Screenshot failed: {error.GetType().Name} (0x{error.HResult:X8})");
            CaptureStatus.Text = error is NotSupportedException or InvalidOperationException
                ? error.Message
                : "无法截取画面，请重新选择屏幕或窗口。";
        }
        finally
        {
            capture = null;
            CaptureButton.IsEnabled = true;
        }
    }
}
