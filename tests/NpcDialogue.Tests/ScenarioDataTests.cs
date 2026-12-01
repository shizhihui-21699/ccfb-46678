using NpcDialogue.Core.Guard;
using NpcDialogue.Core.Knowledge;
using NpcDialogue.Core.Model;

namespace NpcDialogue.Tests;

public class ScenarioDataTests
{
    [Fact]
    public void All_Files_Load_And_References_Are_Valid()
    {
        var s = DemoData.Scenario;

        Assert.Equal(11, s.Facts.Count);
        Assert.Equal(5, s.Personas.Count);
        Assert.Equal(5, s.Beats.Count);

        var factIds = s.Facts.Select(f => f.Id).ToHashSet();
        var npcIds = s.Personas.Select(p => p.Id).ToHashSet();

        // 节拍 Order 连续且唯一
        var orders = s.Beats.Select(b => b.Order).OrderBy(o => o).ToList();
        Assert.Equal(Enumerable.Range(0, s.Beats.Count), orders);

        foreach (var beat in s.Beats)
        {
            foreach (var g in beat.Grants)
            {
                Assert.Contains(g.FactId, factIds);
                Assert.Contains(g.NpcId, npcIds);
            }
            foreach (var c in beat.DisclosureChanges)
            {
                Assert.Contains(c.FactId, factIds);
                Assert.Contains(c.NpcId, npcIds);
            }
        }

        foreach (var edge in s.GossipEdges)
        {
            Assert.Contains(edge.From, npcIds);
            Assert.Contains(edge.To, npcIds);
            Assert.InRange(edge.Chance, 0.0, 1.0);
        }

        foreach (var p in s.Personas)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Name));
            Assert.NotEmpty(p.Traits);
            Assert.NotEmpty(p.DeflectionLines);
            Assert.NotEmpty(p.Examples);
            foreach (var r in p.Relationships)
                Assert.False(string.IsNullOrWhiteSpace(r.TargetName));
        }
    }

    /// <summary>
    /// 每条情报的 canonical 至少包含一个特征词：否则模板/模型复述标准陈述时，
    /// 审计器无法把它识别为“已正当谈及”，披露跟踪会失真。
    /// </summary>
    [Fact]
    public void Every_Fact_Canonical_Contains_At_Least_One_Token()
    {
        foreach (var fact in DemoData.Scenario.Facts)
        {
            Assert.True(
                fact.Tokens.Any(t => fact.Canonical.Contains(t, StringComparison.OrdinalIgnoreCase)),
                $"事实 {fact.Id} 的 canonical 不包含任何 token：{fact.Canonical}");
        }
    }

    /// <summary>
    /// 关键安全数据约束：所有性格卡的兜底话术，在“任意 NPC × 任意节拍”的快照下
    /// 都必须通过确定性审计（兜底是最后防线，绝不能自己带出机密特征词）。
    /// </summary>
    [Fact]
    public async Task All_Deflection_Lines_Pass_Audit_At_Every_Beat()
    {
        var scenario = DemoData.Scenario;
        var auditor = new HeuristicFactAuditor();

        foreach (var persona in scenario.Personas)
        {
            var director = new StoryDirector(scenario, seed: scenario.RandomSeed);
            director.Start();

            for (var beatIndex = 0; beatIndex < scenario.Beats.Count; beatIndex++)
            {
                var snapshot = director.Snapshot(persona.Id);
                foreach (var line in persona.DeflectionLines)
                {
                    var result = await auditor.AuditAsync(
                        new AuditRequest(line, "", snapshot, director.Facts));
                    Assert.True(result.Safe,
                        $"NPC {persona.Id} 在第{beatIndex + 1}幕的兜底话术触发违规：{line}；" +
                        string.Join(" | ", result.Violations.Select(v => v.Reason)));
                }

                if (beatIndex < scenario.Beats.Count - 1)
                    director.AdvanceOne();
            }
        }
    }
}
