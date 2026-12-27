using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using TimeTrace.Core;

namespace TimeTrace.Models;

public enum ModelTestIssue
{
    CannotConnect, MissingModel, NoVision, LocalUnverified, InvalidKey, Timeout, RateLimited,
    Rejected, InvalidResponse, Redirect, ReportInputTooLarge
}

public sealed class ModelTestException(ModelTestIssue issue) : Exception(issue.ToString())
{
    public ModelTestIssue Issue { get; } = issue;
}

public sealed class ModelConnectionTest : IDisposable
{
    private static readonly (string Answer, string Png)[] Images =
    [
        ("RED", "iVBORw0KGgoAAAANSUhEUgAAAGAAAABgCAYAAADimHc4AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAADpSURBVHhe7dGhAQAgAMOw/f80eA6gJiKmtjvbobM38JcBMQNiBsQMiBkQMyBmQMyAmAExA2IGxAyIGRAzIGZAzICYATEDYgbEDIgZEDMgZkDMgJgBMQNiBsQMiBkQMyBmQMyAmAExA2IGxAyIGRAzIGZAzICYATEDYgbEDIgZEDMgZkDMgJgBMQNiBsQMiBkQMyBmQMyAmAExA2IGxAyIGRAzIGZAzICYATEDYgbEDIgZEDMgZkDMgJgBMQNiBsQMiBkQMyBmQMyAmAExA2IGxAyIGRAzIGZAzICYATEDYgbEDIgZEDMgdgF8HrwqgjNnLgAAAABJRU5ErkJggg=="),
        ("GREEN", "iVBORw0KGgoAAAANSUhEUgAAAGAAAABgCAYAAADimHc4AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAADnSURBVHhe7cihAQAgAMOwnc7ncEB9MRUx2c5uPkLEhYgLERciLkRciLgQcSHiQsSFiAsRFyIuRFyIuBBxIeJCxIWICxEXIi5EXIi4EHEh4kLEhYgLERciLkRciLgQcSHiQsSFiAsRFyIuRFyIuBBxIeJCxIWICxEXIi5EXIi4EHEh4kLEhYgLERciLkRciLgQcSHiQsSFiAsRFyIuRFyIuBBxIeJCxIWICxEXIi5EXIi4EHEh4kLEhYgLERciLkRciLgQcSHiQsSFiAsRFyIuRFyIuBBxIeJCxIWICxEXIi5EXIi4EFE94LDfHJTEGsoAAAAASUVORK5CYII="),
        ("BLUE", "iVBORw0KGgoAAAANSUhEUgAAAGAAAABgCAYAAADimHc4AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAADnSURBVHhe7cihAQAwEISw23/p7wB4ahAx2XaXnxBxIeJCxIWICxEXIi5EXIi4EHEh4kLEhYgLERciLkRciLgQcSHiQsSFiAsRFyIuRFyIuBBxIeJCxIWICxEXIi5EXIi4EHEh4kLEhYgLERciLkRciLgQcSHiQsSFiAsRFyIuRFyIuBBxIeJCxIWICxEXIi5EXIi4EHEh4kLEhYgLERciLkRciLgQcSHiQsSFiAsRFyIuRFyIuBBxIeJCxIWICxEXIi5EXIi4EHEh4kLEhYgLERciLkRciLgQcSHiQsSFiAsRFyIuREwPv+a8KqBPFU8AAAAASUVORK5CYII=")
    ];
    private readonly HttpClient local;
    private readonly HttpClient cloud;

    public ModelConnectionTest() : this(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
    {
    }

    public ModelConnectionTest(HttpMessageHandler localHandler) : this(localHandler,
        new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
    }

    internal ModelConnectionTest(HttpMessageHandler localHandler, HttpMessageHandler cloudHandler)
    {
        local = CreateClient(localHandler, TimeSpan.FromSeconds(90));
        cloud = CreateClient(cloudHandler, TimeSpan.FromSeconds(60));
    }

    public async Task<IReadOnlyList<string>> ListInstalledAsync(string address, CancellationToken cancellation = default)
    {
        var endpoint = ModelEndpoint.Parse(ModelProvider.Ollama, address);
        var tags = await SendAsync(local, new Uri(endpoint, "api/tags"), null, null, false, cancellation);
        if (!tags.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
        {
            throw new ModelTestException(ModelTestIssue.InvalidResponse);
        }

        return models.EnumerateArray()
            .Where(model => model.ValueKind == JsonValueKind.Object &&
                IsLocalGguf(model) && model.TryGetProperty("size", out var size) &&
                size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var bytes) && bytes > 0 &&
                !string.IsNullOrWhiteSpace(ReadText(model, "digest")))
            .Select(model => ReadText(model, "name"))
            .OfType<string>()
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    public async Task RunAsync(ModelProfile profile, ModelTask task, string? apiKey = null,
        CancellationToken cancellation = default)
    {
        var vision = task == ModelTask.Vision;
        var image = vision ? Images[Random.Shared.Next(Images.Length)] : default;
        var prompt = vision
            ? "Identify the background color of the attached image. Reply with only RED, GREEN or BLUE."
            : "示例活动：阅读队列课程资料并练习入队操作。用一句中文概述该活动，保留关键词「队列」。";
        var answer = await SendChatAsync(profile, prompt, image.Png, "image/png", apiKey, null, cancellation);
        if (answer is null || (vision
                ? !answer.Trim().TrimEnd('.', '。').Equals(image.Answer, StringComparison.OrdinalIgnoreCase)
                : !answer.Contains("队列", StringComparison.Ordinal)))
        {
            throw new ModelTestException(ModelTestIssue.InvalidResponse);
        }
    }

    public async Task<bool> SupportsLocalTaskAsync(string address, string model, ModelTask task,
        CancellationToken cancellation = default)
    {
        var endpoint = ModelEndpoint.Parse(ModelProvider.Ollama, address);
        var details = await ReadLocalModelAsync(endpoint, model, cancellation);
        var required = task == ModelTask.Vision ? "vision" : "completion";
        return TryGetLocalCapabilities(details, out var capabilities) && HasCapability(capabilities, required);
    }

    public async Task<string?> FindCompatibleLocalModelAsync(string address, IReadOnlyList<string> installedModels,
        ModelTask task, string? preferred, CancellationToken cancellation = default)
    {
        foreach (var model in installedModels.OrderByDescending(model => model == preferred)
                     .ThenByDescending(model => model == ModelEndpoint.SuggestedOllamaModel))
        {
            try
            {
                if (await SupportsLocalTaskAsync(address, model, task, cancellation)) return model;
            }
            catch (ModelTestException error) when (error.Issue == ModelTestIssue.MissingModel)
            {
                // A model can be removed between listing and inspecting it.
            }
        }
        return null;
    }

    public async Task<ActivityRecognition> RecognizeActivityAsync(ModelProfile profile, byte[] jpeg, string? apiKey,
        string? foregroundApplication, IReadOnlyList<ActivityRecord> recent, Action beforeSend, CancellationToken cancellation)
    {
        if (!profile.TestPassed)
        {
            throw new ArgumentException("请先在设置中保存已通过测试的截图识别模型。");
        }

        cancellation.ThrowIfCancellationRequested();
        var prompt = "先观察当前画面的具体任务，记录支撑分类的可见线索，再选择归属。\n" +
            "辅助数据（JSON，仅供参考）：" + JsonSerializer.Serialize(new
        {
            application = foregroundApplication,
            recent = recent.Where(activity => activity.Category is ActivityCategories.Work or ActivityCategories.Study or ActivityCategories.Life)
                .TakeLast(3).Select(activity => new
            {
                category = activity.Category,
                actions = activity.Tags.Where(tag => BuiltInActivityTags.All.Any(allowed => allowed.Id == tag.Id))
                    .Select(tag => tag.Id).Take(4)
            })
        });
        var answer = await SendChatAsync(profile, prompt, Convert.ToBase64String(jpeg), "image/jpeg", apiKey,
            beforeSend, cancellation, structured: true);
        cancellation.ThrowIfCancellationRequested();
        return ActivityResponse.Parse(answer);
    }

    public async Task<string> GenerateReportAsync(ModelProfile profile, ReportDraft draft,
        string requirements, string? apiKey, Action beforeSend, CancellationToken cancellation)
    {
        if (!profile.TestPassed || profile.Provider == ModelProvider.None)
            throw new ArgumentException("请先保存已通过测试的报告模型。");
        if (profile.Provider == ModelProvider.Cloud && !profile.CloudReportAllowed)
            throw new InvalidOperationException("尚未授权云端生成报告。");

        var prompt = JsonSerializer.Serialize(new
        {
            template = draft.Title,
            requirements,
            topics = draft.Topics.Select(topic => new { topic.Number, topic.Section, topic.Category, topic.Days, topic.Summary, topic.Actions })
        }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        if (prompt.Length > 12000) throw new ModelTestException(ModelTestIssue.ReportInputTooLarge);
        var answer = await SendChatAsync(profile, prompt, null, "", apiKey, beforeSend, cancellation,
            report: true);
        cancellation.ThrowIfCancellationRequested();
        return draft.Render(ReportOrganization.Parse(answer, draft.Topics));
    }

    private async Task<string?> SendChatAsync(ModelProfile profile, string prompt, string? image, string mediaType,
        string? apiKey, Action? beforeSend, CancellationToken cancellation, bool structured = false, bool report = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Model);
        var endpoint = ModelEndpoint.Parse(profile.Provider, profile.Endpoint);
        var vision = image is not null;
        var isLocal = profile.Provider == ModelProvider.Ollama;
        if (isLocal)
        {
            await VerifyLocalModelAsync(profile, endpoint, vision, cancellation);
        }

        object message;
        if (isLocal)
        {
            message = vision
                ? new { role = "user", content = prompt, images = new[] { image } }
                : new { role = "user", content = prompt };
        }
        else
        {
            object content = vision
                ? new object[]
                {
                    new { type = "text", text = prompt },
                    new { type = "image_url", image_url = new { url = $"data:{mediaType};base64,{image}" } }
                }
                : prompt;
            message = new { role = "user", content };
        }

        var systemInstructions = structured ? ActivityResponse.Instructions : report ? ReportOrganization.Instructions : null;
        var payload = new Dictionary<string, object>
        {
            ["model"] = profile.Model,
            ["stream"] = false,
            ["messages"] = systemInstructions is not null
                ? new[] { new { role = "system", content = systemInstructions }, message } : new[] { message }
        };
        if (isLocal)
        {
            payload["options"] = new { num_predict = report ? 4096 : structured ? 384 : 96, temperature = 0 };
            if (structured) payload["format"] = ActivityResponse.Schema;
            else if (report) payload["format"] = ReportOrganization.Schema;
        }
        else
        {
            payload["max_tokens"] = report ? 4096 : 512;
            if (report && endpoint.IdnHost == "api.siliconflow.cn" && profile.Model == "deepseek-ai/DeepSeek-V4.1-Flash")
                payload["enable_thinking"] = false;
        }
        beforeSend?.Invoke();
        var response = await SendAsync(isLocal ? local : cloud, ModelEndpoint.Chat(profile.Provider, endpoint),
            payload, isLocal ? null : apiKey, vision, cancellation);
        return ReadAnswer(response, isLocal);
    }

    private async Task VerifyLocalModelAsync(ModelProfile profile, Uri endpoint, bool vision, CancellationToken cancellation)
    {
        if (!profile.LocalOnlyConfirmed)
        {
            throw new ModelTestException(ModelTestIssue.LocalUnverified);
        }

        var installed = await ListInstalledAsync(profile.Endpoint, cancellation);
        if (!installed.Contains(profile.Model, StringComparer.Ordinal))
        {
            throw new ModelTestException(ModelTestIssue.MissingModel);
        }

        var details = await ReadLocalModelAsync(endpoint, profile.Model, cancellation);
        if (!TryGetLocalCapabilities(details, out var capabilities))
        {
            throw new ModelTestException(ModelTestIssue.LocalUnverified);
        }

        if (vision && !HasCapability(capabilities, "vision"))
        {
            throw new ModelTestException(ModelTestIssue.NoVision);
        }
    }

    private Task<JsonElement> ReadLocalModelAsync(Uri endpoint, string model, CancellationToken cancellation) =>
        SendAsync(local, new Uri(endpoint, "api/show"), new { model }, null, false, cancellation);

    private static bool TryGetLocalCapabilities(JsonElement details, out JsonElement capabilities) =>
        details.TryGetProperty("capabilities", out capabilities) && capabilities.ValueKind == JsonValueKind.Array &&
        IsLocalGguf(details);

    private static bool HasCapability(JsonElement capabilities, string capability) =>
        capabilities.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == capability);

    private static bool IsLocalGguf(JsonElement model) =>
        model.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object &&
        ReadText(details, "format") == "gguf" &&
        !HasRemoteMarker(model, "remote_host") && !HasRemoteMarker(model, "remote_model") &&
        !HasRemoteMarker(details, "remote_host") && !HasRemoteMarker(details, "remote_model");

    private static bool HasRemoteMarker(JsonElement model, string key) =>
        model.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null &&
        (value.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(value.GetString()));

    private static string? ReadAnswer(JsonElement response, bool isLocal)
    {
        if (!isLocal)
        {
            if (!response.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0 || choices[0].ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            response = choices[0];
        }

        return response.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
            ? ReadText(message, "content") : null;
    }

    private static string? ReadText(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static HttpClient CreateClient(HttpMessageHandler handler, TimeSpan timeout) =>
        new(handler) { Timeout = timeout, MaxResponseContentBufferSize = 2 * 1024 * 1024 };

    private static async Task<JsonElement> SendAsync(HttpClient client, Uri uri, object? payload, string? apiKey,
        bool vision, CancellationToken cancellation)
    {
        try
        {
            cancellation.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(payload is null ? HttpMethod.Get : HttpMethod.Post, uri);
            if (payload is not null)
            {
                request.Content = JsonContent.Create(payload);
            }

            if (!string.IsNullOrEmpty(apiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            using var response = await client.SendAsync(request, cancellation);
            if (!response.IsSuccessStatusCode)
            {
                var issue = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ModelTestIssue.InvalidKey,
                    HttpStatusCode.NotFound => ModelTestIssue.MissingModel,
                    HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => ModelTestIssue.Timeout,
                    HttpStatusCode.TooManyRequests => ModelTestIssue.RateLimited,
                    >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => ModelTestIssue.Redirect,
                    _ => ModelTestIssue.Rejected
                };
                if (vision && issue == ModelTestIssue.Rejected && await IsVisionErrorAsync(response, cancellation))
                {
                    issue = ModelTestIssue.NoVision;
                }

                throw new ModelTestException(issue);
            }

            var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
            return result.ValueKind == JsonValueKind.Object
                ? result : throw new ModelTestException(ModelTestIssue.InvalidResponse);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new ModelTestException(ModelTestIssue.Timeout);
        }
        catch (ObjectDisposedException) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
        catch (HttpRequestException)
        {
            throw new ModelTestException(ModelTestIssue.CannotConnect);
        }
        catch (JsonException)
        {
            throw new ModelTestException(ModelTestIssue.InvalidResponse);
        }
    }

    private static async Task<bool> IsVisionErrorAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        var body = await response.Content.ReadAsStringAsync(cancellation);
        return body.Contains("unsupported_image", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("does not support image", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("does not support vision", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("text-only", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        local.Dispose();
        cloud.Dispose();
    }
}
