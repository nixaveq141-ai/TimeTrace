using System.Net.Http;
using System.Net;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;

namespace TimeTrace.Desktop;

internal sealed record AccountSession(string Email, string Token)
{
    internal static readonly Uri Server = new("https://sync.puearill.top/");
    internal static readonly HttpClient Client = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 256L << 20 };
}

public partial class SignInWindow : Window
{
    private string mode = "login";
    private readonly CancellationTokenSource closing = new();
    private readonly DispatcherTimer codeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private DateTimeOffset codeAvailableAt;
    internal AccountSession? Session { get; private set; }

    public SignInWindow()
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        Loaded += (_, _) => Email.Focus();
        codeTimer.Tick += (_, _) => UpdateCodeButton();
        Closed += (_, _) =>
        {
            codeTimer.Stop();
            closing.Cancel();
        };
    }

    private void ChangeMode(object sender, RoutedEventArgs e)
    {
        SetMode((string)((Button)sender).Tag);
        Email.Focus();
    }

    private void SetMode(string next)
    {
        mode = next;
        Heading.Text = next switch { "register" => "注册账号", "reset" => "重置密码", _ => "登录账号" };
        Title = Heading.Text + " · TimeTrace";
        SubmitButton.Content = next switch { "register" => "验证并注册", "reset" => "重置密码", _ => "登录" };
        PasswordLabel.Content = next == "reset" ? "新密码" : "密码";
        Introduction.Text = next switch
        {
            "register" => "验证邮箱后，即可创建 TimeTrace 账号。",
            "reset" => "输入邮件里的验证码，再设置新密码。",
            _ => "使用邮箱登录，进入你的活动时间线。"
        };
        Verification.Visibility = next == "login" ? Visibility.Collapsed : Visibility.Visible;
        PasswordHint.Visibility = Verification.Visibility;
        Confirmation.Visibility = Verification.Visibility;
        SignInLink.Visibility = Verification.Visibility;
        RegisterLink.Visibility = ResetLink.Visibility = next == "login" ? Visibility.Visible : Visibility.Collapsed;
        Secret.Clear();
        RepeatSecret.Clear();
        Pin.Clear();
        ShowStatus("");
    }

    private void ShowStatus(string message, bool isError = false)
    {
        Status.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, isError ? "DangerBrush" : "MutedBrush");
        Status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Status.Text = message;
    }

    private void Submit(object sender, RoutedEventArgs e) => _ = SendAsync(false);
    private void SendCode(object sender, RoutedEventArgs e) => _ = SendAsync(true);

    private void UpdateCodeButton()
    {
        var remaining = (int)Math.Ceiling((codeAvailableAt - DateTimeOffset.UtcNow).TotalSeconds);
        CodeButton.IsEnabled = remaining <= 0;
        CodeButton.Content = remaining > 0 ? $"{remaining} 秒后重发" : "发送验证码";
        if (remaining <= 0) codeTimer.Stop();
    }

    private void StartCodeCooldown(TimeSpan duration)
    {
        codeAvailableAt = DateTimeOffset.UtcNow.Add(duration);
        UpdateCodeButton();
        codeTimer.Start();
    }

    private async Task SendAsync(bool codeOnly)
    {
        if (codeOnly && codeAvailableAt > DateTimeOffset.UtcNow) return;
        var email = Email.Text.Trim().ToLowerInvariant();
        var password = Secret.Password;
        var code = Pin.Text.Trim();
        if (!System.Net.Mail.MailAddress.TryCreate(email, out var address) || address.Address != email)
        {
            ShowStatus("请输入有效的邮箱地址。", true);
            Email.Focus();
            return;
        }
        if (!codeOnly && mode != "login" && (code.Length != 8 || !code.All(char.IsAsciiDigit)))
        {
            ShowStatus("请输入邮件中的 8 位数字验证码。", true);
            Pin.Focus();
            return;
        }
        if (!codeOnly && password.Length < 6)
        {
            ShowStatus("密码至少需要 6 个字符。", true);
            Secret.Focus();
            return;
        }
        if (!codeOnly && mode != "login" && password != RepeatSecret.Password)
        {
            ShowStatus("两次输入的密码不一致。", true);
            RepeatSecret.Focus();
            return;
        }

        if (codeOnly) StartCodeCooldown(TimeSpan.FromSeconds(120));
        Form.IsEnabled = false;
        ShowStatus(codeOnly ? "正在请求验证码…" : "正在提交…");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(AccountSession.Server, codeOnly ? "code" : mode));
            request.Content = codeOnly ? JsonContent.Create(new { email, purpose = mode })
                : JsonContent.Create(new { email, password, code });
            using var response = await AccountSession.Client.SendAsync(request, timeout.Token);
            if (codeOnly && response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var delay = response.Headers.RetryAfter?.Delta;
                if (delay is { } remaining && remaining > TimeSpan.Zero)
                    StartCodeCooldown(remaining);
                ShowStatus("验证码请求过于频繁，请在倒计时结束后重试。", true);
                return;
            }
            response.EnsureSuccessStatusCode();
            if (codeOnly)
            {
                ShowStatus("如果邮箱符合条件，你将收到十分钟内有效的验证码。");
            }
            else if (mode == "login")
            {
                var token = await response.Content.ReadAsStringAsync(timeout.Token);
                if (token.Length != 64 || !token.All(Uri.IsHexDigit))
                {
                    ShowStatus("服务器返回了无效的登录凭据。", true);
                    return;
                }
                var account = new AccountSession(email, token);
                try { AccountSignInStore.Save(account); }
                catch (System.ComponentModel.Win32Exception)
                {
                    NoticeWindow.Inform(this, "无法记住登录状态", "本次仍可使用，下次启动时需要重新登录。");
                }
                Session = account;
                Secret.Clear();
                DialogResult = true;
            }
            else
            {
                var result = mode == "register" ? "注册成功，请登录。" : "密码已重置，请使用新密码登录。";
                SetMode("login");
                Form.IsEnabled = true;
                ShowStatus(result);
                Secret.Focus();
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            if (!closing.IsCancellationRequested)
                ShowStatus(mode == "login" ? "登录失败，请检查邮箱、密码和网络连接。" : "请求失败，请检查邮箱、验证码和网络连接。", true);
        }
        finally { Form.IsEnabled = true; }
    }
}
