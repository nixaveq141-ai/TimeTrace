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
    private const int DisplaySettleMilliseconds = 1500;
    private CancellationTokenSource? capture;
    private string? captureInterruption;
    private WindowsDesktopMonitor? desktopMonitor;
    private HwndSource? windowSource;
    private int? lastDisplayCount;
    private long displayReadyAt;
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
        if (change == DesktopChange.Display)
        {
            InvalidateDisplay("显示配置或缩放发生变化，请重新选择截图目标。");
        }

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
    }

    private DesktopAvailability RefreshDesktopStatus()
    {
        if (desktopMonitor is not { } monitor)
        {
            return DesktopAvailability.SessionNotificationsUnavailable;
        }

        var availability = monitor.Availability;
        CaptureButton.IsEnabled = false;
        if (availability != DesktopAvailability.Ready)
        {
            DesktopStatus.Text = $"桌面状态 · {DescribeAvailability(availability)}";
            InterruptCapture($"{DescribeAvailability(availability)}，本次截图已取消。");
            return availability;
        }

        var displayCount = monitor.DisplayCount;
        if (lastDisplayCount.HasValue && displayCount != lastDisplayCount.Value)
        {
            InvalidateDisplay("显示器数量发生变化，请重新选择截图目标。");
        }

        lastDisplayCount = displayCount;
        var application = monitor.GetForegroundApplication() ?? "未知";
        var idleDuration = monitor.GetIdleDuration();
        var idle = idleDuration is { } duration ? $"{(long)duration.TotalSeconds} 秒" : "未知";
        var settling = Environment.TickCount64 < displayReadyAt;
        var stability = settling ? " · 正在更新显示配置" : "";
        DesktopStatus.Text = $"桌面可用 · 前台 {application} · 无输入 {idle} · {displayCount} 块显示器{stability}";
        CaptureButton.IsEnabled = capture is null && CaptureSelection.Visibility != Visibility.Visible && !settling;
        return availability;
    }

    private void InvalidateDisplay(string reason)
    {
        displayReadyAt = Environment.TickCount64 + DisplaySettleMilliseconds;
        InterruptCapture(reason);
    }

    private void InterruptCapture(string reason)
    {
        if (CaptureSelection.Visibility == Visibility.Visible)
        {
            HideCaptureSelection();
            CaptureStatus.Text = reason;
        }

        if (capture is { IsCancellationRequested: false } attempt)
        {
            captureInterruption = reason;
            CaptureStatus.Text = reason;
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

    private void OpenCaptureSelection(object sender, RoutedEventArgs args)
    {
        RefreshDesktopStatus();
        if (!CaptureButton.IsEnabled)
        {
            return;
        }

        CaptureTargetList.ItemsSource = CaptureTargets.ListDisplays().Concat(CaptureTargets.ListWindows()).ToArray();
        CaptureSelection.Visibility = Visibility.Visible;
        CaptureStatus.Text = "请选择一块显示器或一个窗口。";
        RefreshDesktopStatus();
        if (CaptureSelection.Visibility == Visibility.Visible)
        {
            CaptureTargetList.Focus();
        }
    }

    private void CaptureTargetChanged(object sender, RoutedEventArgs args) =>
        ConfirmCapture.IsEnabled = CaptureTargetList.SelectedItem is CaptureTarget;

    private void CancelSelection(object sender, RoutedEventArgs args)
    {
        HideCaptureSelection();
        CaptureStatus.Text = "已取消截图。";
        RefreshDesktopStatus();
    }

    private void HideCaptureSelection()
    {
        CaptureSelection.Visibility = Visibility.Collapsed;
        CaptureTargetList.ItemsSource = null;
    }

    private async void CaptureSelected(object sender, RoutedEventArgs args)
    {
        var availability = RefreshDesktopStatus();
        if (capture is not null || availability != DesktopAvailability.Ready ||
            Environment.TickCount64 < displayReadyAt || CaptureSelection.Visibility != Visibility.Visible ||
            CaptureTargetList.SelectedItem is not CaptureTarget target)
        {
            return;
        }

        HideCaptureSelection();
        using var attempt = new CancellationTokenSource();
        captureInterruption = null;
        capture = attempt;
        CaptureButton.IsEnabled = false;
        CaptureStatus.Text = "正在截取所选目标。";

        try
        {
            var result = await ScreenCapture.CaptureAsync(target, attempt.Token);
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
