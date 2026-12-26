using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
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
    internal AccountSession? Session { get; private set; }

    public SignInWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Email.Focus();
        Closed += (_, _) => closing.Cancel();
    }

    private void ChangeMode(object sender, RoutedEventArgs e) => SetMode((string)((Button)sender).Tag);

    private void SetMode(string next)
    {
        mode = next;
        Heading.Text = next switch { "register" => "注册账号", "reset" => "重置密码", _ => "登录账号" };
        Title = Heading.Text + " · TimeTrace";
        SubmitButton.Content = next switch { "register" => "验证并注册", "reset" => "重置密码", _ => "登录" };
        PasswordLabel.Text = next switch { "register" => "密码（至少 12 个字符）", "reset" => "新密码（至少 12 个字符）", _ => "密码" };
        Verification.Visibility = next == "login" ? Visibility.Collapsed : Visibility.Visible;
        SignInLink.Visibility = Verification.Visibility;
        RegisterLink.Visibility = ResetLink.Visibility = next == "login" ? Visibility.Visible : Visibility.Collapsed;
        Secret.Clear();
        Pin.Clear();
        Status.Text = "";
    }

    private void Submit(object sender, RoutedEventArgs e) => _ = SendAsync(false);
    private void SendCode(object sender, RoutedEventArgs e) => _ = SendAsync(true);

    private async Task SendAsync(bool codeOnly)
    {
        var email = Email.Text.Trim().ToLowerInvariant();
        var password = Secret.Password;
        var code = Pin.Text.Trim();
        if (!System.Net.Mail.MailAddress.TryCreate(email, out var address) || address.Address != email ||
            (!codeOnly && (password.Length < 12 || (mode != "login" && (code.Length != 8 || !code.All(char.IsAsciiDigit))))))
        {
            Status.Text = codeOnly ? "请输入有效的邮箱地址。" : "请检查邮箱、至少 12 个字符的密码以及所需的八位验证码。";
            return;
        }

        Form.IsEnabled = false;
        Status.Text = "正在连接…";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(AccountSession.Server, codeOnly ? "code" : mode));
            request.Content = codeOnly ? JsonContent.Create(new { email, purpose = mode })
                : JsonContent.Create(new { email, password, code });
            using var response = await AccountSession.Client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (codeOnly)
            {
                Status.Text = "如果邮箱符合条件，你将收到十分钟内有效的验证码。";
            }
            else if (mode == "login")
            {
                var token = await response.Content.ReadAsStringAsync(timeout.Token);
                if (token.Length != 64 || !token.All(Uri.IsHexDigit))
                {
                    Status.Text = "服务器返回了无效的登录凭据。";
                    return;
                }
                Session = new(email, token);
                Secret.Clear();
                DialogResult = true;
            }
            else
            {
                var result = mode == "register" ? "注册成功，请登录。" : "密码已重置，请使用新密码登录。";
                SetMode("login");
                Status.Text = result;
                Secret.Focus();
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            if (!closing.IsCancellationRequested)
                Status.Text = mode == "login" ? "登录失败，请检查邮箱、密码和网络连接。" : "请求失败，请检查邮箱、验证码和网络连接。";
        }
        finally { Form.IsEnabled = true; }
    }
}
