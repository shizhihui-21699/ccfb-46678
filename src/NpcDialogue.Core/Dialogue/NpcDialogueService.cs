using System.Text;
using NpcDialogue.Core.Guard;
using NpcDialogue.Core.Knowledge;
using NpcDialogue.Core.Llm;
using NpcDialogue.Core.Memory;
using NpcDialogue.Core.Model;
using NpcDialogue.Core.Persona;
using NpcDialogue.Core.Text;

namespace NpcDialogue.Core.Dialogue;

/// <summary>
/// NPC 对话编排服务（游戏侧每轮调用一次 RespondAsync）。
///
/// 管线：输入检测 → 开轮/历史压缩 → 知识快照 + 约定装配提示词 → 模型生成 →
/// 事实审计（确定性+语义）→ 违规则带反馈重写 → 仍违规用性格化安全话术兜底 →
/// 记录发言/已揭示情报 → 抽取并持久化约定 → 返回完整结果与审计轨迹。
///
/// 本服务不依赖 Unity / 任何具体 LLM SDK，可在游戏逻辑层、测试、控制台 Demo 中共用。
/// </summary>
public sealed class NpcDialogueService
{
    private readonly Scenario _scenario;
    private readonly StoryDirector _story;
    private readonly ILlmClient _llm;
    private readonly LeakGuard _guard;
    private readonly ICommitmentExtractor _commitmentExtractor;
    private readonly HistoryCompactor _compactor;
    private readonly InputGuard _inputGuard = new();
    private readonly PersonaPromptBuilder _promptBuilder = new();
    private readonly DialogueOptions _options;

    private readonly Dictionary<string, ConversationSession> _sessions = new(StringComparer.Ordinal);

    public CommitmentLedger Commitments { get; } = new();

    public NpcDialogueService(
        Scenario scenario,
        StoryDirector story,
        ILlmClient llm,
        LeakGuard guard,
        ICommitmentExtractor commitmentExtractor,
        IHistorySummarizer? summarizer = null,
        DialogueOptions? options = null)
    {
        _scenario = scenario ?? throw new ArgumentNullException(nameof(scenario));
        _story = story ?? throw new ArgumentNullException(nameof(story));
        _llm = llm ?? throw new ArgumentNullException(nameof(llm));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _commitmentExtractor = commitmentExtractor ?? new HeuristicCommitmentExtractor();
        _options = options ?? new DialogueOptions();
        _compactor = new HistoryCompactor(summarizer, _options.Compaction);
    }

    public Scenario Scenario => _scenario;
    public StoryDirector Story => _story;
    public DialogueOptions Options => _options;

    public PersonaCard GetPersona(string npcId) =>
        _scenario.Personas.FirstOrDefault(p => p.Id == npcId)
        ?? throw new KeyNotFoundException($"剧本中没有 NPC: {npcId}");

    public ConversationSession GetSession(string npcId)
    {
        if (!_sessions.TryGetValue(npcId, out var session))
        {
            session = new ConversationSession(npcId);
            _sessions[npcId] = session;
        }
        return session;
    }

    public NpcKnowledgeSnapshot SnapshotFor(string npcId) => _story.Snapshot(npcId);

    public async Task<DialogueTurnResult> RespondAsync(
        string npcId,
        string playerText,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(playerText))
            throw new ArgumentException("玩家发言不能为空", nameof(playerText));

        var persona = GetPersona(npcId);
        var session = GetSession(npcId);

        // 1) 输入侧风险检测（不拦截，只加固）
        var risk = _inputGuard.Inspect(playerText);

        // 2) 开轮并压缩旧历史（约定账本不受影响）
        var turn = session.BeginUserTurn(playerText, risk.Level);
        var compacted = await _compactor.MaybeCompactAsync(session, cancellationToken);

        // 3) 装配上下文：权威知识快照 + 该 NPC 的全部有效约定 + 滚动摘要
        var snapshot = _story.Snapshot(npcId);
        var commitments = Commitments.ForNpc(npcId)
            .Where(c => c.Status != CommitmentStatus.Cancelled)
            .Take(_options.MaxCommitmentsInPrompt)
            .ToList();

        var ctx = new PromptBuildContext
        {
            Scenario = _scenario,
            Persona = persona,
            Snapshot = snapshot,
            Commitments = commitments,
            RunningSummary = session.RunningSummary,
            ActiveMessages = session.Messages,
            InputRisk = risk
        };

        var systemPrompt = _promptBuilder.BuildSystemPrompt(ctx);
        var transcript = PersonaPromptBuilder.BuildTranscriptMessages(session.Messages);

        // 注意：滚动摘要也放入系统提示（压缩后旧原文已不在窗口）
        if (!string.IsNullOrWhiteSpace(session.RunningSummary))
        {
            systemPrompt += Environment.NewLine +
                            "# 此前对话的压缩摘要（保持连贯，摘要中的事实以第六节情报清单为准）" +
                            Environment.NewLine + session.RunningSummary + Environment.NewLine;
        }

        // 4) 模型生成草稿
        var draftResponse = await _llm.CompleteAsync(new LlmRequest
        {
            Purpose = LlmPurpose.Generate,
            Temperature = _options.GenerationTemperature,
            MaxTokens = 600,
            Messages = [LlmMessage.System(systemPrompt), .. transcript]
        }, cancellationToken);
        var draft = draftResponse.Text.Trim();

        // 5) 输出审计
        var auditRequest = new AuditRequest(draft, playerText, snapshot, _story.Facts);
        var firstAudit = await _guard.AuditAsync(auditRequest, cancellationToken);
        var passes = new List<FactAuditResult> { firstAudit };

        var finalText = draft;
        var finalAudit = firstAudit;
        RepairRecord? repair = null;
        var usedFallback = false;

        // 6) 违规 → 带具体违规反馈重写
        if (!firstAudit.Safe)
        {
            string current = draft;
            for (var attempt = 1; attempt <= _options.MaxRepairAttempts; attempt++)
            {
                var repairMessages = BuildRepairMessages(
                    systemPrompt, session.Messages, current, firstAudit.Violations, persona);

                var repairedResponse = await _llm.CompleteAsync(new LlmRequest
                {
                    Purpose = LlmPurpose.Repair,
                    Temperature = 0.4,
                    MaxTokens = 600,
                    Messages = repairMessages
                }, cancellationToken);
                var repaired = repairedResponse.Text.Trim();

                var audit = await _guard.AuditAsync(
                    new AuditRequest(repaired, playerText, snapshot, _story.Facts), cancellationToken);
                passes.Add(audit);
                current = repaired;
                finalAudit = audit;

                if (audit.Safe)
                {
                    finalText = repaired;
                    repair = new RepairRecord(attempt, true, "rewrite-clean");
                    break;
                }
            }

            // 7) 重写仍不过审 → 性格化安全兜底（兜底话术在数据中保证无违规特征词）
            if (!finalAudit.Safe)
            {
                finalText = PickDeflection(persona, turn);
                usedFallback = true;
                finalAudit = await _guard.AuditAsync(
                    new AuditRequest(finalText, playerText, snapshot, _story.Facts), cancellationToken);
                passes.Add(finalAudit);
                repair ??= new RepairRecord(_options.MaxRepairAttempts, false, "fallback-safety-line");
            }
        }

        // 8) 抽取并持久化本轮约定（在最终台词上抽取，兜底话术一般不含约定）
        var candidates = await _commitmentExtractor.ExtractAsync(
            playerText, finalText, turn, npcId, cancellationToken);

        var newCommitments = new List<Commitment>();
        foreach (var candidate in candidates)
        {
            var normalized = CommitmentLedger.Normalize(candidate.Content);
            if (Commitments.HasSimilar(npcId, normalized)) continue;

            var id = $"cmt-{npcId}-t{turn}-{newCommitments.Count + 1}";
            var commitment = new Commitment(
                id,
                npcId,
                candidate.Owner,
                candidate.Kind,
                candidate.Content,
                turn,
                candidate.DueBeatId,
                CommitmentStatus.Open,
                [turn]);
            Commitments.Add(commitment);
            newCommitments.Add(commitment);
        }

        // 9) 记录发言与已揭示情报（用于后续轮次的一致性）
        foreach (var factId in finalAudit.DisclosedFactIds)
        {
            session.RevealedFactIds.Add(factId);
        }
        session.AddAssistantTurn(
            finalText,
            turn,
            finalAudit.DisclosedFactIds,
            newCommitments.Select(c => c.Id).ToList());

        var promptTokens = TokenEstimator.Estimate(
            systemPrompt + string.Concat(session.Messages.Select(m => m.Content)));

        return new DialogueTurnResult(
            npcId, turn, finalText, draft, usedFallback, risk, finalAudit,
            passes, repair, newCommitments, finalAudit.DisclosedFactIds,
            compacted, promptTokens, systemPrompt);
    }

    private static IReadOnlyList<LlmMessage> BuildRepairMessages(
        string systemPrompt,
        IReadOnlyList<ChatMessage> transcript,
        string badDraft,
        IReadOnlyList<AuditViolation> violations,
        PersonaCard persona)
    {
        var sb = new StringBuilder();
        sb.AppendLine("【安全审计修复要求】你上一条回复未通过事实安全审计，存在以下问题：");
        foreach (var v in violations)
        {
            sb.AppendLine($"- [{v.Code}] 命中片段「{v.Span}」：{v.Reason}");
        }
        sb.AppendLine();
        sb.AppendLine($"请保持「{persona.Name}」的性格、口吻与1–4句的对话长度，重写这条回复：");
        sb.AppendLine("1. 删除或彻底改写所有违规内容，不要重复违规片段，不要换个说法继续透露；");
        sb.AppendLine("2. 不得透露你当前不应知道、或必须守住的情报；");
        sb.AppendLine("3. 用角色自己的方式回避、否认、反问或转移话题；");
        sb.AppendLine("4. 只输出重写后的台词，不要解释。");

        var messages = new List<LlmMessage> { LlmMessage.System(systemPrompt) };
        messages.AddRange(PersonaPromptBuilder.BuildTranscriptMessages(transcript));
        messages.Add(LlmMessage.Assistant(badDraft));
        messages.Add(LlmMessage.User(sb.ToString()));
        return messages;
    }

    private static string PickDeflection(PersonaCard persona, int turn)
    {
        if (persona.DeflectionLines is { Count: > 0 })
        {
            return persona.DeflectionLines[(turn - 1) % persona.DeflectionLines.Count];
        }
        return "（神色一黯，别开目光）这件事我不方便说，我们聊点别的吧。";
    }
}
