using System.Text;
using System.Text.Json;
using NpcDialogue.Core.Llm;

namespace NpcDialogue.Core.Llm;

/// <summary>
/// OpenAI Chat Completions 兼容客户端：可接 OpenAI、DeepSeek、通义千问、智谱、
/// Moonshot、Ollama(/v1)、vLLM 等。配置全部来自构造参数（游戏侧从配置/环境读取）。
/// </summary>
public sealed class OpenAiCompatibleLlmClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly string _apiKey;
    private readonly string _defaultModel;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public OpenAiCompatibleLlmClient(
        string baseUrl,
        string apiKey,
        string defaultModel,
        HttpClient? httpClient = null)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("baseUrl 不能为空", nameof(baseUrl));
        _apiKey = apiKey ?? "";
        _defaultModel = string.IsNullOrWhiteSpace(defaultModel) ? "gpt-4o-mini" : defaultModel;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        var baseTrim = baseUrl.TrimEnd('/');
        _endpoint = baseTrim.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseTrim
            : baseTrim + "/chat/completions";
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        var body = new
        {
            model = request.Model ?? _defaultModel,
            messages = request.Messages.Select(m => new { role = m.Role, content = m.Content }),
            temperature = request.Temperature,
            max_tokens = request.MaxTokens
        };

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, JsonOpts), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(_apiKey))
        {
            httpRequest.Headers.TryAddWithoutValidation("Authorization", $"Bearer {_apiKey}");
        }

        using var response = await _http.SendAsync(httpRequest, cancellationToken);
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"LLM 调用失败 HTTP {(int)response.StatusCode}: {Truncate(raw, 500)}");
        }

        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var text = root.GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? "";

        int? promptTokens = null, completionTokens = null;
        if (root.TryGetProperty("usage", out var usage))
        {
            if (usage.TryGetProperty("prompt_tokens", out var pt)) promptTokens = pt.GetInt32();
            if (usage.TryGetProperty("completion_tokens", out var ct)) completionTokens = ct.GetInt32();
        }

        var model = root.TryGetProperty("model", out var mo) ? mo.GetString() : _defaultModel;
        return new LlmResponse(text.Trim(), model, promptTokens, completionTokens);
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
