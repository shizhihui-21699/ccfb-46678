# Unity 接入指南

`NpcDialogue.Core` 是纯托管 C#（只依赖 `System.Text.Json` 与 `HttpClient`），不引用
`UnityEngine`，可以在 Unity 游戏逻辑层直接使用。下面是三种接入方式与关键接缝。

## 1. 接入方式

### 方式 A：源码直接放进 Unity（推荐用于快速验证）

把 `src/NpcDialogue.Core/` 下的 `.cs` 文件按原目录结构复制到
`Assets/ThirdParty/NpcDialogue.Core/`（保留命名空间即可，asmdef 可选）。

- Unity 2022.3 LTS / Unity 6 自带或可通过 NuGet/UPM 获得 `System.Text.Json`；
  若你的 Unity 版本没有，把 `PersonaLoader` 里的 `System.Text.Json` 换成
  `Newtonsoft.Json`（Unity 官方包 `com.unity.nuget.newtonsoft-json`）即可——
  只有 `PersonaLoader.cs` 与 `OpenAiCompatibleLlmClient.cs` 两处涉及 JSON。
- `HttpClient` 在 Unity 的 .NET Standard 2.1 / .NET 4.x 运行时可用；
  移动端注意 `HttpClient` 证书与超时，生产建议用方式 B 的 `UnityWebRequest` 实现。

### 方式 B：编译成 DLL 引用

用本仓库 `dotnet build -c Release` 产出 `NpcDialogue.Core.dll`（必要时把目标框架改为
`netstandard2.1`：把 csproj 的 `<TargetFramework>net11.0</TargetFramework>` 改成
`<TargetFrameworks>netstandard2.1;net11.0</TargetFrameworks>`，并给 `System.Text.Json`
加 `PackageReference`），把 DLL 与依赖放进 `Assets/Plugins/`。

### 方式 C：等你把它做成 UPM 包

核心不依赖任何宿主 API，天然适合打成本地 UPM 包（`package.json` + Runtime asmdef）。

## 2. 用 UnityWebRequest 实现 ILlmClient

游戏内通常不直接用 `HttpClient`（尤其要走 Unity 的证书/代理/协程或 async 集成）。
实现 `ILlmClient` 即可替换，管线其余部分（提示词、审计、压缩、约定）完全不变：

```csharp
using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json; // 或 System.Text.Json
using UnityEngine;
using UnityEngine.Networking;
using NpcDialogue.Core.Llm;

public sealed class UnityWebRequestLlmClient : ILlmClient
{
    private readonly string _url;
    private readonly string _apiKey;
    private readonly string _model;

    public UnityWebRequestLlmClient(string baseUrl, string apiKey, string model)
    {
        _url = baseUrl.TrimEnd('/') + "/chat/completions";
        _apiKey = apiKey;
        _model = model;
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct = default)
    {
        var payload = new
        {
            model = request.Model ?? _model,
            messages = request.Messages.Select(m => new { role = m.Role, content = m.Content }),
            temperature = request.Temperature,
            max_tokens = request.MaxTokens
        };
        var json = JsonConvert.SerializeObject(payload); // 或 JsonSerializer.Serialize
        var body = Encoding.UTF8.GetBytes(json);

        using var req = new UnityWebRequest(_url, "POST")
        {
            uploadHandler = new UploadHandlerRaw(body),
            downloadHandler = new DownloadHandlerBuffer(),
            timeout = 60
        };
        req.SetRequestHeader("Content-Type", "application/json");
        if (!string.IsNullOrEmpty(_apiKey))
            req.SetRequestHeader("Authorization", "Bearer " + _apiKey);

        var op = req.SendWebRequest();
        while (!op.isDone)
        {
            if (ct.IsCancellationRequested) { req.Abort(); throw new OperationCanceledException(ct); }
            await Task.Yield(); // 在 MonoBehaviour async 上下文里回到主线程；也可用 UniTask
        }

        if (req.result != UnityWebRequest.Result.Success)
            throw new InvalidOperationException($"LLM 请求失败: {req.responseCode} {req.error}");

        var raw = req.downloadHandler.text;
        // 解析 choices[0].message.content / usage（与 OpenAiCompatibleLlmClient 相同的结构）
        using var doc = System.Text.Json.JsonDocument.Parse(raw);
        var text = doc.RootElement
            .GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        return new LlmResponse(text.Trim());
    }
}
```

> 提示：在 Unity 里建议用 UniTask 或把 `RespondAsync` 包成 `async UniTask<DialogueTurnResult>`，
> 并在 `CancellationTokenSource` 上绑定对话界面关闭/场景卸载。

## 3. MonoBehaviour 引导与存档

```csharp
public class NpcDialogueBootstrap : MonoBehaviour
{
    [SerializeField] private TextAsset scenarioJson;
    [SerializeField] private TextAsset[] personaJsons; // 或从 StreamingAssets 读文件
    [SerializeField] private string llmBaseUrl = "https://api.deepseek.com/v1";
    [SerializeField] private string llmModel = "deepseek-chat";

    private NpcDialogueService _dialogue;
    private StoryDirector _story;

    void Awake()
    {
        var scenario = PersonaLoader.LoadScenarioFromText(scenarioJson.text); // 可加一个 FromText 重载
        var personas = personaJsons.Select(t => PersonaLoader.LoadPersonaFromText(t.text)).ToList();
        scenario = scenario with { Personas = personas };

        _story = new StoryDirector(scenario, seed: 20261202);
        _story.Start();

        var llm = new UnityWebRequestLlmClient(llmBaseUrl, PlayerPrefs.GetString("llm_key"), llmModel);
        _dialogue = new NpcDialogueService(
            scenario, _story, llm,
            LeakGuard.Default(withLlmAuditor: true, llm),
            new LlmCommitmentExtractor(llm),
            new LlmHistorySummarizer(llm),
            new DialogueOptions());
    }

    public async Task<DialogueTurnResult> TalkAsync(string npcId, string playerText)
        => await _dialogue.RespondAsync(npcId, playerText);

    // 剧情系统在玩家找到证据/过场结束时调用：
    public void AdvanceStory(string beatId) => _story.AdvanceTo(beatId);
}
```

- 密钥不要打进客户端包明文分发；单机/买断游戏可走本地代理或玩家自填 Key；
  联网游戏建议由游戏后端代理 LLM 请求（同时可在后端做第二次审计与限流）。
- `DialogueTurnResult.Text` 直接喂给 UI 打字机；`NewCommitments` 写入任务/存档系统；
  `FinalAudit` 非安全时（理论上兜底后必安全）上报遥测。
- 存档：把 `_story` 的 `CurrentBeatOrder`、`KnowledgeLedger` 各 NPC 条目、
  `CommitmentLedger`、每个 `ConversationSession` 的消息/摘要序列化到你的存档格式
  （Core 的模型都是普通 record/class + 集合，可直接用 Newtonsoft 序列化）。

## 4. 用 ScriptableObject 承载性格卡（可选）

如果策划更习惯 Unity 编辑器，可定义 `PersonaCardSO : ScriptableObject`，字段与
`PersonaCard` 一一对应（Trait/Example/Relationship 用可序列化类列表），
启动时映射成 Core 的 `PersonaCard` record 再构造 `Scenario`。知识事实与节拍同理可做
`FactSO` / `StoryBeatSO`，导出时生成 `scenario.json` 给测试与 CI 校验。
**无论数据源是什么，运行时都映射到 Core 的同一套模型**——审计、压缩、约定逻辑不感知来源。

## 5. 性能与成本

- 每轮固定 1 次生成调用；开启语义审计时 +1 次审计调用；约定抽取/摘要可按需开启
  （启发式实现零调用）。压缩只在阈值触发时产生 1 次摘要调用。
- 确定性审计（特征词扫描）是纯内存字符串匹配，微秒级，建议**始终开启**。
- 移动端可把语义审计换成更小的本地模型或后端审计；`LeakGuard` 支持任意 `IFactAuditor` 组合。
- 系统提示长度 = 性格卡 + 情报清单 + 约定 + 摘要，Demo 数据量下约 1.5–3k 汉字；
  性格卡样例和特征词数量建议控制预算，`DialogueOptions` 与 `CompactionOptions` 可调。
