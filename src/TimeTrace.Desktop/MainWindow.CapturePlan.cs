using System.Globalization;
using System.Windows;
using TimeTrace.Core;
using CheckBox = System.Windows.Controls.CheckBox;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private bool? capturePlanWasOpen;

    private CheckBox[] CapturePlanDays() =>
        [PlanSunday, PlanMonday, PlanTuesday, PlanWednesday, PlanThursday, PlanFriday, PlanSaturday];

    private bool IsCapturePlanOpen(DateTimeOffset now) =>
        recordingPreferences.CapturePlan?.Allows(now, TimeZoneInfo.Local) ?? true;

    private void LoadCapturePlan()
    {
        var plan = recordingPreferences.CapturePlan ?? CapturePlan.Default;
        CapturePlanEnabled.IsChecked = plan.Enabled;
        var days = CapturePlanDays();
        for (var day = 0; day < days.Length; day++)
            days[day].IsChecked = plan.IncludesDay((DayOfWeek)day);
        CapturePlanStart.Text = plan.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
        CapturePlanEnd.Text = plan.End.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private void SaveCapturePlanClicked(object sender, RoutedEventArgs args)
    {
        var enabled = CapturePlanEnabled.IsChecked == true;
        var hasStart = TimeOnly.TryParseExact(CapturePlanStart.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var start);
        var hasEnd = TimeOnly.TryParseExact(CapturePlanEnd.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var end);
        var days = CapturePlanDays();
        var mask = 0;
        for (var day = 0; day < days.Length; day++)
            if (days[day].IsChecked == true) mask |= 1 << day;

        var plan = new CapturePlan(enabled, mask, start, end);
        if (!hasStart || !hasEnd || !plan.IsValid)
        {
            if (enabled)
            {
                CapturePlanStatus.Text = "请选择至少一天，并填写不同的起止时间（例如 09:00 和 18:00）。";
                return;
            }
            plan = (recordingPreferences.CapturePlan ?? CapturePlan.Default) with { Enabled = false, Days = mask };
        }
        if (!SaveRecordingPreferences(recordingPreferences with { CapturePlan = plan }))
        {
            CapturePlanStatus.Text = "无法保存采集计划，原设置仍在生效。";
            return;
        }

        LoadCapturePlan();
        ResetSampling();
        if (automaticCapture) InterruptCapture("采集计划已更改，本轮采样已取消。");
        RefreshDesktopStatus();
        RefreshCapturePlanWindow();
        CapturePlanStatus.Text = enabled ? "采集计划已保存。" : "已关闭计划时段限制。";
    }

    private void RefreshCapturePlanWindow()
    {
        var open = IsCapturePlanOpen(DateTimeOffset.UtcNow);
        if (capturePlanWasOpen == open) return;
        capturePlanWasOpen = open;
        ResetSampling();
        RefreshCapturePresentation();
    }
}
