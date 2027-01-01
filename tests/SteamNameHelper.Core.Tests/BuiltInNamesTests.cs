using Xunit;

namespace SteamNameHelper.Core.Tests;

/// <summary>
/// 内置词表（Data/names.json，经 <see cref="BuiltInNames"/> 加载）的结构校验。
/// 注：NameResolverTests.cs 中已有 BuiltInNamesTests 类（条数 ≥200、条目有效、TryGet），
/// 本文件在其基础上补充扩充后的条数下限、排序与已知条目抽查，故类名取 BuiltInNamesTableTests 避免重名。
/// </summary>
public class BuiltInNamesTableTests
{
    [Fact]
    public void CountAtLeast22000()
    {
        Assert.True(BuiltInNames.Count >= 22000, $"内置词表仅 {BuiltInNames.Count} 条，应不少于 22000 条");
    }

    [Fact]
    public void EntriesValidUniqueAndSorted()
    {
        IReadOnlyList<BuiltInName> all = BuiltInNames.All;
        Assert.Equal(all.Count, BuiltInNames.Count);
        Assert.Equal(all.Count, all.Select(entry => entry.AppId).Distinct().Count());
        Assert.Equal(all.OrderBy(entry => entry.AppId).Select(entry => entry.AppId),
            all.Select(entry => entry.AppId));
        foreach (BuiltInName entry in all)
        {
            Assert.True(entry.AppId > 0, $"appid 应为正整数：{entry.AppId}");
            Assert.False(string.IsNullOrWhiteSpace(entry.English), $"appid {entry.AppId} 英文名为空");
            Assert.False(string.IsNullOrWhiteSpace(entry.Chinese), $"appid {entry.AppId} 中文名为空");
            Assert.True(NameResolver.ContainsCjk(entry.Chinese),
                $"appid {entry.AppId} 中文名不含 CJK：{entry.Chinese}");
        }
    }

    [Theory]
    // 来源优先级：商店简中名 > 商店繁体名（转简体）> 人工译名补位
    // （反恐精英/半条命商店简/繁均无中文名，靠人工补位）。
    [InlineData(10u, "反恐精英")] // Counter-Strike（人工补位）
    [InlineData(70u, "半条命")] // Half-Life（人工补位）
    [InlineData(292030u, "巫师3：狂猎重制版")] // The Witcher 3（商店官方名）
    [InlineData(3035570u, "刺客信条：幻景")] // Assassin's Creed Mirage（曾误标为「影」）
    [InlineData(3159330u, "刺客信条：影")] // Assassin's Creed Shadows
    [InlineData(595520u, "最终幻想 12：黄道时代")] // FINAL FANTASY XII THE ZODIAC AGE
    [InlineData(977880u, "风来之国")] // Eastward（商店官方名）
    [InlineData(949230u, "都市：天际线2")] // Cities: Skylines II（商店官方名）
    [InlineData(2379780u, "小丑牌")] // Balatro
    [InlineData(1086940u, "博德之门3")] // Baldur's Gate 3（商店官方名）
    [InlineData(4570u, "战锤40000：战争黎明周年纪念版")] // 繁体官方名转简体
    [InlineData(2059810u, "大富翁4")] // Richman 4（繁体官方名）
    [InlineData(4766400u, "童话")] // Fairyland Online（繁体官方名转简体）
    [InlineData(1361510u, "忍者龟：施莱德的复仇")] // 简中名曾被繁体误判过滤，现已救回
    [InlineData(17470u, "绝命异次元 2008年")] // Dead Space（人工译名被繁体官方名覆盖）
    [InlineData(2840u, "超越边界")] // X: Beyond the Frontier（全量扫描补入）
    [InlineData(480u, "太空战争")] // Spacewar（开发测试应用，v1.5.1 补录）
    [InlineData(402180u, "樱花游泳俱乐部")] // Sakura Swim Club（成人向标题照常收录）
    [InlineData(770720u, "猎杀：对决 1896测试服")] // 测试服独立 appid（商店官方名）
    [InlineData(2149010u, "小小梦魇强化版")] // 增强版独立 appid（商店官方名）
    [InlineData(977950u, "冰与火之舞")] // A Dance of Fire and Ice（词表纯中文）
    public void KnownEntries(uint appId, string expectedChinese)
    {
        Assert.True(BuiltInNames.TryGet(appId, out BuiltInName entry), $"词表缺少 appid {appId}");
        Assert.Equal(expectedChinese, entry.Chinese);
    }
}
