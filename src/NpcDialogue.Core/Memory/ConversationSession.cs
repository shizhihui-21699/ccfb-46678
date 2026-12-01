using NpcDialogue.Core.Model;

namespace NpcDialogue.Core.Memory;

/// <summary>
/// 单个玩家↔NPC 会话的活跃窗口。
/// Messages 只保留压缩阈值以内的原文；更早的内容进入 RunningSummary。
/// RevealedFactIds 记录该 NPC 已对玩家谈过的情报，防止重复透露/前后矛盾。
/// </summary>
public sealed class ConversationSession
{
    public string NpcId { get; }

    public List<ChatMessage> Messages { get; } = [];

    /// <summary>滚动摘要（由 HistoryCompactor 维护，压缩时合并旧摘要）。</summary>
    public string RunningSummary { get; set; } = "";

    public int TurnCount { get; private set; }

    public HashSet<string> RevealedFactIds { get; } = new(StringComparer.Ordinal);

    public ConversationSession(string npcId) => NpcId = npcId;

    /// <summary>开启新一轮：轮次号 +1，加入玩家消息。返回本轮轮次号（从 1 开始）。</summary>
    public int BeginUserTurn(string playerText, string? riskLevel)
    {
        TurnCount++;
        Messages.Add(ChatMessage.User(playerText, TurnCount, riskLevel));
        return TurnCount;
    }

    public void AddAssistantTurn(
        string text,
        int turn,
        IReadOnlyList<string>? factIds = null,
        IReadOnlyList<string>? commitmentIds = null)
    {
        Messages.Add(ChatMessage.Assistant(text, turn, factIds, commitmentIds));
    }

    /// <summary>压缩后移除最旧的 count 条原文。</summary>
    public void RemoveOldest(int count)
    {
        if (count <= 0) return;
        Messages.RemoveRange(0, Math.Min(count, Messages.Count));
    }

    public ChatMessage? LastAssistantMessage =>
        Messages.LastOrDefault(m => m.Role == MessageRole.Assistant);
}
