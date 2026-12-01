using System.Text.RegularExpressions;
using NpcDialogue.Core.Model;

namespace NpcDialogue.Core.Memory;

/// <summary>
/// 约定台账：玩家与每个 NPC 之间的承诺/协议独立存储。
/// 历史压缩只压缩对话原文与摘要，绝不触碰这里；每轮提示词全量注入未取消约定。
/// </summary>
public sealed partial class CommitmentLedger
{
    private readonly Dictionary<string, Commitment> _items = new(StringComparer.Ordinal);

    public IReadOnlyCollection<Commitment> All => _items.Values.OrderBy(c => c.CreatedTurn).ToList();

    public IReadOnlyList<Commitment> ForNpc(string npcId) =>
        All.Where(c => c.NpcId == npcId).ToList();

    public Commitment Add(Commitment commitment)
    {
        if (_items.TryGetValue(commitment.Id, out var existing)) return existing;
        _items[commitment.Id] = commitment;
        return commitment;
    }

    public bool HasSimilar(string npcId, string normalizedContent) =>
        _items.Values.Any(c => c.NpcId == npcId && Normalize(c.Content) == normalizedContent);

    public bool TryUpdateStatus(string id, CommitmentStatus status)
    {
        if (!_items.TryGetValue(id, out var c)) return false;
        _items[id] = c.WithStatus(status);
        return true;
    }

    /// <summary>归一化用于去重：去标点空白、转小写。</summary>
    public static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var noPunct = Punctuation().Replace(text, "");
        return noPunct.Trim().ToLowerInvariant();
    }

    [GeneratedRegex(@"[\s，。！？；：、""''「」『』（）()\[\]【】,.!?;:\-—…·~～]")]
    private static partial Regex Punctuation();
}
