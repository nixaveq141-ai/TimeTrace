using TimeTrace.Core;
using Xunit;

namespace TimeTrace.Tests;

public sealed class FrameDeduplicatorTests
{
    private static readonly ForegroundContext Editor = new(1, "editor", 7);

    [Fact]
    public void StaticFramesReduceRequestsAndTheReviewDoesNotSlide()
    {
        var gate = new FrameDeduplicator();
        var frame = Fingerprint(32, 0);
        var requests = 0;
        for (var seconds = 0; seconds <= 1200; seconds += 120)
        {
            var at = seconds * 1000L;
            if (!gate.IsDuplicate("screen", frame, Editor, at))
            {
                requests++;
                gate.MarkRecognized("screen", frame, Editor, at);
            }
        }

        Assert.Equal(3, requests);
    }

    [Fact]
    public void ChangeInContentForegroundWindowOrDisplayRequiresRecognition()
    {
        var gate = new FrameDeduplicator();
        var baseline = Fingerprint(32, 0);
        gate.MarkRecognized("screen", baseline, Editor, 100);

        Assert.True(gate.IsDuplicate("SCREEN", Fingerprint(32, 1), Editor, 200));
        Assert.False(gate.IsDuplicate("screen", Fingerprint(32, 5), Editor, 200));
        Assert.False(gate.IsDuplicate("screen", Fingerprint(160, 0), Editor, 200));
        Assert.False(gate.IsDuplicate("screen", baseline, Editor with { Window = 2 }, 200));
        Assert.False(gate.IsDuplicate("screen", baseline, Editor with { Revision = 8 }, 200));
        Assert.False(gate.IsDuplicate("screen", baseline, Editor with { Application = "browser" }, 200));
        Assert.False(gate.IsDuplicate("other screen", baseline, Editor, 200));
        gate.Forget("screen");
        Assert.False(gate.IsDuplicate("screen", baseline, Editor, 200));
    }

    private static FrameFingerprint Fingerprint(byte channel, int change)
    {
        var pixels = new byte[FrameFingerprint.Edge * FrameFingerprint.Edge * 4];
        Array.Fill(pixels, channel);
        for (var index = 0; index < change; index++)
        {
            pixels[index * 4] = 200;
        }

        return FrameFingerprint.FromBgra(pixels);
    }
}
