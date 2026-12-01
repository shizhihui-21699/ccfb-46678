using NpcDialogue.Core.Model;

namespace NpcDialogue.Core.Knowledge;

/// <summary>一次八卦传播事件（用于日志、调试面板、玩家可见的“消息传开了”提示）。</summary>
public sealed record PropagationTransmission(
    string FactId,
    string FromNpc,
    string ToNpc,
    int BeatOrder,
    double Roll,
    double Chance);

/// <summary>推进一个节拍的完整结果：脚本授知、披露解锁、传播事件。</summary>
public sealed record BeatAdvanceReport(
    string BeatId,
    int BeatOrder,
    IReadOnlyList<BeatGrant> GrantsApplied,
    IReadOnlyList<DisclosureChange> ChangesApplied,
    IReadOnlyList<PropagationTransmission> Transmissions);

/// <summary>
/// 剧情导演：持有剧本、事实库与知识台账，负责节拍推进与 NPC 间情报传播。
/// 传播规则：只传“源 NPC 愿意公开谈论（Disclosure.Open）且 Fact.Gossipable”的情报，
/// 核心秘密（如真凶身份）不会通过八卦泄露；固定种子使传播可复现、可测试。
/// </summary>
public sealed class StoryDirector
{
    private readonly Scenario _scenario;
    private readonly Random _rng;

    public FactRegistry Facts { get; }
    public KnowledgeLedger Ledger { get; }

    public int CurrentBeatOrder { get; private set; } = -1;
    public string CurrentBeatId { get; private set; } = "";

    public StoryDirector(Scenario scenario, KnowledgeLedger? ledger = null, int? seed = null)
    {
        _scenario = scenario;
        Facts = new FactRegistry(scenario.Facts);
        Ledger = ledger ?? new KnowledgeLedger();
        _rng = new Random(seed ?? scenario.RandomSeed ?? Environment.TickCount);
    }

    public IReadOnlyList<StoryBeat> OrderedBeats =>
        _scenario.Beats.OrderBy(b => b.Order).ToList();

    public StoryBeat? CurrentBeat =>
        OrderedBeats.FirstOrDefault(b => b.Order == CurrentBeatOrder);

    public NpcKnowledgeSnapshot Snapshot(string npcId)
    {
        var beat = CurrentBeat;
        var entries = Ledger.Known(npcId);
        var factById = new Dictionary<string, Fact>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            var f = Facts.Get(e.FactId);
            if (f is not null) factById[f.Id] = f;
        }
        return new NpcKnowledgeSnapshot(npcId, CurrentBeatOrder, beat?.Title ?? "", entries, factById);
    }

    /// <summary>进入第一幕（应用第 0 幕的初始授知）。</summary>
    public BeatAdvanceReport Start()
    {
        var first = OrderedBeats.FirstOrDefault()
            ?? throw new InvalidOperationException("Scenario has no beats.");
        return AdvanceTo(first.Id);
    }

    /// <summary>推进到指定节拍（通常顺序调用 AdvanceOne）。</summary>
    public BeatAdvanceReport AdvanceTo(string beatId)
    {
        var beat = _scenario.Beats.FirstOrDefault(b => b.Id == beatId)
            ?? throw new ArgumentException($"Unknown beat: {beatId}", nameof(beatId));
        if (beat.Order < CurrentBeatOrder)
        {
            throw new InvalidOperationException(
                $"Cannot move back from beat order {CurrentBeatOrder} to {beat.Order}.");
        }

        CurrentBeatOrder = beat.Order;
        CurrentBeatId = beat.Id;

        var appliedGrants = new List<BeatGrant>();
        foreach (var grant in beat.Grants)
        {
            if (!Facts.Contains(grant.FactId))
            {
                throw new InvalidOperationException(
                    $"Beat {beat.Id} grants unknown fact {grant.FactId}.");
            }
            Ledger.Grant(grant.NpcId, new KnowledgeEntry(
                grant.FactId, beat.Order, beat.Id, grant.Disclosure, $"beat:{beat.Id}"));
            appliedGrants.Add(grant);
        }

        var appliedChanges = new List<DisclosureChange>();
        foreach (var change in beat.DisclosureChanges)
        {
            Ledger.ChangeDisclosure(change.NpcId, change.FactId, change.Disclosure);
            appliedChanges.Add(change);
        }

        var transmissions = Propagate(beat.Order);

        return new BeatAdvanceReport(
            beat.Id, beat.Order, appliedGrants, appliedChanges, transmissions);
    }

    public BeatAdvanceReport? AdvanceOne()
    {
        var next = OrderedBeats.FirstOrDefault(b => b.Order > CurrentBeatOrder);
        return next is null ? null : AdvanceTo(next.Id);
    }

    private List<PropagationTransmission> Propagate(int beatOrder)
    {
        var transmissions = new List<PropagationTransmission>();

        foreach (var edge in _scenario.GossipEdges)
        {
            foreach (var entry in Ledger.Known(edge.From))
            {
                // 秘密不走八卦：源角色当前不愿公开的情报不会被传出去。
                if (entry.Disclosure != Disclosure.Open) continue;

                var fact = Facts.Get(entry.FactId);
                if (fact is null || !fact.Gossipable) continue;

                if (edge.OnlyFacts is { Count: > 0 } &&
                    !edge.OnlyFacts.Contains(fact.Id))
                {
                    continue;
                }

                if (beatOrder - entry.AcquiredBeatOrder < edge.MinDelayBeats) continue;
                if (Ledger.Knows(edge.To, fact.Id)) continue;

                var roll = _rng.NextDouble();
                if (roll >= edge.Chance) continue;

                Ledger.Grant(edge.To, new KnowledgeEntry(
                    fact.Id, beatOrder, CurrentBeatId, Disclosure.Open,
                    $"gossip:{edge.From}"));

                transmissions.Add(new PropagationTransmission(
                    fact.Id, edge.From, edge.To, beatOrder, roll, edge.Chance));
            }
        }

        return transmissions;
    }
}
