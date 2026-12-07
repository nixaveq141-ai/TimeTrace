using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TimeTrace.Windows.Capture;
using TimeTrace.Windows.Desktop;

namespace TimeTrace.Desktop;

public partial class MainWindow : Window
{
    private CancellationTokenSource? capture;
    private string? captureInterruption;
    private WindowsDesktopMonitor? desktopMonitor;
    private HwndSource? windowSource;
    private int? lastDisplayCount;
    private readonly DispatcherTimer desktopRefresh = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(1)
    };

    public MainWindow()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                CancelCapture();
            }

            RefreshDesktopStatus();
        };
        desktopRefresh.Tick += (_, _) =>
        {
            if (IsVisible || capture is not null)
            {
                RefreshDesktopStatus();
            }
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        windowSource = HwndSource.FromHwnd(handle);
        if (windowSource is null)
        {
            DesktopStatus.Text = "无法连接到 Windows 窗口，暂不能截图。";
            return;
        }

        desktopMonitor = new WindowsDesktopMonitor(handle);
        desktopMonitor.Changed += OnDesktopChanged;
        windowSource.AddHook(ObserveWindowMessage);
        desktopRefresh.Start();
        RefreshDesktopStatus();
    }

    protected override void OnClosed(EventArgs e)
    {
        desktopRefresh.Stop();
        windowSource?.RemoveHook(ObserveWindowMessage);
        desktopMonitor?.Dispose();
        desktopMonitor = null;
        base.OnClosed(e);
    }

    internal void CancelCapture() => InterruptCapture("本次截图已取消。");

    private nint ObserveWindowMessage(nint window, int message, nint parameter, nint data, ref bool handled)
    {
        desktopMonitor?.ObserveWindowMessage(message, parameter);
        return 0;
    }

    private void OnDesktopChanged(DesktopChange change)
    {
        var availability = RefreshDesktopStatus();
        var eventDetail = change switch
        {
            DesktopChange.Session => $"Windows 会话变化 · {DescribeAvailability(availability)}",
            DesktopChange.Power => $"Windows 电源状态变化 · {DescribeAvailability(availability)}",
            DesktopChange.Display => "Windows 显示配置或缩放已变化",
            _ => null
        };
        if (eventDetail is not null)
        {
            DesktopEvent.Text = $"最近系统事件 · {DateTime.Now:HH:mm:ss} · {eventDetail}";
        }

        if (change == DesktopChange.Display)
        {
            InterruptCapture("显示配置或缩放发生变化，请重新选择截图目标。");
        }
    }

    private DesktopAvailability RefreshDesktopStatus()
    {
        if (desktopMonitor is not { } monitor)
        {
            return DesktopAvailability.SessionNotificationsUnavailable;
        }

        var availability = monitor.Availability;
        CaptureButton.IsEnabled = capture is null && availability == DesktopAvailability.Ready;
        if (availability != DesktopAvailability.Ready)
        {
            DesktopStatus.Text = $"桌面状态 · {DescribeAvailability(availability)}";
            InterruptCapture($"{DescribeAvailability(availability)}，本次截图已取消。");
            return availability;
        }

        var displayCount = monitor.DisplayCount;
        if (lastDisplayCount.HasValue && displayCount != lastDisplayCount.Value)
        {
            InterruptCapture("显示器数量发生变化，请重新选择截图目标。");
        }

        lastDisplayCount = displayCount;
        var application = monitor.GetForegroundApplication() ?? "未知";
        var idleDuration = monitor.GetIdleDuration();
        var idle = idleDuration is { } duration ? $"{(long)duration.TotalSeconds} 秒" : "未知";
        DesktopStatus.Text = $"桌面可用 · 前台 {application} · 无输入 {idle} · {displayCount} 块显示器";
        return availability;
    }

    private void InterruptCapture(string reason)
    {
        if (capture is { IsCancellationRequested: false } attempt)
        {
            captureInterruption = reason;
            CaptureStatus.Text = $"{reason} 如果 Windows 选择器仍打开，请先点「取消」。";
            attempt.Cancel();
        }
    }

    private static string DescribeAvailability(DesktopAvailability availability) => availability switch
    {
        DesktopAvailability.Ready => "桌面可用",
        DesktopAvailability.Locked => "Windows 已锁屏",
        DesktopAvailability.Disconnected => "Windows 会话已断开",
        DesktopAvailability.Suspended => "Windows 正在进入睡眠",
        DesktopAvailability.InputDesktopUnavailable => "当前无法访问输入桌面",
        _ => "无法监测 Windows 会话"
    };

    private async void CaptureOnce(object sender, RoutedEventArgs args)
    {
        if (capture is not null || RefreshDesktopStatus() != DesktopAvailability.Ready)
        {
            return;
        }

        using var attempt = new CancellationTokenSource();
        captureInterruption = null;
        capture = attempt;
        CaptureButton.IsEnabled = false;
        CaptureStatus.Text = "请在 Windows 窗口中选择要截取的屏幕或窗口。";

        try
        {
            var result = await ScreenCapture.PickAndCaptureAsync(new WindowInteropHelper(this).Handle, attempt.Token);
            if (result is null)
            {
                CaptureStatus.Text = captureInterruption ?? "已取消截图。";
                return;
            }

            try
            {
                RefreshDesktopStatus();
                attempt.Token.ThrowIfCancellationRequested();
                CaptureStatus.Text = $"截图完成 · {result.Width} × {result.Height} · JPEG {result.Jpeg.Length / 1024.0:0.0} KB";
            }
            finally
            {
                Array.Clear(result.Jpeg);
            }
        }
        catch (OperationCanceledException)
        {
            CaptureStatus.Text = captureInterruption ?? "已取消截图。";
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
            RefreshDesktopStatus();
        }
    }
}
