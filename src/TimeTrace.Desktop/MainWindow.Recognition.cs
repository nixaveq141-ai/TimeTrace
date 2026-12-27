using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using TimeTrace.Core;
using TimeTrace.Models;
using TimeTrace.Storage;
using TimeTrace.Windows.Capture;
using TimeTrace.Windows.Security;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private readonly string historyPath;
    private SqliteHistory? history;

    private SqliteHistory History => history ??= new SqliteHistory(historyPath, commandTimeout: 1);

    private CaptureEvent CreateRecognitionSource(CaptureTarget target, string? application, string[] excluded, string trigger)
    {
        var observation = ObserveCaptureTarget(target);
        return new CaptureEvent(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, TimeZoneInfo.Local.Id,
            CaptureEventTypes.Sample, ActivityOrigins.Screenshot, AllowedApplication(application, excluded), target.DisplayId, trigger)
        { ObservationId = observation };
    }

    private static bool IsExcludedApplication(string? application, string[] rules) =>
        application is not null && rules.Any(name =>
            CapturePrivacyGuard.NormalizeApplication(name).Equals(application, StringComparison.OrdinalIgnoreCase));

    private static string? AllowedApplication(string? application, string[] excluded)
    {
        if (application is not { Length: > 0 and <= 80 } || application.Any(ch => !char.IsLetterOrDigit(ch) && ch is not ('.' or '-' or '_')) ||
            application.Equals("TimeTrace.Desktop", StringComparison.OrdinalIgnoreCase) ||
            IsExcludedApplication(application, excluded))
        {
            application = null;
        }

        return application;
    }

    private async Task<(RecognizedSample Sample, string Feedback)> RecognizeScreenshotAsync(ModelProfile profile,
        Screenshot image, CaptureEvent source, Action validate, CancellationToken token)
    {
        IReadOnlyList<ActivityRecord> recent = [];
        if (source.Application is { } application)
        {
            try { recent = History.GetRecentRecognition(application, source.OccurredAt); }
            catch (Exception error) when (IsHistoryFailure(error)) { Debug.WriteLine(error.GetType().Name); }
        }

        ActivityRecognition? recognition = null;
        string feedback;
        try
        {
            await ollama.EnsureRunningAsync(profile, token);
            var key = profile.Provider == ModelProvider.Cloud && profile.CredentialId is { } id
                ? new WindowsCredentialStore().Read(ModelSettingsView.CredentialName(id)) : null;
            using var models = ollama.CreateActivityConnection(profile);
            recognition = await models.RecognizeActivityAsync(profile, image.Jpeg, key,
                source.Application, recent, validate, token);
            var label = recognition.Category switch
            {
                ActivityCategories.Work => "工作",
                ActivityCategories.Study => "学习",
                ActivityCategories.Life => "娱乐／生活",
                ActivityCategories.Other => "其他",
                _ => "待确认"
            };
            feedback = $"识别结果 · {label} · {recognition.Summary}";
        }
        catch (Exception error) when (error is ModelTestException or Win32Exception or ArgumentException or InvalidOperationException)
        {
            var issue = error is ModelTestException modelError ? modelError.Issue.ToString() :
                error switch { Win32Exception => profile.ManagedLocally ? "LocalRuntimeUnavailable" : "CredentialUnavailable",
                    InvalidOperationException => "LocalRuntimeUnavailable", _ => "InvalidProfile" };
            source = source with { Type = CaptureEventTypes.Failed, ReasonCode = $"{source.ReasonCode}/Model.{issue}" };
            feedback = error is InvalidOperationException ? error.Message : DescribeCaptureFailure(error);
        }

        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        validate();
        return (new RecognizedSample(source, recognition), feedback);
    }

    private (bool Saved, string Feedback) SaveRecognition(string id, IReadOnlyList<RecognizedSample> samples, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var saved = History.TryAddRecognition(id, samples);
            if (saved) RequestOverviewRefresh(force: true);
            return (saved, saved ? "已保存到本地活动记录。" : "本次活动未重复写入。");
        }
        catch (Exception error) when (IsHistoryFailure(error))
        {
            Debug.WriteLine(error.GetType().Name);
            return (false, "无法保存本次活动，请检查本地记录库。");
        }
    }

    private static bool IsHistoryFailure(Exception error) =>
        error is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException;
}
