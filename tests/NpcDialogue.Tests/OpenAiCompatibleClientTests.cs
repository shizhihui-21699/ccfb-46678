using System.Net;
using System.Text;
using System.Text.Json;
using NpcDialogue.Core.Llm;

namespace NpcDialogue.Tests;

public class OpenAiCompatibleClientTests
{
    [Fact]
    public async Task Sends_Chat_Request_And_Parses_Content_And_Usage()
    {
        string? capturedBody = null;
        string? capturedAuth = null;
        string? capturedUri = null;
        var handler = new StubHandler(async (req, _) =>
        {
            capturedUri = req.RequestUri?.ToString();
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedBody = req.Content is null ? null : await req.Content.ReadAsStringAsync();
            var json = """
            {
              "model": "test-model",
              "choices": [ { "message": { "role": "assistant", "content": "你好，侦探。" } } ],
              "usage": { "prompt_tokens": 12, "completion_tokens": 4 }
            }
            """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        var client = new OpenAiCompatibleLlmClient(
            "https://example.test/v1/", "sk-secret", "test-model", new HttpClient(handler));

        var resp = await client.CompleteAsync(new LlmRequest
        {
            Purpose = LlmPurpose.Generate,
            Messages = [LlmMessage.System("sys"), LlmMessage.User("hi")],
            Temperature = 0.5
        });

        Assert.Equal("你好，侦探。", resp.Text);
        Assert.Equal("test-model", resp.Model);
        Assert.Equal(12, resp.PromptTokens);
        Assert.Equal(4, resp.CompletionTokens);

        Assert.Equal("https://example.test/v1/chat/completions", capturedUri);
        Assert.Equal("Bearer sk-secret", capturedAuth);

        using var doc = JsonDocument.Parse(capturedBody!);
        Assert.Equal("test-model", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal(0.5, doc.RootElement.GetProperty("temperature").GetDouble());
        Assert.Equal("sys", doc.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task NonSuccess_Status_Throws_With_Body()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"error":{"message":"bad key"}}""", Encoding.UTF8, "application/json")
        }));
        var client = new OpenAiCompatibleLlmClient(
            "https://example.test/v1", "bad", "m", new HttpClient(handler));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CompleteAsync(new LlmRequest
            {
                Purpose = LlmPurpose.Generate,
                Messages = [LlmMessage.User("hi")]
            }));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) =>
            _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
    }
}
