namespace NpcDialogue.Core.Model;

/// <summary>性格特质：强度 + 具体描述 + 在对话中的行为表现（写作指南见 docs/PERSONA_AUTHORING.md）。</summary>
public sealed record PersonaTrait(
    string Name,
    int Intensity,
    string Description,
    string Behavior);

/// <summary>与其他 NPC 的关系，供模型调整语气与立场。</summary>
public sealed record PersonaRelationship(
    string TargetNpcId,
    string TargetName,
    string Relation,
    string Attitude);

/// <summary>少量精选台词样例，用于few-shot校准语气与“正确守住秘密”的分寸。</summary>
public sealed record PersonaExample(
    string Player,
    string Npc,
    string? Note = null);

/// <summary>
/// NPC 性格卡（作者可编辑的 JSON，见 samples/MysteryDemo/Data/personas）。
/// 设计原则：性格不是形容词堆砌，而是“可执行的行为规则 + 台词样例 + 防守话术”。
/// </summary>
public sealed record PersonaCard
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Role { get; init; } = "";
    public string Age { get; init; } = "";

    /// <summary>外貌、神态、当下处境（帮助模型进入状态，不承载机密情报）。</summary>
    public string Appearance { get; init; } = "";

    /// <summary>第一人称视角的背景故事；只写该角色自己知道的事。</summary>
    public string Background { get; init; } = "";

    /// <summary>语言风格总述：句长、用词层次、情绪基调。</summary>
    public string Voice { get; init; } = "";

    public IReadOnlyList<PersonaTrait> Traits { get; init; } = [];
    public IReadOnlyList<string> Motivations { get; init; } = [];
    public IReadOnlyList<PersonaRelationship> Relationships { get; init; } = [];

    /// <summary>口头禅、句式、语气词（提示模型自然使用，不要每句堆砌）。</summary>
    public IReadOnlyList<string> SpeechHabits { get; init; } = [];

    public IReadOnlyList<PersonaExample> Examples { get; init; } = [];

    /// <summary>被追问/诱导且审计拦截后，兜底使用的性格化安全话术（必须不含任何机密特征词）。</summary>
    public IReadOnlyList<string> DeflectionLines { get; init; } = [];

    /// <summary>该角色专属的额外对话规则（可选）。</summary>
    public string? SpecialRules { get; init; }
}
