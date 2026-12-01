using NpcDialogue.Core.Memory;
using NpcDialogue.Core.Model;

namespace NpcDialogue.Tests;

public class CommitmentExtractorTests
{
    [Fact]
    public async Task Extracts_Player_Secrecy_Promise()
    {
        var extractor = new HeuristicCommitmentExtractor();
        var candidates = await extractor.ExtractAsync(
            "今晚的事我保证不告诉别人是你讲的，你放心。", "好，我信你。", 1, "ma-xiaoman");

        Assert.Contains(candidates, c =>
            c.Owner == CommitmentOwner.Player && c.Content.Contains("不告诉别人"));
    }

    [Fact]
    public async Task Extracts_Npc_Timed_Undertaking()
    {
        var extractor = new HeuristicCommitmentExtractor();
        var candidates = await extractor.ExtractAsync(
            "你明天还在吗？",
            "明天一早您来厨房，我把听见的、看见的一五一十跟您说！", 1, "ma-xiaoman");

        Assert.Contains(candidates, c =>
            c.Owner == CommitmentOwner.Npc && c.Content.Contains("明天一早您来厨房"));
    }

    [Fact]
    public async Task Extracts_Conditional_Agreement()
    {
        var extractor = new HeuristicCommitmentExtractor();
        var candidates = await extractor.ExtractAsync(
            "如果我帮你找到怀表呢？",
            "你要是帮我找到母亲的怀表，我就把那晚看到的人告诉你。", 3, "shen-yuyan");

        Assert.Contains(candidates, c =>
            c.Kind == CommitmentKind.Agreement && c.Content.Contains("你要是") && c.Content.Contains("我就"));
    }

    [Fact]
    public void Ledger_Dedups_By_Normalized_Content()
    {
        var ledger = new CommitmentLedger();
        var c1 = new Commitment("c1", "n1", CommitmentOwner.Player, CommitmentKind.Promise,
            "我保证不告诉别人。", 1, null, CommitmentStatus.Open, [1]);
        var c2 = new Commitment("c2", "n1", CommitmentOwner.Player, CommitmentKind.Promise,
            "我保证不告诉别人", 2, null, CommitmentStatus.Open, [2]);

        ledger.Add(c1);
        Assert.True(ledger.HasSimilar("n1", CommitmentLedger.Normalize(c2.Content)));
        Assert.Single(ledger.ForNpc("n1"));
    }
}
