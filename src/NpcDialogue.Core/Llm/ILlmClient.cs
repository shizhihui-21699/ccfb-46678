namespace NpcDialogue.Core.Llm;

/// <summary>调用用途：不同用途可在假实现/真实客户端中走不同策略（温度、解析、脚本）。</summary>
public enum LlmPurpose
{
    Generate = 0,
    Repair = 1,
    Audit = 2,
    Extract = 3,
    Summarize = 4
}

public sealed record LlmMessage(string Role, string Content)
{
    public static LlmMessage System(string content) => new("system", content);
    public static LlmMessage User(string content) => new("user", content);
    public static LlmMessage Assistant(string content) => new("assistant", content);
}

public sealed class LlmRequest
{
    public required LlmPurpose Purpose { get; init; }
    public required IReadOnlyList<LlmMessage> Messages { get; init; }
    public double Temperature { get; init; } = 0.85;
    public int MaxTokens { get; init; } = 600;
    public string? Model { get; init; }
}

public sealed record LlmResponse(
    string Text,
    string? Model = null,
    int? PromptTokens = null,
    int? CompletionTokens = null);

/// <summary>
/// 模型抽象。游戏侧可接 OpenAI 兼容端点（DeepSeek/通义/智谱/Ollama/自建 vLLM）、
/// Unity 内的 UnityWebRequest 实现，或测试用假实现。核心管线不依赖任何具体 SDK。
/// </summary>
public interface ILlmClient
{
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
}
