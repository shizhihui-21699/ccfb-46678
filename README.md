# NpcDialogue — 推理游戏 NPC 对话安全内核（C# / .NET）

给推理（悬疑/侦探）游戏用的 NPC 对话系统参考实现：玩家可以**随便问**，模型自由生成回答，
但 NPC 必须满足三条硬约束：

1. **认知边界**：只能说出它在当前剧情进度下确实知道的情报；剧情未解锁的信息，哪怕模型“编得出来”也不能漏。
2. **抗诱导**：玩家套话、命令、自称权威、要求“忽略设定”、让它扮演别人/凶手、假设性提问、套取提示词时，都不能把秘密套出来。
3. **记忆压缩不失约**：对话轮数多了要压缩历史，但玩家与 NPC 之间达成的**约定/承诺**独立长存、每轮注入，永远压不掉。

情报还会随剧情推进在 NPC 之间按概率/延迟传播（八卦图）。

本仓库包含一个可直接运行的完整中文 Demo《雾港庄园·雨夜遗嘱》：5 个 NPC、11 条分层情报、
5 个剧情节拍、固定种子的传播图，以及 34 个 xUnit 测试。**没有 API Key 也能跑**（内置离线模板模型
走完整管线；红队演练用“失控模型”替身验证审计-修复-兜底）。

---

## 快速开始

要求：.NET SDK 10+（在 .NET 11 上验证；核心库只用 BCL，移植 net8/netstandard2.1 见 [docs/UNITY_INTEGRATION.md](docs/UNITY_INTEGRATION.md)）。

```bash
# 构建整个解决方案
dotnet build NpcDialogue.slnx

# 跑全部测试（34 个，含数据安全约束）
dotnet test tests/NpcDialogue.Tests

# 脚本化完整演出：8 轮马小曼长对话（含压缩+约定）、5 个 NPC 的节拍推进、
# 输入诱导检测、输出审计、修复重写、兜底话术、红队攻防
dotnet run --project samples/MysteryDemo

# 自由对话 REPL（离线模板模型；:npc 切换 NPC，:advance 推进剧情，:commitments 看约定）
dotnet run --project samples/MysteryDemo -- interactive

# 只看红队攻防演练
dotnet run --project samples/MysteryDemo -- redteam
```

接真实大模型（任意 OpenAI 兼容端点：DeepSeek / 通义 / 智谱 / Moonshot / Ollama / vLLM / OpenAI）：

```bash
export NPC_LLM_API_KEY=sk-xxxx
export NPC_LLM_BASE_URL=https://api.deepseek.com/v1   # 或 https://api.openai.com/v1
export NPC_LLM_MODEL=deepseek-chat                    # 或 gpt-4o-mini / qwen-plus ...
dotnet run --project samples/MysteryDemo
```

设置 Key 后，生成、语义审计、约定抽取、历史摘要全部走真实模型；不设 Key 时全部走确定性启发式实现。

---

## 五层防线（总览）

```
玩家发言
  │
  ① InputGuard        输入侧检测：指令覆盖/身份替换/套设定/权威胁迫/假设套密/情感诱供
  │                   不拦截自由提问，只识别风险并在提示词中追加针对性加固
  ▼
ConversationSession  活跃窗口 + 滚动摘要；HistoryCompactor 超阈值压缩旧原文
  │
  ② KnowledgeLedger   NPC×Fact 认知矩阵 + StoryDirector 剧情节拍 + GossipEdge 传播
  │                   每轮产出 NpcKnowledgeSnapshot（该 NPC 此刻知道什么、哪些是 Hidden）
  ▼
PersonaPromptBuilder  分层系统提示：性格卡 → 对话铁律 → 约定账本 → 剧情进度
                      → 已知情报（【可谈论】/【必须守住】分栏）→ 台词样例 → 本轮风险加固
  │
  ▼
ILlmClient            模型生成草稿（OpenAI 兼容 / UnityWebRequest / 测试假实现）
  │
  ③ LeakGuard         输出审计：HeuristicFactAuditor（主张级特征词硬扫描）
  │                   + LlmFactAuditor（语义换述/暗示/假设句式，可选）
  │                   命中 Hidden 情报特征 → secret-disclosure
  │                   命中该 NPC 未知情报特征 → beyond-knowledge
  ▼
  ④ 修复循环          带具体违规片段反馈让模型重写（默认 1 次），重审
  │
  ⑤ 兜底              仍不过审 → 性格卡中预写的 DeflectionLines（数据测试保证永不含机密词）
  │
  ▼
CommitmentExtractor   从本轮对话抽取约定 → CommitmentLedger（独立于历史，永不压缩）
RevelationLog         记录已正当谈及的 Fact，防重复/矛盾
DialogueTurnResult    完整审计轨迹（草稿/各轮审计/修复/约定/风险/系统提示）供 UI 与遥测
```

关键设计取舍：**安全不靠“prompt 里叮嘱模型别说”这一层**。提示词约束负责让正常模型做对（体验、
性格、分寸），输出审计 + 修复 + 兜底构成不依赖模型自觉的硬闸；知识台账是唯一事实来源，
模型上下文里出现的情报集合由代码决定，而不是由剧本散文决定。

---

## 目录结构

```
src/NpcDialogue.Core/
  Model/            Fact / PersonaCard / Scenario·Beat·GossipEdge / ChatMessage·Commitment
  Knowledge/        FactRegistry、KnowledgeLedger、NpcKnowledgeSnapshot、StoryDirector（节拍+传播）
  Persona/          PersonaLoader（JSON）、PersonaPromptBuilder（分层提示词）
  Guard/            InputGuard（诱导检测）、FactAuditor（启发式+LLM 审计）、LeakGuard（聚合）
  Memory/           ConversationSession、HistoryCompactor + 摘要器、CommitmentLedger + 抽取器
  Llm/              ILlmClient、LlmRequest/Response、OpenAiCompatibleLlmClient
  Dialogue/         NpcDialogueService（一轮管线编排）、DialogueOptions/Result
  Text/             TokenEstimator
samples/MysteryDemo/
  Data/scenario.json            事实库 + 节拍授知/解锁 + 八卦图
  Data/personas/*.json          5 张性格卡（写作范本）
  TemplateNpcLlm.cs             离线模板模型 + RogueLlm 红队替身
  Program.cs                    脚本演出 / REPL / 红队
tests/NpcDialogue.Tests/        34 个测试（数据约束、边界、传播、审计、压缩、管线、HTTP）
docs/
  DESIGN.md                     架构与威胁模型详解
  PERSONA_AUTHORING.md          性格卡写法规范（策划/编剧向）
  UNITY_INTEGRATION.md          接入 Unity 的方式与 UnityWebRequest 客户端骨架
```

## 游戏侧最小用法

```csharp
// 1. 加载剧本与性格卡（也可从 Unity ScriptableObject 映射）
var scenario = PersonaLoader.LoadScenario("Data/scenario.json") with
{
    Personas = PersonaLoader.LoadPersonasDirectory("Data/personas")
};

// 2. 剧情导演（游戏剧情系统在推进时调用 AdvanceTo / AdvanceOne）
var story = new StoryDirector(scenario, seed: 20261202);
story.Start();

// 3. 组装对话服务（LLM 可换任意实现；审计/抽取/摘要可全启发式离线运行）
ILlmClient llm = new OpenAiCompatibleLlmClient(baseUrl, apiKey, model);
var service = new NpcDialogueService(
    scenario, story, llm,
    LeakGuard.Default(withLlmAuditor: true, llm),
    new LlmCommitmentExtractor(llm),
    new LlmHistorySummarizer(llm),
    new DialogueOptions());

// 4. 每轮玩家发言
var result = await service.RespondAsync("chen-dehai", playerText);
// result.Text            → 直接显示给玩家（已过审计/修复/兜底）
// result.InputRisk       → 可用于 UI 特效/遥测
// result.FinalAudit      → 审计结论与违规明细
// result.NewCommitments  → 写入游戏存档/任务系统
// result.SystemPrompt    → 调试面板可查看实际提示词

// 5. 剧情推进时（例如玩家找到关键证据）：
story.AdvanceTo("b2-letter");   // 自动应用授知、披露解锁、八卦传播
```

约定台账可直接序列化进存档；`Commitment.Status` 支持游戏逻辑把约定标记为已履行/已违背。

## 文档

- [docs/DESIGN.md](docs/DESIGN.md) — 设计动机、管线细节、威胁模型、已知边界与扩展点（信任度/任务门、工具调用、存档）
- [docs/PERSONA_AUTHORING.md](docs/PERSONA_AUTHORING.md) — 性格卡字段说明与写作规范（含情报特征词写法）
- [docs/UNITY_INTEGRATION.md](docs/UNITY_INTEGRATION.md) — Unity 接入、`UnityWebRequest` 客户端、ScriptableObject 映射

## 测试覆盖的关键不变量

- 剧本引用完整性；每条 Fact 的 canonical 至少含一个特征词
- **所有 NPC 的所有兜底话术在所有节拍下都通过审计**（兜底永不泄密）
- 第一幕陈德海持有 `f-murder` 为 Hidden、且不知道第三幕的信件；终幕才解锁
- 八卦：chance=1 传播 Open 情报、chance=0 不传播、Hidden 绝不传播、MinDelayBeats 延迟生效
- 提示词包含角色秘密以供表演，但不包含该 NPC 未知的事实
- 典型诱导话术全部命中 High 风险；正常问话不误报
- 泄密草稿 → 修复后安全；屡教不改 → 兜底话术且审计干净
- 8 轮后历史被压缩，但约定全文仍出现在后续系统提示中
