using Microsoft.Win32;

namespace TimeTrace.Windows;

public sealed class StartupRegistration(string executable)
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TimeTrace";
    private readonly string command = $"\"{executable}\"";

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable) || command.Length > 260)
        {
            throw new InvalidOperationException("启动项需要一个有效的 TimeTrace 可执行文件路径，完整命令不可超过 260 个字符。");
        }

        using var startup = Registry.CurrentUser.CreateSubKey(RunKey);
        startup.SetValue(ValueName, command, RegistryValueKind.String);
    }
}
