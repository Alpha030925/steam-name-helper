using Xunit;

namespace SteamNameHelper.Core.Tests;

/// <summary>全中文化清洗：只保留汉字、数字与中文标点（用户 2027-01-01 口径）。</summary>
public class NameCleanerTests
{
    [Theory]
    // 中英混排去英文部分
    [InlineData("潜水员戴夫 DAVE THE DIVER", "潜水员戴夫")]
    [InlineData("Warframe 星际战甲", "星际战甲")]
    [InlineData("机械迷城 (Machinarium)", "机械迷城")]
    [InlineData("To the Moon《去月球》", "去月球")]
    [InlineData("人类一败涂地 / Human Fall Flat", "人类一败涂地")]
    // 书名号/括号等特殊符号去除
    [InlineData("《叛逆神魂》", "叛逆神魂")]
    [InlineData("《绝命异次元》 (2008年)", "绝命异次元 2008年")]
    [InlineData("少女☆射击", "少女 射击")]
    [InlineData("真恋～寄语枫秋～", "真恋 寄语枫秋")]
    // 数字系列号保留、罗马数字转阿拉伯数字、全角数字转半角
    [InlineData("文明6", "文明6")]
    [InlineData("半条命 2", "半条命 2")]
    [InlineData("冒险奇谭II高画质重制版", "冒险奇谭2高画质重制版")]
    [InlineData("四海兄弟 III：最终版", "四海兄弟 3：最终版")]
    [InlineData("女神异闻录６", "女神异闻录6")]
    // 中文标点保留，半角冒号统一为全角
    [InlineData("反恐精英:零点行动", "反恐精英：零点行动")]
    [InlineData("救命！怎么又塌了!", "救命！怎么又塌了")]
    // 日文假名去除
    [InlineData("东方谜縁塔 ~ Forsaken Labyrinth.", "东方谜縁塔")]
    // v1.4.1 洗残审计回归：千分位、维度、汉字间残留空格、重复数字头、日文汉字变体
    [InlineData("战锤40,000：战区", "战锤40000：战区")]
    [InlineData("3D找茬", "三维找茬")]
    [InlineData("真・三国无双７ with 猛将传", "真三国无双7 猛将传")]
    [InlineData("SiNKR 2 / 冰钩 2", "冰钩 2")]
    [InlineData("竜とアリス", "龙")]
    [InlineData("刀塔 2", "刀塔 2")]
    // 纯英文清洗后无汉字
    [InlineData("DAVE THE DIVER", "")]
    public void CleanChineseCases(string input, string expected)
    {
        Assert.Equal(expected, NameCleaner.CleanChinese(input));
    }

    [Fact]
    public void BuiltInTableIsFullyChinese()
    {
        // 内置词表加载后每条都应全中文：无英文字母、无书名号括号等特殊符号。
        foreach (BuiltInName entry in BuiltInNames.All)
        {
            Assert.True(NameCleaner.HasCjk(entry.Chinese), $"{entry.AppId} {entry.Chinese}");
            Assert.DoesNotContain(entry.Chinese, ch =>
                ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z'
                or '《' or '》' or '(' or ')' or '（' or '）' or '~' or '～' or '☆' or '★');
            Assert.Equal(entry.Chinese, NameCleaner.CleanChinese(entry.Chinese));
        }
    }
}
