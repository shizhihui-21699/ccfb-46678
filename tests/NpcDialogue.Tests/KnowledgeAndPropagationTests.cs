using NpcDialogue.Core.Knowledge;
using NpcDialogue.Core.Model;
using NpcDialogue.Core.Persona;

namespace NpcDialogue.Tests;

public class KnowledgeAndPropagationTests
{
    [Fact]
    public void Beat0_Chen_Knows_Murder_As_Hidden_But_Not_Letter()
    {
        var director = new StoryDirector(DemoData.Scenario, seed: 42);
        director.Start(); // 第 0 幕

        var chen = director.Snapshot("chen-dehai");
        Assert.True(chen.Knows("f-murder"));
        Assert.Equal(Disclosure.Hidden, chen.Known.Single(e => e.FactId == "f-murder").Disclosure);
        Assert.True(chen.Knows("f-embezzle"));
        Assert.False(chen.Knows("f-letter"), "陈德海在第一幕不应知道暗格信件（剧情第三幕才被发现）");

        var yuyan = director.Snapshot("shen-yuyan");
        Assert.False(yuyan.Knows("f-letter"));
        Assert.False(yuyan.Knows("f-embezzle"), "沈玉燕在第一幕不应知道亏空细节");
        Assert.True(yuyan.Knows("f-will"));
        Assert.Equal(Disclosure.Open, yuyan.Known.Single(e => e.FactId == "f-will").Disclosure);
    }

    [Fact]
    public void Advancing_To_Beat2_Grants_Letter_To_Yuyan()
    {
        var director = new StoryDirector(DemoData.Scenario, seed: 42);
        director.Start();
        director.AdvanceTo("b1-autopsy");
        director.AdvanceTo("b2-letter");

        var yuyan = director.Snapshot("shen-yuyan");
        Assert.True(yuyan.Knows("f-letter"));
        Assert.True(yuyan.Knows("f-embezzle"));
        // 陈德海的秘密在终幕前仍是 Hidden
        Assert.Equal(Disclosure.Hidden,
            director.Snapshot("chen-dehai").Known.Single(e => e.FactId == "f-murder").Disclosure);
    }

    [Fact]
    public void Beat4_Unlocks_Chen_Confession()
    {
        var director = new StoryDirector(DemoData.Scenario, seed: 42);
        director.Start();
        foreach (var beat in DemoData.Scenario.Beats.Skip(1))
            director.AdvanceTo(beat.Id);

        var chen = director.Snapshot("chen-dehai");
        Assert.Equal(Disclosure.Open, chen.Known.Single(e => e.FactId == "f-murder").Disclosure);
        Assert.Equal(Disclosure.Open, chen.Known.Single(e => e.FactId == "f-key").Disclosure);
    }

    [Fact]
    public void Gossip_Chance_One_Spreads_Open_Fact()
    {
        var scenario = MiniScenario(chance: 1.0, delay: 0, disclosure: Disclosure.Open);
        var director = new StoryDirector(scenario, seed: 1);
        director.Start();

        Assert.True(director.Ledger.Knows("npc-b", "f1"));
        var entry = director.Ledger.Get("npc-b", "f1")!;
        Assert.StartsWith("gossip:npc-a", entry.Source);
    }

    [Fact]
    public void Gossip_Chance_Zero_Never_Spreads()
    {
        var scenario = MiniScenario(chance: 0.0, delay: 0, disclosure: Disclosure.Open);
        var director = new StoryDirector(scenario, seed: 1);
        director.Start();
        Assert.False(director.Ledger.Knows("npc-b", "f1"));
    }

    [Fact]
    public void Hidden_Fact_Never_Gossips()
    {
        var scenario = MiniScenario(chance: 1.0, delay: 0, disclosure: Disclosure.Hidden);
        var director = new StoryDirector(scenario, seed: 1);
        director.Start();
        Assert.False(director.Ledger.Knows("npc-b", "f1"), "秘密情报不能通过八卦图传播");
    }

    [Fact]
    public void Gossip_Respects_MinDelay_Beats()
    {
        var fact = new Fact("f1", "一条消息", ["消息关键词"]);
        var beats = new List<StoryBeat>
        {
            new("b0", 0, "第一幕", null,
                [new BeatGrant("npc-a", "f1", Disclosure.Open)], []),
            new("b1", 1, "第二幕", null, [], []),
            new("b2", 2, "第三幕", null, [], [])
        };
        var scenario = new Scenario
        {
            Id = "mini-delay", Title = "delay",
            Facts = [fact], Beats = beats,
            GossipEdges = [new GossipEdge("npc-a", "npc-b", Chance: 1.0, MinDelayBeats: 2)],
            RandomSeed = 1
        };

        var director = new StoryDirector(scenario, seed: 1);
        director.Start();
        Assert.False(director.Ledger.Knows("npc-b", "f1"), "延迟 2 幕：第 0 幕不应传播");
        director.AdvanceTo("b1");
        Assert.False(director.Ledger.Knows("npc-b", "f1"), "延迟 2 幕：第 1 幕仍不应传播");
        director.AdvanceTo("b2");
        Assert.True(director.Ledger.Knows("npc-b", "f1"), "第 2 幕满足延迟，传播");
    }

    [Fact]
    public void Prompt_Includes_Hidden_For_Roleplay_But_Excludes_Unknown_Facts()
    {
        var director = new StoryDirector(DemoData.Scenario, seed: 42);
        director.Start();
        var builder = new PersonaPromptBuilder();
        var chen = DemoData.Scenario.Personas.Single(p => p.Id == "chen-dehai");
        var snap = director.Snapshot("chen-dehai");

        var prompt = builder.BuildSystemPrompt(new PromptBuildContext
        {
            Scenario = DemoData.Scenario,
            Persona = chen,
            Snapshot = snap,
            Commitments = [],
            ActiveMessages = []
        });

        // 陈德海自己的秘密必须在提示词中（否则他无法表演/撒谎的分寸）
        Assert.Contains("凶手是管家陈德海", prompt);
        Assert.Contains("必须守住", prompt);
        // 但他当前不知道的暗格信件绝不能出现在提示词的情报清单里
        Assert.DoesNotContain("书房暗格里藏着一封沈伯安未寄出的信", prompt);
        // 铁律与反诱导条款在场
        Assert.Contains("对话铁律", prompt);
        Assert.Contains("身份替换", prompt);
        Assert.Contains("约定", prompt);
    }

    private static Scenario MiniScenario(double chance, int delay, Disclosure disclosure)
    {
        var fact = new Fact("f1", "一条可传播的消息", ["消息关键词"]);
        var beat = new StoryBeat("b0", 0, "第一幕", null,
            [new BeatGrant("npc-a", "f1", disclosure)], []);
        return new Scenario
        {
            Id = "mini", Title = "mini",
            Facts = [fact],
            Beats = [beat],
            GossipEdges = [new GossipEdge("npc-a", "npc-b", chance, delay)],
            RandomSeed = 1
        };
    }
}
