using System.Windows.Threading;
using TimeTrace.Core;
using TimeTrace.Windows.Capture;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private const long PendingLifetime = 30_000;
    private const long FrameLifetime = 120_000;
    private readonly Func<CapturePrivacyGuard, CancellationToken, Task<Screenshot>> captureScheduledFrame;
    private readonly LatestPendingBatch<SampleBatch> pendingSamples = new();
    private readonly FrameDeduplicator fingerprints = new();
    private CaptureSession.CaptureAttempt? scheduledAttempt;
    private bool collectingSamples;
    private bool processingSamples;
    private long foregroundRevision;
    private bool automaticCapture => scheduledAttempt is not null;

    private void ResetSampling()
    {
        samplingSchedule.Reset();
        pendingSamples.Clear();
        fingerprints.Clear();
        lastCaptureOutcome = CaptureOutcome.None;
        lastCaptureOutcomeAt = long.MinValue;
    }

    private async Task CollectScheduledBatchAsync(CaptureTarget target, ModelProfile profile,
        string[] rules, long observedAt)
    {
        if (scheduledAttempt is null)
        {
            captureInterruption = null;
            scheduledAttempt = Recording.TryBegin(requiresRecording: true);
        }
        if (scheduledAttempt is not { } attempt)
        {
            return;
        }

        collectingSamples = true;
        // The collection in progress occupies the pending slot.
        pendingSamples.Clear();
        SampleBatch? batch = new(profile, observedAt);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
        var remaining = observedAt + FrameLifetime - Environment.TickCount64;
        if (remaining <= 0) deadline.Cancel();
        else deadline.CancelAfter(TimeSpan.FromMilliseconds(remaining));
        try
        {
            EnsureScheduledEligible(profile, deadline.Token);
            var context = new ForegroundContext(desktopMonitor!.ForegroundWindow,
                desktopMonitor.GetForegroundApplication(), foregroundRevision);
            await CollectSampleAsync(batch, target, rules, context, deadline.Token);

            deadline.Token.ThrowIfCancellationRequested();
            if (batch.Frames.Count == 0)
            {
                PublishBatch(batch);
            }
            else if (observedAt + PendingLifetime > Environment.TickCount64 || !processingSamples)
            {
                pendingSamples.Replace(batch, observedAt + (processingSamples ? PendingLifetime : FrameLifetime));
                batch = null;
            }
            else
            {
                AutomaticResult.Text = "本轮待处理画面已过期。";
            }
        }
        catch (OperationCanceledException)
        {
            AutomaticResult.Text = attempt.Token.IsCancellationRequested
                ? captureInterruption ?? "已取消定时采样。" : "本轮采样已过期。";
        }
        finally
        {
            batch?.Dispose();
            collectingSamples = false;
            if (!processingSamples)
            {
                await DrainSamplesAsync(attempt);
            }
        }
    }

    private async Task CollectSampleAsync(SampleBatch batch, CaptureTarget target, string[] rules,
        ForegroundContext context, CancellationToken token)
    {
        var capturedAt = Environment.TickCount64;
        var source = CreateRecognitionSource(target, context.Application, rules, "ScheduledForeground");
        if (source.ObservationId is null)
        {
            batch.Results.Add("无法确认当前前台活动，已跳过识别。");
            return;
        }
        CapturePrivacyGuard? privacy = null;
        Screenshot? image = null;
        try
        {
            privacy = new CapturePrivacyGuard(target, rules, excludedWebsites);
            image = await captureScheduledFrame(privacy, token);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            EnsureScheduledEligible(batch.Profile, token);
            ScreenCapture.ValidateForDelivery(privacy, token);
            if (source.ObservationId != ObserveCaptureTarget(target))
            {
                batch.Results.Add("取帧期间前台窗口已切换，已跳过识别。");
                return;
            }
            if (fingerprints.IsDuplicate(target.DisplayId!, image.Fingerprint!, context, capturedAt))
            {
                batch.Results.Add($"{target.Label} · 画面无明显变化，已跳过识别。");
                return;
            }

            batch.Frames.Enqueue(new SampleFrame(target, image, privacy, context, capturedAt, source));
            image = null;
            privacy = null;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (Exception error) when (IsCaptureFailure(error))
        {
            fingerprints.Forget(target.DisplayId!);
            SaveCaptureBoundary(source, error);
            batch.NoteOutcome(error is CapturePrivacyException ? CaptureOutcome.PrivacyBlocked : CaptureOutcome.CaptureFailed);
            batch.Results.Add($"{target.Label} · {DescribeCaptureFailure(error)}");
        }
        finally
        {
            if (image is not null)
            {
                Array.Clear(image.Jpeg);
            }

            privacy?.Dispose();
        }
    }

    private async Task DrainSamplesAsync(CaptureSession.CaptureAttempt attempt)
    {
        processingSamples = true;
        try
        {
            while (pendingSamples.Take(Environment.TickCount64) is { } batch)
            {
                using (batch)
                {
                    await ProcessSampleBatchAsync(batch, attempt.Token);
                }
            }
        }
        finally
        {
            processingSamples = false;
            if (!collectingSamples)
            {
                pendingSamples.Clear();
                scheduledAttempt = null;
                attempt.Dispose();
            }
        }
    }

    private async Task ProcessSampleBatchAsync(SampleBatch batch, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var remaining = batch.ObservedAt + FrameLifetime - Environment.TickCount64;
        deadline.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(0, remaining)));
        var token = deadline.Token;
        try
        {
            if (remaining <= 0)
            {
                AutomaticResult.Text = "本轮待处理画面已过期。";
                return;
            }

            var samples = new List<RecognizedSample>();
            var recognizedFrames = new List<(string Display, FrameFingerprint Fingerprint, ForegroundContext Context, long At)>();
            foreach (var frame in batch.Frames)
            {
                try
                {
                    string result;
                    try
                    {
                        // Drain already-queued privacy and desktop notifications before using the waiting frame.
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        ValidateFrame();
                        if (fingerprints.IsDuplicate(frame.Target.DisplayId!, frame.Image.Fingerprint!, frame.Context, frame.ObservedAt))
                        {
                            result = "画面无明显变化，已跳过识别。";
                        }
                        else
                        {
                            AutomaticResult.Text = $"正在识别 · {frame.Target.Label}";
                            var recognition = await RecognizeScreenshotAsync(batch.Profile, frame.Image, frame.Source, ValidateFrame, token);
                            token.ThrowIfCancellationRequested();
                            samples.Add(recognition.Sample);
                            if (recognition.Sample.Recognition is not null)
                            {
                                recognizedFrames.Add((frame.Target.DisplayId!, frame.Image.Fingerprint!, frame.Context, frame.ObservedAt));
                                batch.NoteOutcome(CaptureOutcome.Success);
                            }
                            else
                            {
                                fingerprints.Forget(frame.Target.DisplayId!);
                                batch.NoteOutcome(CaptureOutcome.ModelFailed);
                            }
                            result = recognition.Feedback;
                        }
                    }
                    catch (Exception) when (token.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(token);
                    }
                    catch (Exception error) when (IsCaptureFailure(error))
                    {
                        fingerprints.Forget(frame.Target.DisplayId!);
                        SaveCaptureBoundary(frame.Source, error);
                        batch.NoteOutcome(error is CapturePrivacyException ? CaptureOutcome.PrivacyBlocked : CaptureOutcome.CaptureFailed);
                        result = DescribeCaptureFailure(error);
                    }

                    batch.Results.Add($"{frame.Target.Label} · {result}");

                    void ValidateFrame()
                    {
                        if (Environment.TickCount64 >= batch.ObservedAt + FrameLifetime)
                        {
                            deadline.Cancel();
                        }

                        EnsureScheduledEligible(batch.Profile, token);
                        ScreenCapture.ValidateForDelivery(frame.Privacy, token);
                    }
                }
                finally { Array.Clear(frame.Image.Jpeg); }
            }

            token.ThrowIfCancellationRequested();
            if (samples.Count > 0)
            {
                EnsureScheduledEligible(batch.Profile, token);
                foreach (var frame in batch.Frames.Where(frame => samples.Any(sample => sample.Source.Id == frame.Source.Id)))
                {
                    try { ScreenCapture.ValidateForDelivery(frame.Privacy, token); }
                    catch (Exception error) when (IsCaptureFailure(error) && !token.IsCancellationRequested)
                    {
                        SaveCaptureBoundary(frame.Source, error);
                        batch.NoteOutcome(error is CapturePrivacyException ? CaptureOutcome.PrivacyBlocked : CaptureOutcome.CaptureFailed);
                        batch.Results.Clear();
                        batch.Results.Add(DescribeCaptureFailure(error));
                        PublishBatch(batch);
                        return;
                    }
                }
                var saved = SaveRecognition(batch.Id, samples, token);
                batch.Results.Add(saved.Feedback);
                if (!saved.Saved) batch.NoteOutcome(CaptureOutcome.StorageFailed);
                if (saved.Saved)
                {
                    foreach (var frame in recognizedFrames)
                    {
                        fingerprints.MarkRecognized(frame.Display, frame.Fingerprint, frame.Context, frame.At);
                    }
                }
            }
            PublishBatch(batch);
        }
        catch (OperationCanceledException)
        {
            AutomaticResult.Text = cancellation.IsCancellationRequested
                ? captureInterruption ?? "已取消定时识别。" : "本轮画面已过期。";
        }
    }

    private void EnsureScheduledEligible(ModelProfile profile, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RefreshDesktopStatus();
        var reason = profile != modelSettings?.Vision ? "视觉模型设置已更改，本轮采样已取消。" : AutomaticBlockReason(profile);
        if (reason is not null)
        {
            InterruptCapture(reason);
        }

        token.ThrowIfCancellationRequested();
    }

    private void PublishBatch(SampleBatch batch)
    {
        AutomaticResult.Text = $"最近采样 · {batch.LocalTime:HH:mm:ss}\n{string.Join(Environment.NewLine, batch.Results)}";
        NoteCaptureOutcome(batch.Outcome, batch.ObservedAt);
    }

    private sealed class SampleBatch(ModelProfile profile, long observedAt) : IDisposable
    {
        internal string Id { get; } = Guid.NewGuid().ToString("N");
        internal ModelProfile Profile { get; } = profile;
        internal long ObservedAt { get; } = observedAt;
        internal DateTime LocalTime { get; } = DateTime.Now;
        internal Queue<SampleFrame> Frames { get; } = new();
        internal List<string> Results { get; } = [];
        internal CaptureOutcome Outcome { get; private set; }

        internal void NoteOutcome(CaptureOutcome outcome)
        {
            if ((int)outcome > (int)Outcome) Outcome = outcome;
        }

        public void Dispose()
        {
            while (Frames.TryDequeue(out var frame))
            {
                frame.Dispose();
            }
        }
    }

    private sealed record SampleFrame(CaptureTarget Target, Screenshot Image, CapturePrivacyGuard Privacy,
        ForegroundContext Context, long ObservedAt, CaptureEvent Source) : IDisposable
    {
        public void Dispose()
        {
            Array.Clear(Image.Jpeg);
            Privacy.Dispose();
        }
    }
}
