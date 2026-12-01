using NpcDialogue.Core.Llm;

namespace NpcDialogue.Tests;

/// <summary>按用途/请求自定义返回的假 LLM，用于确定性管线测试。</summary>
public sealed class ScriptedLlm : ILlmClient
{
    private readonly Func<LlmRequest, LlmResponse> _handler;
    public List<LlmRequest> Calls { get; } = [];

    public ScriptedLlm(Func<LlmRequest, LlmResponse> handler) => _handler = handler;

    public static ScriptedLlm Always(string text) => new(_ => new LlmResponse(text));

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add(request);
        return Task.FromResult(_handler(request));
    }
}
