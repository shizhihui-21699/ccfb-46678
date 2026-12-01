namespace NpcDialogue.Core.Model;

/// <summary>
/// 情报（事实）的披露策略。
/// Open：该 NPC 可以在对话中对玩家谈论（措辞仍受性格影响）。
/// Hidden：该 NPC 知道，但当前剧情阶段必须守住；注入提示词作为内心认知，
///         输出审计器把它的特征表述视为泄露。剧情可以通过 DisclosureChange 解锁。
/// </summary>
public enum Disclosure
{
    Open = 0,
    Hidden = 1
}

/// <summary>
/// 一条世界情报。所有 NPC 的认知边界都以 Fact 为单位定义。
/// Tokens 是“主张级”的高区分度特征短语（例如“陈德海下的毒”），
/// 绝不能放角色名这类 NPC 本就可以合法提及的裸实体，否则会误伤正常对话。
/// </summary>
public sealed record Fact(
    string Id,
    string Canonical,
    IReadOnlyList<string> Tokens,
    string? Category = null,
    bool Gossipable = true);
