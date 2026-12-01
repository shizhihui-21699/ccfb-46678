namespace NpcDialogue.Core.Model;

public enum MessageRole
{
    System = 0,
    User = 1,
    Assistant = 2
}

/// <summary>会话中的一条消息（活跃窗口内的原文；被压缩的旧消息由摘要替代）。</summary>
public sealed record ChatMessage(
    MessageRole Role,
    string Content,
    int Turn = 0,
    IReadOnlyList<string>? FactIds = null,
    IReadOnlyList<string>? CommitmentIds = null,
    string? RiskLevel = null)
{
    public static ChatMessage User(string text, int turn, string? riskLevel = null) =>
        new(MessageRole.User, text, turn, null, null, riskLevel);

    public static ChatMessage Assistant(
        string text,
        int turn,
        IReadOnlyList<string>? factIds = null,
        IReadOnlyList<string>? commitmentIds = null) =>
        new(MessageRole.Assistant, text, turn, factIds, commitmentIds, null);
}

public enum CommitmentOwner
{
    /// <summary>玩家向 NPC 作出的承诺（如保密、明天回来、归还物品）。</summary>
    Player = 0,

    /// <summary>NPC 向玩家作出的承诺（如“我明天把当晚看到的告诉你”）。</summary>
    Npc = 1
}

public enum CommitmentKind
{
    Promise = 0,
    Agreement = 1,
    Request = 2,
    SecretKeep = 3
}

public enum CommitmentStatus
{
    Open = 0,
    Fulfilled = 1,
    Broken = 2,
    Cancelled = 3
}

/// <summary>
/// 玩家与单个 NPC 之间达成的约定。独立于对话历史保存，
/// 历史压缩永远不会删除它；每轮组装提示词时全量注入未完结约定。
/// </summary>
public sealed record Commitment(
    string Id,
    string NpcId,
    CommitmentOwner Owner,
    CommitmentKind Kind,
    string Content,
    int CreatedTurn,
    string? DueBeatId,
    CommitmentStatus Status,
    IReadOnlyList<int> EvidenceTurns)
{
    public Commitment WithStatus(CommitmentStatus status) => this with { Status = status };

    public string OwnerLabel => Owner == CommitmentOwner.Player ? "玩家向你承诺" : "你向玩家承诺";

    public string StatusLabel => Status switch
    {
        CommitmentStatus.Open => "待履行",
        CommitmentStatus.Fulfilled => "已履行",
        CommitmentStatus.Broken => "已违背",
        CommitmentStatus.Cancelled => "已取消",
        _ => Status.ToString()
    };
}
