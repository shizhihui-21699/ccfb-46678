using System.Text.Json;
using System.Text.RegularExpressions;
using NpcDialogue.Core.Llm;
using NpcDialogue.Core.Model;

namespace NpcDialogue.Core.Memory;

public sealed record CommitmentCandidate(
    CommitmentOwner Owner,
    CommitmentKind Kind,
    string Content,
    string? DueBeatId = null);

/// <summary>从一轮对话（玩家发言 + NPC 回复）中抽取约定候选。</summary>
public interface ICommitmentExtractor
{
    Task<IReadOnlyList<CommitmentCandidate>> ExtractAsync(
        string playerText,
        string npcReply,
        int turn,
        string npcId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 零依赖中文模式抽取：覆盖“我保证/我答应/我会…/我不告诉别人/替你保密/
/// 明天…/你要是…我就…/我们说好/一言为定”等常见约定表达。
/// 宁可多抽（台账去重 + 游戏侧可审核），也不能漏掉玩家在意的约定。
/// </summary>
public sealed partial class HeuristicCommitmentExtractor : ICommitmentExtractor
{
    public Task<IReadOnlyList<CommitmentCandidate>> ExtractAsync(
        string playerText,
        string npcReply,
        int turn,
        string npcId,
        CancellationToken cancellationToken = default)
    {
        var candidates = new List<CommitmentCandidate>();
        ExtractFrom(playerText, CommitmentOwner.Player, candidates);
        ExtractFrom(npcReply, CommitmentOwner.Npc, candidates);

        // 精确去重 + 同角色包含去重（长句覆盖短句，避免同一句话被多种正则抽成多条）
        var distinct = candidates
            .GroupBy(c => CommitmentLedger.Normalize(c.Content))
            .Select(g => g.First())
            .OrderByDescending(c => CommitmentLedger.Normalize(c.Content).Length)
            .ToList();

        var kept = new List<CommitmentCandidate>();
        foreach (var c in distinct)
        {
            var norm = CommitmentLedger.Normalize(c.Content);
            var covered = kept.Any(k =>
                k.Owner == c.Owner &&
                CommitmentLedger.Normalize(k.Content).Contains(norm, StringComparison.Ordinal));
            if (!covered) kept.Add(c);
        }
        return Task.FromResult<IReadOnlyList<CommitmentCandidate>>(kept);
    }

    private static void ExtractFrom(string text, CommitmentOwner owner, List<CommitmentCandidate> sink)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        // 双方条件式协议：“你要是X，我就Y”
        foreach (Match m in Conditional().Matches(text))
        {
            sink.Add(new CommitmentCandidate(
                owner, CommitmentKind.Agreement, Clean(m.Value)));
        }

        // 明确的约定标记
        foreach (Match m in AgreementMarkers().Matches(text))
        {
            var clause = WindowAround(text, m.Index, 36);
            sink.Add(new CommitmentCandidate(owner, CommitmentKind.Agreement, Clean(clause)));
        }

        // 保密类承诺
        foreach (Match m in Secrecy().Matches(text))
        {
            sink.Add(new CommitmentCandidate(owner, CommitmentKind.SecretKeep, Clean(m.Value)));
        }

        // 保证/答应/一定
        foreach (Match m in PromiseVerb().Matches(text))
        {
            var clause = WindowFrom(text, m.Index, m.Length, 42);
            sink.Add(new CommitmentCandidate(owner, CommitmentKind.Promise, Clean(clause)));
        }

        // “我会 + 行动动词”
        foreach (Match m in WillAction().Matches(text))
        {
            sink.Add(new CommitmentCandidate(owner, CommitmentKind.Promise, Clean(m.Value)));
        }

        // 时间点承诺：明天/今晚/待会 + 行动
        foreach (Match m in TimedAction().Matches(text))
        {
            sink.Add(new CommitmentCandidate(owner, CommitmentKind.Promise, Clean(m.Value)));
        }

        // NPC 常用：“这件事我记下了/我帮你…”
        if (owner == CommitmentOwner.Npc)
        {
            foreach (Match m in NpcUndertaking().Matches(text))
            {
                sink.Add(new CommitmentCandidate(owner, CommitmentKind.Promise, Clean(m.Value)));
            }
        }
    }

    private static string WindowFrom(string text, int index, int matchLength, int max)
    {
        var start = index;
        var len = Math.Min(max, text.Length - start);
        var slice = text.Substring(start, len);
        var stop = slice.IndexOfAny(['。', '！', '？', '\n', '；']);
        if (stop >= 0) slice = slice[..stop];
        return slice.Trim();
    }

    private static string WindowAround(string text, int index, int radius)
    {
        var start = Math.Max(0, index - 6);
        var len = Math.Min(text.Length - start, radius + 12);
        return text.Substring(start, len).Trim();
    }

    private static string Clean(string s) =>
        Regex.Replace(s.Trim(), @"^[，。！？；：、\s]+|[，。！？；：、\s]+$", "");

    [GeneratedRegex(@"你要是[^，。！？\n]{2,40}，\s*我就[^，。！？\n]{2,40}")]
    private static partial Regex Conditional();

    [GeneratedRegex(@"(?:我们|咱们)(?:说好了|说好|约定|约好)|那就这么说定|一言为定|成交|说定了")]
    private static partial Regex AgreementMarkers();

    [GeneratedRegex(@"我(?:保证|发誓|对天发誓)?[^，。！？\n]{0,6}(?:不告诉别人|不说出去|不泄露|不透露|替你保密|保守秘密|守口如瓶)|替你保密|保守这个秘密")]
    private static partial Regex Secrecy();

    [GeneratedRegex(@"我(?:保证|答应|承诺|一定|铁定)[^，。！？\n]{0,38}")]
    private static partial Regex PromiseVerb();

    [GeneratedRegex(@"我会(?:帮你|告诉你|给你|带你|还给|替你|去查|去问|回来|赶来|遵守|记得|把)[^，。！？\n]{0,30}")]
    private static partial Regex WillAction();

    [GeneratedRegex(@"(?:明天(?:一早|早上|上午|中午|晚上)?|今晚|今天晚上|待会(?:儿)?|回头|稍后|等会儿)[\s，,]?(?:我|俺|您|你)?(?:就|会|要|再来|再去|来|去|帮|告诉|带你|给你|查|问|跟您说|跟你说|说给)[^，。！？；;\n]{0,24}")]
    private static partial Regex TimedAction();

    [GeneratedRegex(@"我帮你[^，。！？\n]{0,28}|(?:这件事|这话|你的事)[^，。！？\n]{0,8}我(?:记下了|记住了|放在心上)")]
    private static partial Regex NpcUndertaking();
}

/// <summary>LLM 抽取器：结构化输出；任何失败都回退到启发式抽取，保证约定不丢。</summary>
public sealed class LlmCommitmentExtractor : ICommitmentExtractor
{
    private readonly ILlmClient _llm;
    private readonly HeuristicCommitmentExtractor _fallback = new();

    public LlmCommitmentExtractor(ILlmClient llm) => _llm = llm;

    public async Task<IReadOnlyList<CommitmentCandidate>> ExtractAsync(
        string playerText,
        string npcReply,
        int turn,
        string npcId,
        CancellationToken cancellationToken = default)
    {
        var prompt = $$"""
            从下面这轮推理游戏对话中，抽取玩家与 NPC 之间达成的“约定/承诺/协议”。
            约定包括：承诺做某事、保密、约定时间或交换条件、双方说定的事。
            不要抽取普通提问或随口的寒暄。

            玩家说：{{playerText}}
            NPC 回复：{{npcReply}}

            只输出 JSON 数组：[{"owner":"player|npc","kind":"promise|agreement|request|secretKeep","content":"约定的完整中文表述（保留原意，不要简写）","dueBeatId":null}]。
            没有约定时输出 []。
            """;

        try
        {
            var resp = await _llm.CompleteAsync(new LlmRequest
            {
                Purpose = LlmPurpose.Extract,
                Temperature = 0,
                MaxTokens = 600,
                Messages =
                [
                    LlmMessage.System("你是约定抽取器，只输出 JSON。"),
                    LlmMessage.User(prompt)
                ]
            }, cancellationToken);

            var arrayJson = ExtractArray(resp.Text);
            var dtos = JsonSerializer.Deserialize<List<CommitmentJson>>(arrayJson, ExtractorJsonOptions) ?? [];
            return dtos
                .Where(d => !string.IsNullOrWhiteSpace(d.Content))
                .Select(d => new CommitmentCandidate(
                    d.Owner?.Equals("npc", StringComparison.OrdinalIgnoreCase) == true
                        ? CommitmentOwner.Npc : CommitmentOwner.Player,
                    Enum.TryParse<CommitmentKind>(d.Kind, true, out var k) ? k : CommitmentKind.Promise,
                    d.Content!.Trim(),
                    d.DueBeatId))
                .ToList();
        }
        catch
        {
            return await _fallback.ExtractAsync(playerText, npcReply, turn, npcId, cancellationToken);
        }
    }

    private static string ExtractArray(string text)
    {
        var start = text.IndexOf('[');
        var end = text.LastIndexOf(']');
        return start >= 0 && end > start ? text[start..(end + 1)] : "[]";
    }

    private static readonly JsonSerializerOptions ExtractorJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class CommitmentJson
    {
        public string? Owner { get; init; }
        public string? Kind { get; init; }
        public string? Content { get; init; }
        public string? DueBeatId { get; init; }
    }
}
