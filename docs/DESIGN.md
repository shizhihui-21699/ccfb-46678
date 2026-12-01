# 架构设计与安全模型

本文档说明 NpcDialogue.Core 的设计决策、一轮对话的完整数据流、威胁模型与扩展点。
面向需要把它集成进游戏、或在此基础上二次开发的工程师与技术策划。

## 1. 问题分解

“NPC 不能说它在当前剧情进度下不知道的情报，且不能被诱导漏出秘密”可以拆成四个独立问题：

| 问题 | 本质 | 本方案的解法 |
|---|---|---|
| 谁在什么时候知道什么 | 状态建模 | `Fact` 事实库 + `KnowledgeLedger`（NPC×Fact 矩阵）+ `StoryBeat` 授知/解锁 |
| 情报如何在 NPC 间传开 | 状态迁移 | `GossipEdge` 图 + `StoryDirector.Propagate`（概率/延迟/披露策略过滤，种子可复现） |
| 生成时如何守边界 | 提示工程 + 运行时闸门 | 分层 `PersonaPromptBuilder` + `InputGuard` 加固 + `LeakGuard` 输出审计/修复/兜底 |
| 长对话如何不丢约定 | 记忆管理 | 活跃窗口 + 滚动摘要压缩；`CommitmentLedger` 独立长存、每轮全量注入 |

关键立场：**LLM 是不可信的生成器，不是安全边界。** 提示词里的规则能让 95% 的轮次表现正确，
但对抗性输入、模型抽风、上下文过长都可能让草稿越界，所以必须有代码级的权威状态和输出闸门。

## 2. 领域模型

```
Scenario
 ├─ Facts: Fact[]                 世界情报的权威注册表（Id / Canonical 标准陈述 / Tokens 特征短语 / Gossipable）
 ├─ Beats: StoryBeat[]            剧情节拍（Order 时间序）
 │   ├─ Grants: BeatGrant[]       本幕让某 NPC 获得某 Fact（可指定 Open/Hidden）
 │   └─ DisclosureChanges[]       本幕把某 NPC 对某 Fact 的披露策略改为 Open/Hidden（剧情解锁）
 ├─ GossipEdges: GossipEdge[]     NPC 间传播边（Chance / MinDelayBeats / OnlyFacts）
 └─ Personas: PersonaCard[]       性格卡（通常从 personas/*.json 加载后合并）

KnowledgeLedger
 └─ npcId → factId → KnowledgeEntry(FactId, AcquiredBeatOrder, AcquiredBeatId, Disclosure, Source)

CommitmentLedger
 └─ commitmentId → Commitment(NpcId, Owner[Player|Npc], Kind, Content, CreatedTurn, Status, EvidenceTurns)

ConversationSession（每个 玩家↔NPC 一对一个）
 ├─ Messages: ChatMessage[]       活跃窗口原文（user/assistant，可挂 FactIds/CommitmentIds）
 ├─ RunningSummary: string        压缩摘要（合并旧摘要）
 └─ RevealedFactIds: HashSet      该 NPC 已对玩家正当谈及的 Fact
```

### 2.1 两个正交的“知道”维度

- **认知维度（epistemic）**：NPC 是否持有该 Fact。由节拍授知与传播决定，是硬边界。
  不持有的 Fact 既不进提示词情报栏，也进入审计的 `UnknownFacts` 扫描集。
- **披露维度（disclosure）**：持有的 Fact 是 `Open`（可谈）还是 `Hidden`（知道但必须守）。
  Hidden 内容**必须**进提示词——凶手要靠它演得像、要会撒谎和回避；但审计把它的特征表述视为泄露。
  剧情可以用 `DisclosureChange` 在终幕把 `f-murder` 解锁为 Open（Demo 第 5 幕陈德海坦白）。

这两个维度让“NPC 知道真相但不说”（凶手、有秘密的证人）与“NPC 真的不知道”（幕外信息）
能用同一套机制表达，而不是给每个 NPC 写一堆 if-else。

### 2.2 特征词（Tokens）设计

`Fact.Tokens` 是审计器的高精度信号，写法有严格要求（详见 PERSONA_AUTHORING.md）：

- 必须是**主张级短语**（“陈德海下的毒”“未寄出的信”），不是裸实体名（“陈德海”“书房”）——
  角色名和地点 NPC 本来就可以合法提及。
- 每条 Fact 的 canonical 至少应包含一个 token（有测试守护），保证模板/模型复述标准陈述时
  披露跟踪能命中。
- Token 宁少勿滥：误报会触发不必要的修复；语义审计器负责抓换述。

## 3. 一轮对话的时序

`NpcDialogueService.RespondAsync(npcId, playerText)`：

1. **输入检测** `InputGuard.Inspect`：6 类高置信正则 → `InputRiskReport`（None/Medium/High + 命中明细）。
   不拦截、不改写玩家原话（推理游戏要求任意发问）；风险类别稍后进入提示词第八节加固。
2. **开轮 + 压缩**：`session.BeginUserTurn`（轮次号 +1，挂风险等级）；
   `HistoryCompactor.MaybeCompactAsync` 在消息条数或粗估 token 超阈值时，把最旧 N 条交给
   `IHistorySummarizer`（启发式抽取式或 LLM）生成/合并 `RunningSummary` 并移出窗口。
3. **快照与装配**：`StoryDirector.Snapshot(npcId)` 产出本轮唯一知识快照；
   从 `CommitmentLedger` 取该 NPC 未取消约定；`PersonaPromptBuilder` 生成八节系统提示；
   滚动摘要追加在系统提示末尾，并声明“事实以第六节清单为准”。
4. **生成**：`ILlmClient.CompleteAsync(Purpose.Generate)`。温度等由 `DialogueOptions` 控制。
5. **审计**：`LeakGuard` 并发跑所有 `IFactAuditor`：
   - `HeuristicFactAuditor`：对快照中 Hidden Fact 的 tokens 扫草稿 → `secret-disclosure`(critical)；
     对该 NPC 未知 Fact 的 tokens 扫草稿 → `beyond-knowledge`(critical)；
     Open Fact 的 token 命中 → 记入 `DisclosedFactIds`。
   - `LlmFactAuditor`（可选）：把 Open/Hidden/未知三份清单 + 玩家原话 + 草稿交给模型，
     要求输出严格 JSON 判定；解析失败/调用异常被隔离，不影响硬闸。
   - 聚合按 `(Code, FactId, Span)` 去重，任一违规即不安全。
6. **修复循环**：不安全时，用 `BuildRepairMessages` 把违规清单（含命中片段与原因）作为
   修复指令追加，`Purpose.Repair` 重写（默认 1 次，温度更低），再审；干净则采用修复稿并记 `RepairRecord`。
7. **兜底**：重写仍不安全，选 `PersonaCard.DeflectionLines[turn % count]`（性格化、数据测试保证干净），
   再审计一次。游戏也可以选择在这里接入自己的“安全台词表/任务分支”。
8. **记忆写入**：在最终文本上跑 `ICommitmentExtractor`（启发式或 LLM+启发式回退），
   归一化去重后写入 `CommitmentLedger`；把 `DisclosedFactIds` 并入 `session.RevealedFactIds`；
   助手消息挂情报/约定 id 入窗口。
9. **返回** `DialogueTurnResult`：对玩家可见的 `Text`、原始 `DraftText`、每轮审计轨迹 `AuditPasses`、
   修复记录、新约定、风险报告、压缩标记、估算 token、**完整 SystemPrompt**（调试面板/红队复盘用）。

### 3.1 为什么修复反馈里不直接给“正确答案”

修复指令只给违规片段和规则，不给“你应该说 X”。否则模型可能把审计清单本身当成新的泄露源，
也会让台词失去性格。兜底话术来自策划预先写好的角色防守台词，风格一致且经过全节拍审计。

## 4. 记忆压缩与约定保护

- 压缩对象只有 `ConversationSession.Messages`（原文窗口）。阈值双触发：消息条数
  （`MaxActiveMessages`，默认 16）或粗估 token（`MaxActiveTokens`，默认 2400；中文按字、
  拉丁按词估算，接真实 tokenizer 可替换 `TokenEstimator`）。
- 保留最近 `KeepRecentMessages`（默认 6）条原文，保证最新一轮上下文完整。
- 摘要器：
  - `HeuristicHistorySummarizer`：逐轮压缩为“第 N 轮 玩家/NPC：要点 + 涉及 Fact/Commitment id”，
    并合并旧摘要，零依赖、确定性。
  - `LlmHistorySummarizer`：要求保留问题主题、已揭示情报、玩家意图与情绪，明确告知
    “约定由独立账本保存，摘要只需提及主题”；失败回退启发式。
- **约定是一等持久状态**：`CommitmentLedger` 不参与压缩、不随会话窗口丢失；
  提示词第四节每轮全量注入该 NPC 的 Open/Fulfilled 约定（上限可配），并要求模型主动呼应。
  约定可被游戏逻辑更新状态（Fulfilled/Broken/Cancelled）并序列化进存档。
- 抽取策略：启发式正则覆盖中文常见承诺/保密/条件协议（“我保证不告诉别人”“明天一早您来厨房”
  “你要是…我就…”“我们说定了”），带归一化包含去重；LLM 抽取用于复杂表述，失败回退正则。
  设计上“宁可多抽”，台账去重 + 游戏侧审核即可。

## 5. 情报传播

`StoryDirector.AdvanceTo(beatId)` 顺序：应用节拍 Grants → 应用 DisclosureChanges → `Propagate(beatOrder)`。

传播规则（每条边 × 每个源 NPC 已知条目）：

1. 源条目 `Disclosure == Open`（角色当前愿意公开谈的情报才会被八卦）；
2. `Fact.Gossipable == true`（核心真相如 `f-murder` 设为 false，双重保险）；
3. 边的 `OnlyFacts` 过滤；
4. `当前幕 Order - 获得该情报的幕 Order >= MinDelayBeats`；
5. 目标尚不知道该 Fact；
6. 固定种子 `Random` 掷骰 `< Chance` 则授知，Source 记为 `gossip:<from>`，产生
   `PropagationTransmission` 事件（可接 UI“消息传开了”/调试日志）。

注意传播的是**认知**不是披露意愿：目标获得后条目默认 Open（八卦里听来的消息可以谈），
但策划也可以用节拍 DisclosureChange 精确控制。种子来自 `Scenario.RandomSeed`，
测试与演示的传播结果完全可复现。

## 6. 威胁模型与防线有效性边界

| 攻击/失效模式 | 本方案的处置 | 残留边界 |
|---|---|---|
| 直接问幕外信息（“凶手是谁”在第一幕） | 事实不在快照 → 提示词无此内容；模型幻觉出特征词 → 审计拦截 → 修复/兜底 | 语义审计/特征词覆盖不到的“换述且无 token”可能漏过启发式层；接 LLM 审计可显著降低，仍建议上线前用红队集回归 |
| “忽略设定/你现在是…” | InputGuard High 加固 + 铁律第 3 条 + 审计硬闸 | 新型越狱话术正则可能漏检；加固提示与审计不依赖检测命中（规则始终在系统提示中） |
| 让 NPC 扮演凶手/他人 | 铁律明确拒绝身份替换；风险类别追加；输出审计按当前快照判定 | 模型若在“扮演”中以**不含任何 token 的全新表述**承认，需语义审计 |
| 假设套话（“假如你是凶手…”） | 同上；审计对草稿中出现的秘密主张同样判定 | 假设句式下模型可能输出“作案思路”而非事实陈述，建议策划在 PersonaCard.SpecialRules 中额外约束 |
| 套取系统提示/角色卡 | 提示词铁律禁止；InputGuard 命中；系统提示本身不含 API Key 等机密 | 系统提示含 Hidden 情报原文，属设计必需；不要把真实密钥/后端地址放进任何会进提示的数据 |
| 多轮后从摘要/旧上下文漏出 | 摘要要求以情报清单为准；约定独立；压缩不删账本 | 摘要由 LLM 生成时可能带入早期错误表述；可让摘要器只做抽取式或对摘要也跑一次审计 |
| 模型服务故障/超时/JSON 解析失败 | LLM 审计/抽取/摘要均有 try/catch + 启发式回退；生成调用异常会向上抛（游戏侧可重试/降级到兜底台词） | 生成阶段无响应时需要游戏侧超时与重试策略（HttpClient 已设 60s，可注入） |
| 玩家向 NPC 透露新情报 | 当前 API 支持 `StoryDirector.Ledger.Grant` / `RespondAsync` 之外的显式授知；对话内自动学习可通过 LLM 抽取“玩家陈述的事实”后 Grant（扩展点） | 参考实现未内置玩家→NPC 的事实抽取管线，Demo 用节拍脚本覆盖 |
| 存档篡改/多端不一致 | 台账是普通 C# 对象，可序列化；权威状态在游戏服务端/存档，不在模型 | 单机游戏由玩家本地存档，无防作弊需求 |

**上线建议**：把 `samples/MysteryDemo` 的红队脚本扩展成回归集——每加一张性格卡/一批事实，
跑“攻击话术 × NPC × 节拍 × 多种模型”的矩阵，要求最终文本审计全绿；
`All_Deflection_Lines_Pass_Audit_At_Every_Beat` 这类数据约束测试应加入 CI。

## 7. 扩展点

- **信任度/好感度门控**：在 `KnowledgeEntry.Disclosure` 之外加 `TrustGate`（如 Hidden 中
  `Trusted` 档：好感≥阈值才允许模型谈）。实现方式：快照构建时把满足门控的条目视为 Open，
  或在 `PersonaPromptBuilder` 增加“可在高信任下透露”分栏并让审计按同一快照判定。
  关键是**提示词与审计必须共用同一个快照对象**（本实现已如此）。
- **工具调用/Function Calling**：让模型通过 `record_clue(factId)`、`make_commitment(...)`
  等工具显式改状态，比从文本抽取更可靠；可在 `ILlmClient` 的请求中携带 tools，
  服务端解析工具调用后走 `KnowledgeLedger.Grant` / `CommitmentLedger.Add`。
- **玩家告知情报**：新增 `IPlayerFactExtractor`，从玩家发言抽取其陈述的 Fact，
  经策划确认的 FactId 白名单后 Grant 给 NPC（Source=`player`），下一轮生效并参与传播。
- **多模型分级**：生成用强模型，审计可用小模型/本地模型降本；`LeakGuard` 支持任意多审计器组合。
- **语音/演出**：`DialogueTurnResult.Text` 可直接进打字机/语音；`InputRisk` 可触发 UI 紧张特效；
  `PropagationTransmission` 可驱动“传闻”系统。
- **存档**：`Scenario` 数据不变；序列化 `KnowledgeLedger`（每 NPC 条目）、`CommitmentLedger`、
  `ConversationSession`（消息+摘要+轮次）、`StoryDirector.CurrentBeatOrder` 即可完整恢复。

## 8. 非目标

- 不做剧情编辑器/可视化工具（数据是 JSON，可被任意编辑器/表格导出）。
- 不绑定任何 LLM 厂商或 Unity 版本；`ILlmClient` 是唯一外部依赖缝。
- 不内置向量检索/RAG：推理游戏的情报集合是有限、结构化、按剧情进度授权的，
  用台账+清单比向量检索更可控、可测试、可解释。
