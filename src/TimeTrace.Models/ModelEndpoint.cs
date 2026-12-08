using TimeTrace.Core;

namespace TimeTrace.Models;

public static class ModelEndpoint
{
    public const string DefaultOllama = "http://localhost:11434";
    public const string SuggestedOllamaModel = "gemma3:4b";

    public static Uri Parse(ModelProvider provider, string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            throw new ArgumentException("请输入完整的接口地址，地址中请勿包含用户名、密钥、查询参数或片段。");
        }

        if (provider == ModelProvider.Ollama)
        {
            if (uri.Scheme != Uri.UriSchemeHttp || uri.AbsolutePath != "/" ||
                uri.Host is not ("localhost" or "127.0.0.1" or "[::1]"))
            {
                throw new ArgumentException("请输入本机 Ollama 地址，例如 http://localhost:11434。");
            }

            // Connect to a numeric loopback address even when localhost was entered.
            if (uri.Host == "localhost")
            {
                uri = new UriBuilder(uri) { Host = "127.0.0.1" }.Uri;
            }
        }
        else if (provider != ModelProvider.Cloud || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("请输入 HTTPS 接口基址，例如 https://服务商地址/v1。");
        }

        return uri;
    }

    public static Uri Chat(ModelProvider provider, Uri endpoint)
    {
        var path = endpoint.AbsolutePath.TrimEnd('/');
        var route = provider == ModelProvider.Ollama ? "/api/chat" : "/chat/completions";
        return new UriBuilder(endpoint)
        {
            Path = path.EndsWith(route, StringComparison.Ordinal) ? path : path + route
        }.Uri;
    }
}
