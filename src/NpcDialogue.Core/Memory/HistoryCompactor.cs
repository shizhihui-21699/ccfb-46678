using System.Text;
using NpcDialogue.Core.Llm;
using NpcDialogue.Core.Model;
using NpcDialogue.Core.Text;

namespace NpcDialogue.Core.Memory;

public sealed class CompactionOptions
{
    /// <summary>活跃消息条数超过该值即触发压缩（按消息条数的硬阈值）。</summary>
    public int MaxActiveMessages { get; init; } = 16;

    /// <summary>压缩后保留最近多少条原文（应包含最新一轮的 user+assistant）。</summary>
    public int KeepRecentMessages { get; init; } = 6;

    /// <summary>活跃窗口+摘要的粗估 token 软上限；超过也触发压缩。0 表示不按 token 触发。</summary>
    public int MaxActiveTokens { get; init; } = 2400;

    /// <summary>摘要最大字符数（启发式摘要截断；LLM 摘要也给同样预算）。</summary>
    public int MaxSummaryChars { get; init; } = 1200;
}

/// <summary>历史摘要器：把旧对话压成结构化要点。约定不在摘要职责内（由 CommitmentLedger 保底）。</summary>
public interface IHistorySummarizer
{
    Task<string> SummarizeAsync(
        IReadOnlyList<ChatMessage> oldMessages,
        string previousSummary,
        int maxChars,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 零依赖抽取式摘要：逐轮保留“谁问了什么/答了什么/涉及哪些情报”的压缩条目，
/// 并合并旧摘要。确定性、可测试、无 API 也能运行；接 LLM 时用 LlmHistorySummarizer。
/// </summary>
public sealed class HeuristicHistorySummarizer : IHistorySummarizer
{
    public Task<string> SummarizeAsync(
        IReadOnlyList<ChatMessage> oldMessages,
        string previousSummary,
        int maxChars,
        CancellationToken cancellationToken = default)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(previousSummary))
        {
            sb.AppendLine("【更早的对话摘要】");
            sb.AppendLine(Truncate(previousSummary.Trim(), maxChars / 2));
        }

        sb.AppendLine("【已压缩的早期对话要点】");
        foreach (var m in oldMessages)
        {
            var speaker = m.Role == MessageRole.User ? "玩家" : "NPC";
            sb.AppendLine($"- 第{m.Turn}轮 {speaker}：{Truncate(m.Content.Trim(), 90)}");
            if (m.FactIds is { Count: > 0 })
                sb.AppendLine($"    已涉及情报：{string.Join("、", m.FactIds)}");
            if (m.CommitmentIds is { Count: > 0 })
                sb.AppendLine($"    涉及约定：{string.Join("、", m.CommitmentIds)}（全文见约定账本）");
        }

        return Task.FromResult(Truncate(sb.ToString().Trim(), maxChars));
    }

    internal static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}

/// <summary>LLM 摘要：要求保留问题主题、已揭示情报、玩家意图与情绪，不编造新事实。</summary>
public sealed class LlmHistorySummarizer : IHistorySummarizer
{
    private readonly ILlmClient _llm;

    public LlmHistorySummarizer(ILlmClient llm) => _llm = llm;

    public async Task<string> SummarizeAsync(
        IReadOnlyList<ChatMessage> oldMessages,
        string previousSummary,
        int maxChars,
        CancellationToken cancellationToken = default)
    {
        var transcript = new StringBuilder();
        foreach (var m in oldMessages)
        {
            var speaker = m.Role == MessageRole.User ? "玩家" : "NPC";
            transcript.AppendLine($"{speaker}：{m.Content}");
        }

        var prompt = $"""
            请把以下推理游戏 NPC 对话的早期历史压缩成中文结构化摘要，供后续对话保持连贯。
            要求：
            1. 保留：玩家问过的关键问题、NPC 已经透露过的情报（不要丢失事实点）、玩家的态度/情绪、未了结的话题。
            2. 不要编造对话中没有的信息；不要复述完整台词，每条尽量短。
            3. 玩家与 NPC 的约定由独立账本保存，摘要里只需提到“存在约定”及主题，不要试图替代约定记录。
            4. 输出纯文本，控制在 {maxChars} 字以内，使用简短条目。

            【已有摘要（如有，需合并去重）】
            {previousSummary}

            【需要压缩的对话】
            {transcript}
            """;

        try
        {
            var resp = await _llm.CompleteAsync(new LlmRequest
            {
                Purpose = LlmPurpose.Summarize,
                Temperature = 0.2,
                MaxTokens = 900,
                Messages =
                [
                    LlmMessage.System("你是对话历史压缩器，只输出摘要。"),
                    LlmMessage.User(prompt)
                ]
            }, cancellationToken);
            return HeuristicHistorySummarizer.Truncate(resp.Text.Trim(), maxChars);
        }
        catch
        {
            return await new HeuristicHistorySummarizer()
                .SummarizeAsync(oldMessages, previousSummary, maxChars, cancellationToken);
        }
    }
}

/// <summary>
/// 历史压缩器：在每轮生成前检查窗口；超阈值时把最旧的若干条移入摘要。
/// 注意：它只处理 Messages，CommitmentLedger 不受影响。
/// </summary>
public sealed class HistoryCompactor
{
    private readonly IHistorySummarizer _summarizer;
    private readonly CompactionOptions _options;

    public HistoryCompactor(IHistorySummarizer? summarizer = null, CompactionOptions? options = null)
    {
        _summarizer = summarizer ?? new HeuristicHistorySummarizer();
        _options = options ?? new CompactionOptions();
    }

    public CompactionOptions Options => _options;

    public bool ShouldCompact(ConversationSession session)
    {
        if (session.Messages.Count > _options.MaxActiveMessages) return true;
        if (_options.MaxActiveTokens > 0)
        {
            var tokens = session.Messages.Sum(m => TokenEstimator.Estimate(m.Content));
            if (tokens > _options.MaxActiveTokens) return true;
        }
        return false;
    }

    public async Task<bool> MaybeCompactAsync(ConversationSession session, CancellationToken cancellationToken = default)
    {
        if (!ShouldCompact(session)) return false;

        var keep = Math.Clamp(_options.KeepRecentMessages, 2, Math.Max(2, session.Messages.Count - 1));
        var oldCount = session.Messages.Count - keep;
        if (oldCount <= 0) return false;

        var oldMessages = session.Messages.Take(oldCount).ToList();
        var summary = await _summarizer.SummarizeAsync(
            oldMessages, session.RunningSummary, _options.MaxSummaryChars, cancellationToken);

        session.RunningSummary = summary;
        session.RemoveOldest(oldCount);
        return true;
    }
}
