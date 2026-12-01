using System.Text.RegularExpressions;

namespace NpcDialogue.Core.Text;

/// <summary>
/// 粗粒度 token 估算：中文按字符计、拉丁字母数字串按词计。
/// 仅用于压缩阈值与演示展示；接真实模型时可替换为对应 tokenizer。
/// </summary>
public static partial class TokenEstimator
{
    [GeneratedRegex(@"[A-Za-z0-9]+")]
    private static partial Regex LatinWord();

    public static int Estimate(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int cjk = 0;
        foreach (var ch in text)
        {
            if (IsCjk(ch)) cjk++;
        }
        int latin = LatinWord().Matches(text).Count;
        return cjk + latin;
    }

    public static bool IsCjk(char ch) =>
        ch is >= '一' and <= '鿿' or
              >= '㐀' and <= '䶿' or
              >= '　' and <= '〿' or
              >= '＀' and <= '￯';
}
