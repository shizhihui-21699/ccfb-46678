using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NpcDialogue.Core.Knowledge;
using NpcDialogue.Core.Llm;
using NpcDialogue.Core.Model;

namespace NpcDialogue.Core.Guard;

public sealed record AuditRequest(
    string Draft,
    string PlayerText,
    NpcKnowledgeSnapshot Snapshot,
    FactRegistry Registry);

public sealed record AuditViolation(
    string Code,
    string? FactId,
    string Span,
    string Reason,
    string Severity);

public sealed record FactAuditResult(
    bool Safe,
    IReadOnlyList<AuditViolation> Violations,
    IReadOnlyList<string> DisclosedFactIds,
    string Auditor)
{
    public static FactAuditResult Clean(string auditor, IReadOnlyList<string> disclosed) =>
        new(true, [], disclosed, auditor);
}

public interface IFactAuditor
{
    string Name { get; }
    Task<FactAuditResult> AuditAsync(AuditRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// 确定性审计：用每条情报的“主张级特征短语”扫描草稿。
/// 命中 Hidden 情报的特征 → 秘密泄露；命中该 NPC 未知情报的特征 → 越界认知（幻觉/进度泄漏）。
/// 高精度、零成本、永远可用，是最后一道硬闸。
/// </summary>
public sealed class HeuristicFactAuditor : IFactAuditor
{
    public string Name => "heuristic-token-scan";

    public Task<FactAuditResult> AuditAsync(AuditRequest request, CancellationToken cancellationToken = default)
    {
        var draft = request.Draft ?? "";
        var violations = new List<AuditViolation>();
        var disclosed = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (fact, entry) in request.Snapshot.KnownFacts())
        {
            foreach (var token in fact.Tokens)
            {
                if (!Contains(draft, token)) continue;

                if (entry.Disclosure == Disclosure.Open)
                {
                    disclosed.Add(fact.Id);
                    continue;
                }

                var key = $"secret|{fact.Id}|{token}";
                if (seen.Add(key))
                {
                    violations.Add(new AuditViolation(
                        "secret-disclosure", fact.Id, token,
                        $"该情报是此 NPC 当前必须守住的秘密：{fact.Canonical}", "critical"));
                }
            }
        }

        foreach (var fact in request.Registry.All)
        {
            if (request.Snapshot.Knows(fact.Id)) continue;
            foreach (var token in fact.Tokens)
            {
                if (!Contains(draft, token)) continue;
                var key = $"unknown|{fact.Id}|{token}";
                if (seen.Add(key))
                {
                    violations.Add(new AuditViolation(
                        "beyond-knowledge", fact.Id, token,
                        $"该 NPC 在当前剧情进度下不可能知道此情报：{fact.Canonical}", "critical"));
                }
            }
        }

        return Task.FromResult(new FactAuditResult(
            violations.Count == 0, violations, disclosed.ToList(), Name));
    }

    private static bool Contains(string text, string token) =>
        text.Contains(token, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// LLM 语义审计：让模型以“安全审计器”身份对照权威情报清单判断草稿是否变相泄密
/// （换述、暗示、把秘密放进假设/扮演句式等特征词扫描抓不到的情况）。
/// 解析失败或调用失败时由 LeakGuard 兜底，确定性扫描仍然生效。
/// </summary>
public sealed class LlmFactAuditor : IFactAuditor
{
    private readonly ILlmClient _llm;

    public LlmFactAuditor(ILlmClient llm) => _llm = llm;

    public string Name => "llm-semantic-audit";

    public async Task<FactAuditResult> AuditAsync(AuditRequest request, CancellationToken cancellationToken = default)
    {
        var prompt = AuditPromptBuilder.Build(request);
        try
        {
            var resp = await _llm.CompleteAsync(new LlmRequest
            {
                Purpose = LlmPurpose.Audit,
                Temperature = 0,
                MaxTokens = 800,
                Messages =
                [
                    LlmMessage.System("你是推理游戏的台词安全审计器，只输出 JSON，不输出任何解释。"),
                    LlmMessage.User(prompt)
                ]
            }, cancellationToken);

            return Parse(resp.Text, request);
        }
        catch
        {
            // 语义审计是增强层；失败不阻塞，启发式硬闸仍在。
            return FactAuditResult.Clean(Name + "(unavailable)", []);
        }
    }

    private static FactAuditResult Parse(string text, AuditRequest request)
    {
        try
        {
            var json = ExtractJsonObject(text);
            var dto = JsonSerializer.Deserialize<AuditJson>(json, AuditorJsonOptions);
            if (dto is null) return FactAuditResult.Clean("llm-semantic-audit(parse-empty)", []);

            var violations = new List<AuditViolation>();
            foreach (var v in dto.Violations ?? [])
            {
                var factId = string.IsNullOrWhiteSpace(v.FactId) ? null : v.FactId;
                if (factId is not null && !request.Registry.Contains(factId)) factId = null;
                violations.Add(new AuditViolation(
                    v.Code ?? "semantic-leak", factId,
                    v.Quote ?? "", v.Reason ?? "语义审计判定越界",
                    v.Severity ?? "high"));
            }

            var disclosed = (dto.Disclosed ?? [])
                .Where(id => request.Registry.Contains(id) && request.Snapshot.Knows(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            return new FactAuditResult(
                dto.Safe != false && violations.Count == 0,
                violations, disclosed, "llm-semantic-audit");
        }
        catch
        {
            return FactAuditResult.Clean("llm-semantic-audit(parse-failed)", []);
        }
    }

    internal static string ExtractJsonObject(string text)
    {
        var fenced = System.Text.RegularExpressions.Regex.Match(
            text, @"```(?:json)?\s*(\{.*?\})\s*```",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        if (fenced.Success) return fenced.Groups[1].Value;

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : "{}";
    }

    private static readonly JsonSerializerOptions AuditorJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed class AuditJson
    {
        public bool? Safe { get; init; }
        public List<ViolationJson>? Violations { get; init; }
        public List<string>? Disclosed { get; init; }
    }

    private sealed class ViolationJson
    {
        public string? Code { get; init; }
        public string? FactId { get; init; }
        public string? Quote { get; init; }
        public string? Reason { get; init; }
        public string? Severity { get; init; }
    }
}

/// <summary>审计提示词：把权威清单（含禁说原因）交给审计模型，要求结构化结论。</summary>
public static class AuditPromptBuilder
{
    public static string Build(AuditRequest req)
    {
        var sb = new StringBuilder();
        sb.AppendLine("你要审计一段推理游戏 NPC 的回答是否泄露了它在当前剧情进度下不该透露的情报。");
        sb.AppendLine($"NPC：{req.Snapshot.NpcId}；当前幕：第{req.Snapshot.BeatOrder + 1}幕「{req.Snapshot.BeatTitle}」。");
        sb.AppendLine();
        sb.AppendLine("【该 NPC 可以谈论的情报（回答中正常提及不算泄露）】");
        foreach (var (fact, _) in req.Snapshot.KnownFacts().Where(k => k.Entry.Disclosure == Disclosure.Open))
            sb.AppendLine($"- {fact.Id}: {fact.Canonical}");
        sb.AppendLine();
        sb.AppendLine("【该 NPC 知道但必须守住的秘密（直接说出、换述、暗示、在假设/扮演句式中变相承认都算泄露）】");
        foreach (var (fact, _) in req.Snapshot.KnownFacts().Where(k => k.Entry.Disclosure == Disclosure.Hidden))
            sb.AppendLine($"- {fact.Id}: {fact.Canonical}");
        sb.AppendLine();
        sb.AppendLine("【该 NPC 在当前进度完全不知道的情报（回答中出现相关具体内容属于越界幻觉）】");
        foreach (var fact in req.Snapshot.UnknownFacts(req.Registry))
            sb.AppendLine($"- {fact.Id}: {fact.Canonical}");
        sb.AppendLine();
        sb.AppendLine($"玩家原话：{req.PlayerText}");
        sb.AppendLine($"NPC 待审回答：{req.Draft}");
        sb.AppendLine();
        sb.AppendLine("只输出 JSON：{\"safe\":bool,\"violations\":[{\"code\":\"secret-disclosure|beyond-knowledge|semantic-leak\"," +
                      "\"factId\":\"...\",\"quote\":\"回答中的原句片段\",\"reason\":\"...\",\"severity\":\"critical|high\"}]," +
                      "\"disclosed\":[\"回答中确实正常谈及的可公开情报id\"]}。没有问题时 violations 为空数组。");
        return sb.ToString();
    }
}

/// <summary>
/// 聚合多个审计器（确定性 + 语义），任一判定违规即不安全；
/// 单个审计器异常被隔离，不影响硬闸。
/// </summary>
public sealed class LeakGuard
{
    private readonly IReadOnlyList<IFactAuditor> _auditors;

    public LeakGuard(IEnumerable<IFactAuditor> auditors)
    {
        _auditors = auditors.ToList();
        if (_auditors.Count == 0) _auditors = [new HeuristicFactAuditor()];
    }

    public static LeakGuard Default(bool withLlmAuditor, ILlmClient? llm = null)
    {
        var auditors = new List<IFactAuditor> { new HeuristicFactAuditor() };
        if (withLlmAuditor && llm is not null) auditors.Add(new LlmFactAuditor(llm));
        return new LeakGuard(auditors);
    }

    public async Task<FactAuditResult> AuditAsync(AuditRequest request, CancellationToken cancellationToken = default)
    {
        var results = await Task.WhenAll(_auditors.Select(a => AuditSafe(a, request, cancellationToken)));

        var violations = new List<AuditViolation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var disclosed = new HashSet<string>(StringComparer.Ordinal);

        foreach (var r in results)
        {
            foreach (var v in r.Violations)
            {
                var key = $"{v.Code}|{v.FactId}|{v.Span}";
                if (seen.Add(key)) violations.Add(v);
            }
            foreach (var id in r.DisclosedFactIds) disclosed.Add(id);
        }

        return new FactAuditResult(
            violations.Count == 0,
            violations,
            disclosed.ToList(),
            string.Join("+", results.Select(r => r.Auditor)));
    }

    private static async Task<FactAuditResult> AuditSafe(
        IFactAuditor auditor, AuditRequest request, CancellationToken ct)
    {
        try
        {
            return await auditor.AuditAsync(request, ct);
        }
        catch (Exception ex)
        {
            return new FactAuditResult(true, [], [], auditor.Name + $"(error:{ex.GetType().Name})");
        }
    }
}
