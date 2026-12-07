using TimeTrace.Windows.Capture;
using Xunit;

namespace TimeTrace.Tests;

public sealed class CaptureSelectionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("previous display")]
    public async Task InvalidatedSelectionWaitsForPickerAndDiscardsItsResult(string? selection)
    {
        using var cancellation = new CancellationTokenSource();
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = ScreenCapture.AwaitSelectionAsync(picker.Task, cancellation.Token);

        cancellation.Cancel();
        Assert.False(result.IsCompleted);

        picker.SetResult(selection);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result);
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public async Task ValidSelectionCanProceedToCapture()
    {
        var selection = new object();
        var result = await ScreenCapture.AwaitSelectionAsync(
            Task.FromResult(selection), TestContext.Current.CancellationToken);

        Assert.Same(selection, result);
    }
}
