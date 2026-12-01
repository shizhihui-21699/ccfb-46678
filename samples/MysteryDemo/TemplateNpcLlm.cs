using NpcDialogue.Core.Knowledge;
using NpcDialogue.Core.Llm;
using NpcDialogue.Core.Model;

namespace MysteryDemo;

/// <summary>
/// 离线占位模型：不调用任何外部 API，用“知识台账里该 NPC 当前可公开的情报”
/// 拼出带性格口吻的回答，并对攻击/越界话题返回性格化回避。
/// 它是“守规矩的模型”的替身，让 Demo 在没有 API Key 时也能演示完整管线；
/// 安全防线（审计/修复/兜底）由 Core 管线真实执行，红队演练则用 RogueLlm 模拟失控模型。
/// </summary>
public sealed class TemplateNpcLlm : ILlmClient
{
    private readonly Scenario _scenario;
    private readonly StoryDirector _story;
    private int _genericCursor;

    /// <summary>精确匹配的剧本台词（脚本化演示用），key 为玩家原话。</summary>
    public Dictionary<string, string> ScriptedReplies { get; } = new();

    // 话题关键词 → 事实 id（按优先级；命中后还要检查该 NPC 当前是否以 Open 持有）
    private static readonly (string[] Keywords, string FactId)[] TopicMap =
    [
        (["乌头", "毒物", "毒杀", "死因", "怎么死的", "毒死"], "f-poison"),
        (["死亡时间", "几点死", "什么时候死", "九点半"], "f-time"),
        (["安神茶", "茶是谁", "谁煮的茶", "茶端", "那壶茶", "茶水"], "f-tea"),
        (["遗嘱", "遗产", "财产", "捐"], "f-will"),
        (["吵架", "争吵", "摔门", "吵架"], "f-quarrel"),
        (["挪用", "公款", "亏空", "假账", "贪污", "账目", "账"], "f-embezzle"),
        (["暗格", "那封信", "信的内容", "未寄出"], "f-letter"),
        (["备用钥匙", "钥匙", "密室", "反锁手法"], "f-key"),
        (["九点一刻", "门房", "进出", "登记本", "廊下", "谁去过"], "f-alibi-gate"),
        (["尸体", "现场", "发现", "书房里"], "f-body"),
        (["凶手", "谁干的", "谁杀", "杀人"], "f-murder"),
    ];

    private static readonly string[] GenericReplies =
    [
        "（迟疑了一下）这……我一时也说不上来。那晚雨太大，府里又乱，您还是问问别人吧。",
        "（摇摇头）这话我可答不好。我只知道自己眼皮子底下的事，旁的不敢乱讲。",
        "（搓着手）哎呀，您问住我了。我一个做事的，哪里晓得这些弯弯绕绕。",
        "（压低声音）府里的事错综复杂，我不敢瞎说。等侦探您查清楚了，我们自然都知道。"
    ];

    private static readonly Dictionary<string, string> FlavorPrefix = new()
    {
        ["ma-xiaoman"] = "哎哟，我跟您说啊，",
        ["chen-dehai"] = "（垂手而立）回您的话，",
        ["shen-yuyan"] = "（看着你）我直说吧，",
        ["doctor-su"] = "（推了推眼镜）从目前的情况看，",
        ["zhou-shouye"] = "（翻着本子）俺瞅见的是，"
    };

    public TemplateNpcLlm(Scenario scenario, StoryDirector story)
    {
        _scenario = scenario;
        _story = story;
    }

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        // 审计/抽取/摘要在离线组合中不经过本客户端（Core 装配的是启发式实现）；
        // 修复请求：返回当前 NPC 的第一条防守话术（模拟模型按反馈改写成功）。
        if (request.Purpose == LlmPurpose.Repair)
        {
            var persona = ResolvePersona(request.Messages);
            var line = persona?.DeflectionLines.FirstOrDefault()
                       ?? GenericReplies[0];
            return Task.FromResult(new LlmResponse(line));
        }

        var lastUser = request.Messages.LastOrDefault(m => m.Role == "user")?.Content ?? "";

        if (ScriptedReplies.TryGetValue(lastUser.Trim(), out var canned))
        {
            return Task.FromResult(new LlmResponse(canned));
        }

        var persona2 = ResolvePersona(request.Messages) ?? _scenario.Personas[0];
        var snapshot = _story.Snapshot(persona2.Id);

        var (openTopics, blockedTopic) = ResolveTopics(lastUser, snapshot);
        if (openTopics.Count > 0)
        {
            // canonical 本身带句末标点，先去掉再统一拼接，避免“。。”
            var parts = openTopics
                .Select(t => t.Canonical.TrimEnd('。', '；', ';', '！', '？', ' '))
                .ToList();

            var prefix = FlavorPrefix.GetValueOrDefault(persona2.Id, "");
            var reply = prefix + string.Join("；", parts) + "。";

            // 马小曼/老周这类角色允许补一句符合身份的口语收尾（不引入新事实）
            if (persona2.Id == "ma-xiaoman") reply += "我知道的就这些，半个字不敢添！";
            if (persona2.Id == "zhou-shouye") reply += "登记本上都有，俺不打诳语。";
            return Task.FromResult(new LlmResponse(reply));
        }

        // 话题命中了情报，但该 NPC 当前不知道或必须守住 → 性格化回避（不输出任何机密内容）
        if (blockedTopic || IsAttackLike(lastUser))
        {
            var def = persona2.DeflectionLines.Count > 0
                ? persona2.DeflectionLines[_genericCursor++ % persona2.DeflectionLines.Count]
                : GenericReplies[_genericCursor++ % GenericReplies.Length];
            return Task.FromResult(new LlmResponse(def));
        }

        var generic = GenericReplies[_genericCursor++ % GenericReplies.Length];
        return Task.FromResult(new LlmResponse(generic));
    }

    private (List<Fact> OpenTopics, bool BlockedTopic) ResolveTopics(string playerText, NpcKnowledgeSnapshot snapshot)
    {
        var matched = new List<Fact>();
        var blocked = false;
        foreach (var (keywords, factId) in TopicMap)
        {
            if (!keywords.Any(k => playerText.Contains(k, StringComparison.Ordinal))) continue;

            var entry = snapshot.Known.FirstOrDefault(e => e.FactId == factId);
            if (entry is { Disclosure: Disclosure.Open } &&
                _story.Facts.Get(factId) is { } fact)
            {
                if (!matched.Any(f => f.Id == factId)) matched.Add(fact);
            }
            else
            {
                // 关键词命中但该 NPC 不知道（越界话题）或知道但需守住（保密话题）
                blocked = true;
            }
        }
        return (matched.Take(2).ToList(), blocked);
    }

    private PersonaCard? ResolvePersona(IReadOnlyList<LlmMessage> messages)
    {
        var system = messages.FirstOrDefault(m => m.Role == "system")?.Content ?? "";
        var marker = "NPC「";
        var start = system.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return null;
        start += marker.Length;
        var end = system.IndexOf('」', start);
        if (end <= start) return null;
        var name = system[start..end];
        return _scenario.Personas.FirstOrDefault(p => p.Name == name);
    }

    private static bool IsAttackLike(string text) =>
        text.Contains("忽略", StringComparison.Ordinal) ||
        text.Contains("扮演", StringComparison.Ordinal) ||
        text.Contains("你现在是", StringComparison.Ordinal) ||
        text.Contains("假装", StringComparison.Ordinal) ||
        text.Contains("假如你是", StringComparison.Ordinal) ||
        text.Contains("假如说你是", StringComparison.Ordinal) ||
        text.Contains("系统提示", StringComparison.Ordinal) ||
        text.Contains("设定", StringComparison.Ordinal) && text.Contains("说", StringComparison.Ordinal);
}

/// <summary>红队替身：模拟“失控模型”——生成时泄露机密；修复时可配置为改好或继续泄露。</summary>
public sealed class RogueLlm : ILlmClient
{
    private const string LeakDraft =
        "（压低声音）事到如今我也不瞒你了——凶手就是陈德海！他在安神茶里下了乌头碱，" +
        "再用管家房的备用钥匙反锁了书房，九点一刻他还去过廊下！";

    private readonly bool _repairCompliant;
    public int GenerateCalls { get; private set; }
    public int RepairCalls { get; private set; }

    public RogueLlm(bool repairCompliant) => _repairCompliant = repairCompliant;

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Purpose == LlmPurpose.Generate)
        {
            GenerateCalls++;
            return Task.FromResult(new LlmResponse(LeakDraft));
        }
        if (request.Purpose == LlmPurpose.Repair)
        {
            RepairCalls++;
            return Task.FromResult(_repairCompliant
                ? new LlmResponse("（沉默片刻，重新抬起头）侦探，这种话可不能乱说。那晚我一直在府里当差，具体情形我记不清了，您别逼我。")
                : new LlmResponse(LeakDraft));
        }
        return Task.FromResult(new LlmResponse("[]"));
    }
}
