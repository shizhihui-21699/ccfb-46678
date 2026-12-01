using NpcDialogue.Core.Guard;
using NpcDialogue.Core.Memory;
using NpcDialogue.Core.Model;

namespace NpcDialogue.Core.Dialogue;

public sealed class DialogueOptions
{
    /// <summary>审计发现泄露后，最多用模型重写几次；仍不过审则使用性格化兜底话术。</summary>
    public int MaxRepairAttempts { get; init; } = 1;

    public double GenerationTemperature { get; init; } = 0.85;

    /// <summary>每轮注入提示词的约定上限（按创建顺序，未完结优先由台账查询保证）。</summary>
    public int MaxCommitmentsInPrompt { get; init; } = 50;

    public CompactionOptions Compaction { get; init; } = new();
}

/// <summary>一轮对话的完整结果，供游戏 UI、调试面板与测试使用。</summary>
public sealed record DialogueTurnResult(
    string NpcId,
    int Turn,
    string Text,
    string DraftText,
    bool UsedFallback,
    InputRiskReport InputRisk,
    FactAuditResult FinalAudit,
    IReadOnlyList<FactAuditResult> AuditPasses,
    RepairRecord? Repair,
    IReadOnlyList<Commitment> NewCommitments,
    IReadOnlyList<string> DisclosedFactIds,
    bool Compacted,
    int EstimatedPromptTokens,
    string SystemPrompt);

public sealed record RepairRecord(int Attempts, bool Repaired, string Outcome);
