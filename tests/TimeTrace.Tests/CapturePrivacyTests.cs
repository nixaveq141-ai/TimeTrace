using TimeTrace.Storage;
using TimeTrace.Windows.Capture;
using Xunit;
using Rect = TimeTrace.Windows.Capture.CaptureTargets.Rect;

namespace TimeTrace.Tests;

public sealed class CapturePrivacyTests
{
    [Theory]
    [InlineData("  Notepad.EXE  ", "Notepad")]
    [InlineData("WindowsTerminal", "WindowsTerminal")]
    public void UsesExecutableNameWithOptionalSuffix(string input, string expected) =>
        Assert.Equal(expected, CapturePrivacyGuard.NormalizeApplication(input));

    [Fact]
    public void WindowCrossingDisplaysOverlapsBoth()
    {
        var leftDisplay = new Rect { Left = -1920, Right = 0, Bottom = 1080 };
        var primary = new Rect { Right = 2560, Bottom = 1440 };
        var window = new Rect { Left = -30, Right = 40, Top = 100, Bottom = 260 };
        Assert.True(window.Intersects(leftDisplay));
        Assert.True(window.Intersects(primary));
        window.Right = 0;
        Assert.True(window.Intersects(leftDisplay));
        Assert.False(window.Intersects(primary));
    }

    [Fact]
    public void MissingGeometryIsTreatedAsUnverifiedWithActiveRules()
    {
        var target = new CaptureTarget(0, "Unknown", null);
        Assert.Throws<CapturePrivacyException>(() => new CapturePrivacyGuard(target, ["notepad.exe"]));
    }

    [Fact]
    public void ExclusionSettingsRoundTripAndCanBeCleared()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"TimeTrace-tests-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "exclusions.txt");
        var file = new ExcludedApplicationsFile(path);
        try
        {
            Assert.Empty(file.Read());
            file.Save(["notepad.exe", "WindowsTerminal"]);
            Assert.Equal(["notepad.exe", "WindowsTerminal"], new ExcludedApplicationsFile(path).Read());
            file.Save([]);
            Assert.Empty(new ExcludedApplicationsFile(path).Read());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                File.Delete(path);
                Directory.Delete(directory);
            }
        }
    }
}
