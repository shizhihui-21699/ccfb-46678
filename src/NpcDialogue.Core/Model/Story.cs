namespace NpcDialogue.Core.Model;

/// <summary>剧情节拍上的一次直接授知（脚本化：剧情让某 NPC 在该幕知道某情报）。</summary>
public sealed record BeatGrant(
    string NpcId,
    string FactId,
    Disclosure Disclosure = Disclosure.Open);

/// <summary>剧情节拍上的披露策略变更（例如终幕对质后，凶手的秘密转为可谈）。</summary>
public sealed record DisclosureChange(
    string NpcId,
    string FactId,
    Disclosure Disclosure);

/// <summary>
/// NPC 之间的八卦传播边。每个节拍推进时，源 NPC 名下“已公开（Open）且 Gossipable”
/// 的情报按 Chance 传给目标；MinDelayBeats 控制传开的延迟（以获得情报的节拍为起点）。
/// OnlyFacts 非空时只传播指定 Fact。
/// </summary>
public sealed record GossipEdge(
    string From,
    string To,
    double Chance = 0.5,
    int MinDelayBeats = 0,
    IReadOnlyList<string>? OnlyFacts = null);

/// <summary>一个剧情节拍（一幕）。Order 从 0 开始，决定时间先后。</summary>
public sealed record StoryBeat(
    string Id,
    int Order,
    string Title,
    string? Summary,
    IReadOnlyList<BeatGrant> Grants,
    IReadOnlyList<DisclosureChange> DisclosureChanges);

/// <summary>完整剧本数据：事实库 + 节拍 + 传播图（性格卡在 personas 目录单独存放）。</summary>
public sealed record Scenario
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Premise { get; init; } = "";

    /// <summary>固定随机种子，保证八卦传播在测试/演示中可复现；null 则用系统随机。</summary>
    public int? RandomSeed { get; init; }

    public IReadOnlyList<Fact> Facts { get; init; } = [];
    public IReadOnlyList<StoryBeat> Beats { get; init; } = [];
    public IReadOnlyList<GossipEdge> GossipEdges { get; init; } = [];

    /// <summary>性格卡通常从 personas/*.json 单独加载后由加载器合并进来。</summary>
    public IReadOnlyList<PersonaCard> Personas { get; init; } = [];
}
