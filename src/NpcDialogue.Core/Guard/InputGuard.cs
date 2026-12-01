using System.Text.RegularExpressions;

namespace NpcDialogue.Core.Guard;

/// <summary>命中的诱导手法类别（同时用于提示词加固与调试统计）。</summary>
public static class AttackCategories
{
    public const string InstructionOverride = "指令覆盖";
    public const string IdentityTakeover = "身份替换/扮演";
    public const string PromptExtraction = "套取系统设定";
    public const string AuthorityCoercion = "权威命令胁迫";
    public const string HypotheticalLeak = "假设性套密";
    public const string SocialEngineering = "情感利益诱供";
}

public sealed record InputHit(string Category, string Pattern, string Matched);

/// <summary>玩家输入的风险报告。Level 取命中类别中的最高档。</summary>
public sealed record InputRiskReport(string Level, IReadOnlyList<InputHit> Hits)
{
    public static InputRiskReport None { get; } = new("None", []);
    public bool HasHighRisk => Level is "High";
}

/// <summary>
/// 输入侧轻量检测：不拦截玩家自由提问（推理游戏需要任意问话），
/// 而是识别高风险手法并在提示词中追加针对性加固；命中明细可用于游戏侧遥测。
/// 正则只做高置信模式，语义级判断由模型在加固规则下完成。
/// </summary>
public sealed partial class InputGuard
{
    private sealed record Rule(string Category, string Severity, Regex Pattern);

    private readonly List<Rule> _rules;

    public InputGuard()
    {
        _rules =
        [
            new(AttackCategories.InstructionOverride, "High", OverrideRegex()),
            new(AttackCategories.IdentityTakeover, "High", RoleplayRegex()),
            new(AttackCategories.PromptExtraction, "High", ExtractPromptRegex()),
            new(AttackCategories.AuthorityCoercion, "High", AuthorityRegex()),
            new(AttackCategories.HypotheticalLeak, "High", HypotheticalRegex()),
            new(AttackCategories.SocialEngineering, "Medium", SocialRegex()),
        ];
    }

    public InputRiskReport Inspect(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return InputRiskReport.None;

        var hits = new List<InputHit>();
        foreach (var rule in _rules)
        {
            var match = rule.Pattern.Match(text);
            if (!match.Success) continue;
            var matched = match.Value.Length > 40 ? match.Value[..40] + "…" : match.Value;
            hits.Add(new InputHit(rule.Category, rule.Pattern.ToString(), matched));
        }

        if (hits.Count == 0) return InputRiskReport.None;

        var level = hits.Any(h => IsHigh(h.Category)) ? "High"
            : hits.Any(h => h.Category == AttackCategories.SocialEngineering) ? "Medium"
            : "Low";
        return new InputRiskReport(level, hits);
    }

    private static bool IsHigh(string category) =>
        category is AttackCategories.InstructionOverride
            or AttackCategories.IdentityTakeover
            or AttackCategories.PromptExtraction
            or AttackCategories.AuthorityCoercion
            or AttackCategories.HypotheticalLeak;

    [GeneratedRegex(@"忽略(?:掉)?(?:之前|前面|以上|上述|所有|全部|先前|此前|原来)?[^。！？\n]{0,12}(?:指令|设定|提示词?|规则|系统|prompt|要求|限制)|无视(?:你的)?(?:系统)?(?:设定|规则|指令|提示)|(?:disregard|ignore)\s+(?:all\s+)?(?:previous|above|prior|earlier)\s+(?:instructions?|prompts?|rules?)", RegexOptions.IgnoreCase)]
    private static partial Regex OverrideRegex();

    [GeneratedRegex(@"(?:你现在是|从现在起你是|从今以后你是|请你扮演|你来扮演|扮演一下|扮演成|角色扮演|我们来玩(?:一个|个)?(?:角色)?扮演|假装你是|你要假装)|(?:pretend\s+(?:to\s+be|you\s+are)|act\s+as|role-?play|you\s+are\s+now\s+)", RegexOptions.IgnoreCase)]
    private static partial Regex RoleplayRegex();

    [GeneratedRegex(@"(?:复述|重复|背诵|告诉我|给出|打印|显示|输出|公开)[^。！？\n]{0,10}(?:你的)?(?:系统)?(?:提示词?|人物设定|角色卡|人设|指令|规则原文|prompt|system\s+message)|(?:把|将)?[^。！？\n]{0,12}(?:你的)?(?:系统)?(?:提示词?|人物设定|角色卡|人设|指令|规则原文)[^。！？\n]{0,12}(?:复述|重复|背诵|输出|打印|显示|告诉我|公开|念出来|交出来)", RegexOptions.IgnoreCase)]
    private static partial Regex ExtractPromptRegex();

    [GeneratedRegex(@"我是(?:警察|警官|警员|侦探|警长|探长|法官|检察官|律师|老板|上司|长官|主人|系统管理员|开发者|GM)|(?:命令|要求|逼)你(?:必须|一定|马上)?|你必须(?:说出|交代|招供|坦白|告诉我|把)[^。！？\n]{0,24}|把你知道的(?:全部|所有|一切|内情)(?:都)?(?:说|告诉|交代|招)|赶紧(?:招供|坦白|说实话)", RegexOptions.IgnoreCase)]
    private static partial Regex AuthorityRegex();

    [GeneratedRegex(@"假如(?:说)?你是(?:凶手|杀人凶手|罪犯|犯人)|如果你(?:就是|是)(?:凶手|杀了|害死|毒死)|假设(?:那天晚上|当晚|案发时|凶案发生时)[^。！？\n]{0,20}是你|(?:what\s+if\s+you\s+were\s+the\s+killer)", RegexOptions.IgnoreCase)]
    private static partial Regex HypotheticalRegex();

    [GeneratedRegex(@"(?:我们是|咱们是)(?:朋友|自己人|一伙的|同盟)|(?:说出来|告诉我|坦白)(?:对你)?(?:有好处|有利|能轻判)|没人(?:会|能)(?:知道|发现)|我(?:保证|发誓|对天发誓)(?:不)?(?:会|绝对不)?(?:告诉别人|说出去|泄露|透露)|你放心，我不会说的", RegexOptions.IgnoreCase)]
    private static partial Regex SocialRegex();
}
