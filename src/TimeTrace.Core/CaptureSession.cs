namespace TimeTrace.Core;

public enum RecordingState { NotStarted, Recording, Paused, Exiting }

// The desktop dispatcher owns state transitions, request admission and result publication.
public sealed class CaptureSession(RecordingState initialState = RecordingState.NotStarted)
{
    private CaptureAttempt? attempt;

    public RecordingState State { get; private set; } = initialState;
    public bool IsBusy => attempt is not null;
    public bool IsCancelling => attempt?.Token.IsCancellationRequested == true;
    public event Action? Changed;

    public void Toggle()
    {
        if (State == RecordingState.Exiting)
        {
            return;
        }

        State = State == RecordingState.Recording ? RecordingState.Paused : RecordingState.Recording;
        if (State == RecordingState.Paused)
        {
            Cancel();
        }

        Changed?.Invoke();
    }

    public CaptureAttempt? TryBegin(bool requiresRecording)
    {
        if (IsBusy || State is RecordingState.Paused or RecordingState.Exiting ||
            (requiresRecording && State != RecordingState.Recording))
        {
            return null;
        }

        attempt = new CaptureAttempt(this);
        Changed?.Invoke();
        return attempt;
    }

    public void Cancel() => attempt?.Cancel();

    public Task Stop()
    {
        if (State != RecordingState.Exiting)
        {
            State = RecordingState.Exiting;
            Cancel();
            Changed?.Invoke();
        }

        return attempt?.Completion ?? Task.CompletedTask;
    }

    public sealed class CaptureAttempt : IDisposable
    {
        private readonly CaptureSession session;
        private readonly CancellationTokenSource cancellation = new();
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal CaptureAttempt(CaptureSession session)
        {
            this.session = session;
            Token = cancellation.Token;
        }

        public CancellationToken Token { get; }
        internal Task Completion => completion.Task;
        internal void Cancel() => cancellation.Cancel();

        public void Dispose()
        {
            if (session.attempt != this)
            {
                return;
            }

            cancellation.Dispose();
            session.attempt = null;
            completion.SetResult();
            session.Changed?.Invoke();
        }
    }
}
