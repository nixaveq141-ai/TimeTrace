using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class CaptureSessionTests
{
    [Fact]
    public void PauseCancelsTheCurrentAttemptAndResumeCannotReviveIt()
    {
        var capture = new CaptureSession();
        Assert.Equal(RecordingState.NotStarted, capture.State);
        Assert.Null(capture.TryBegin(requiresRecording: true));
        using (var diagnostic = capture.TryBegin(requiresRecording: false))
        {
            Assert.NotNull(diagnostic);
        }

        capture.Toggle();
        using var first = capture.TryBegin(requiresRecording: true);
        Assert.NotNull(first);
        Assert.Null(capture.TryBegin(requiresRecording: true));
        capture.Toggle();
        Assert.Equal(RecordingState.Paused, capture.State);
        Assert.True(first.Token.IsCancellationRequested);
        Assert.Null(capture.TryBegin(requiresRecording: false));

        capture.Toggle();
        Assert.Equal(RecordingState.Recording, capture.State);
        Assert.True(first.Token.IsCancellationRequested);
        Assert.Null(capture.TryBegin(requiresRecording: true));
        first.Dispose();

        using var next = capture.TryBegin(requiresRecording: true);
        Assert.NotNull(next);
        Assert.False(next.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task StopRejectsNewWorkAndWaitsForTheCancelledAttemptToCleanUp()
    {
        var capture = new CaptureSession(RecordingState.Recording);
        using var pending = capture.TryBegin(requiresRecording: true);
        Assert.NotNull(pending);
        var stopped = capture.Stop();
        Assert.False(stopped.IsCompleted);
        Assert.Equal(RecordingState.Exiting, capture.State);
        Assert.True(pending.Token.IsCancellationRequested);
        Assert.Null(capture.TryBegin(requiresRecording: false));
        capture.Toggle();
        Assert.Equal(RecordingState.Exiting, capture.State);
        Assert.Same(stopped, capture.Stop());

        pending.Dispose();
        await stopped.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(capture.IsBusy);
    }

    [Fact]
    public void PreferencesRestoreRecordingAndPauseOnlyWhenExplicitlyEnabled()
    {
        var path = Path.Combine(Path.GetTempPath(), $"TimeTrace-recording-{Guid.NewGuid():N}.json");
        try
        {
            var file = new RecordingPreferencesFile(path);
            Assert.Equal(RecordingState.NotStarted, file.Read().InitialState);
            file.Save(new RecordingPreferences(true, RecordingState.Recording));
            Assert.Equal(RecordingState.Recording, new RecordingPreferencesFile(path).Read().InitialState);
            file.Save(new RecordingPreferences(true, RecordingState.Paused));
            Assert.Equal(RecordingState.Paused, new RecordingPreferencesFile(path).Read().InitialState);
            file.Save(new RecordingPreferences(false, RecordingState.Recording));
            Assert.Equal(RecordingState.NotStarted, new RecordingPreferencesFile(path).Read().InitialState);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
