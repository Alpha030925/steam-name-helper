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
    public void CountAtLeast600()
    {
        Assert.True(BuiltInNames.Count >= 600, $"内置词表仅 {BuiltInNames.Count} 条，应不少于 600 条");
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
    // 扩充时经 Steam 商店接口核对修正过的条目，防止 appid 再次错位。
    [InlineData(3035570u, "刺客信条：幻景")] // Assassin's Creed Mirage（曾误标为「影」）
    [InlineData(3159330u, "刺客信条：影")] // Assassin's Creed Shadows
    [InlineData(595520u, "最终幻想 12：黄道时代")] // FINAL FANTASY XII THE ZODIAC AGE
    [InlineData(977880u, "风来之国")] // Eastward
    [InlineData(949230u, "城市：天际线 2")] // Cities: Skylines II
    [InlineData(2379780u, "小丑牌")] // Balatro
    [InlineData(1086940u, "博德之门 3")] // Baldur's Gate 3
    public void KnownEntries(uint appId, string expectedChinese)
    {
        Assert.True(BuiltInNames.TryGet(appId, out BuiltInName entry), $"词表缺少 appid {appId}");
        Assert.Equal(expectedChinese, entry.Chinese);
    }
}
