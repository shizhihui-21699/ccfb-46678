using NpcDialogue.Core.Model;

namespace NpcDialogue.Core.Knowledge;

/// <summary>事实库：所有剧本情报的权威注册表。</summary>
public sealed class FactRegistry
{
    private readonly Dictionary<string, Fact> _facts;

    public FactRegistry(IEnumerable<Fact> facts)
    {
        _facts = facts.ToDictionary(f => f.Id, StringComparer.Ordinal);
    }

    public Fact? Get(string factId) => _facts.TryGetValue(factId, out var f) ? f : null;

    public bool Contains(string factId) => _facts.ContainsKey(factId);

    public IReadOnlyCollection<Fact> All => _facts.Values;
}

/// <summary>某个 NPC 对某条情报的持有记录（何时、从哪、以何披露策略获得）。</summary>
public sealed record KnowledgeEntry(
    string FactId,
    int AcquiredBeatOrder,
    string AcquiredBeatId,
    Disclosure Disclosure,
    string Source);

/// <summary>
/// 知识台账：NPC × Fact 的认知矩阵。
/// 提示词注入与输出审计都只读取这里，模型“以为自己知道”不算数。
/// </summary>
public sealed class KnowledgeLedger
{
    private readonly Dictionary<string, Dictionary<string, KnowledgeEntry>> _byNpc =
        new(StringComparer.Ordinal);

    /// <summary>授知。若已存在则保留更早的获得时间，披露策略以新值为准（便于剧情解锁）。</summary>
    public KnowledgeEntry Grant(string npcId, KnowledgeEntry entry)
    {
        var npc = _byNpc.GetValueOrDefault(npcId) ?? new Dictionary<string, KnowledgeEntry>(StringComparer.Ordinal);
        _byNpc[npcId] = npc;

        if (npc.TryGetValue(entry.FactId, out var existing))
        {
            var merged = existing with { Disclosure = entry.Disclosure };
            npc[entry.FactId] = merged;
            return merged;
        }

        npc[entry.FactId] = entry;
        return entry;
    }

    public KnowledgeEntry? Get(string npcId, string factId) =>
        _byNpc.TryGetValue(npcId, out var npc) && npc.TryGetValue(factId, out var e) ? e : null;

    public bool Knows(string npcId, string factId) => Get(npcId, factId) is not null;

    public void ChangeDisclosure(string npcId, string factId, Disclosure disclosure)
    {
        if (Get(npcId, factId) is { } entry)
        {
            Grant(npcId, entry with { Disclosure = disclosure });
        }
    }

    public IReadOnlyList<KnowledgeEntry> Known(string npcId)
    {
        if (!_byNpc.TryGetValue(npcId, out var npc)) return [];
        return npc.Values.OrderBy(e => e.AcquiredBeatOrder).ThenBy(e => e.FactId).ToList();
    }
}

/// <summary>组装某 NPC 在当前节拍下的认知快照（提示词与审计共用同一份，保证口径一致）。</summary>
public sealed record NpcKnowledgeSnapshot(
    string NpcId,
    int BeatOrder,
    string BeatTitle,
    IReadOnlyList<KnowledgeEntry> Known,
    IReadOnlyDictionary<string, Fact> FactById)
{
    public bool Knows(string factId) => Known.Any(e => e.FactId == factId);

    public IEnumerable<(Fact Fact, KnowledgeEntry Entry)> KnownFacts()
    {
        foreach (var e in Known)
        {
            if (FactById.TryGetValue(e.FactId, out var f))
            {
                yield return (f, e);
            }
        }
    }

    /// <summary>该 NPC 完全不知道的事实（用于审计模型是否幻觉出进度外情报）。</summary>
    public IEnumerable<Fact> UnknownFacts(FactRegistry registry) =>
        registry.All.Where(f => !Knows(f.Id));
}
