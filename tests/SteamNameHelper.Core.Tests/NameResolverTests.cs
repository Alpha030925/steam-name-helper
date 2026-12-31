using Xunit;

namespace SteamNameHelper.Core.Tests;

public class NameResolverTests
{
    [Fact]
    public void PriorityCustomOverBuiltInOverStore()
    {
        var resolver = new NameResolver(
            new Dictionary<uint, string> { [730] = "我的反恐", [570] = "" },
            new Dictionary<uint, string> { [730] = "商店反恐", [570] = "商店刀塔", [4000000001] = "商店游戏" });

        Assert.Equal(("我的反恐", NameSource.Custom), resolver.ResolveChinese(730));
        // 自定义为空视为无，落到内置（570 内置「刀塔 2」），不落商店。
        Assert.Equal(("刀塔 2", NameSource.BuiltIn), resolver.ResolveChinese(570));
        // 4000000001 不可能在内置词表中，只能来自商店缓存。
        Assert.Equal(("商店游戏", NameSource.Store), resolver.ResolveChinese(4000000001));
        Assert.Equal((null, NameSource.None), resolver.ResolveChinese(999999));
    }

    [Fact]
    public void BuiltInOnly()
    {
        var resolver = new NameResolver(
            new Dictionary<uint, string>(), new Dictionary<uint, string>());
        (string? chinese, NameSource source) = resolver.ResolveChinese(730);
        Assert.Equal("反恐精英 2", chinese);
        Assert.Equal(NameSource.BuiltIn, source);
    }

    [Theory]
    [InlineData("反恐精英 2", "Counter-Strike 2", DisplayMode.ChineseOnly, "反恐精英 2")]
    [InlineData("反恐精英 2", "Counter-Strike 2", DisplayMode.Bilingual, "反恐精英 2 (Counter-Strike 2)")]
    [InlineData("反恐精英 2", null, DisplayMode.Bilingual, "反恐精英 2")]
    [InlineData("反恐精英 2", "", DisplayMode.Bilingual, "反恐精英 2")]
    [InlineData("Dota 2", "Dota 2", DisplayMode.Bilingual, "Dota 2")]
    [InlineData("刀塔 2 (Dota 2)", "Dota 2", DisplayMode.Bilingual, "刀塔 2 (Dota 2)")]
    public void FormatDisplayName(string chinese, string? english, DisplayMode mode, string expected)
    {
        Assert.Equal(expected, NameResolver.FormatDisplayName(chinese, english, mode));
    }

    [Theory]
    [InlineData("反恐精英", true)]
    [InlineData("Counter-Strike 2", false)]
    [InlineData("CS2 反恐", true)]
    [InlineData("", false)]
    [InlineData("\u3400", true)] // U+3400 下界
    [InlineData("\u4DBF", true)] // U+4DBF 上界
    [InlineData("\u4E00", true)] // U+4E00
    [InlineData("\u9FFF", true)] // U+9FFF
    [InlineData("\uF900", true)] // U+F900
    [InlineData("\uFAFF", true)] // U+FAFF
    [InlineData("\u3042", false)] // 平假名不在覆盖范围
    [InlineData("\uD55C", false)] // 谚文不在覆盖范围
    public void ContainsCjk(string text, bool expected)
    {
        Assert.Equal(expected, NameResolver.ContainsCjk(text));
    }
}

public class BuiltInNamesTests
{
    // 注意：词表由另一代理并行编写；若 names.json 仍是 3 条种子，Count>=200 一条失败属预期。
    [Fact]
    public void CountAtLeast200()
    {
        Assert.True(BuiltInNames.Count >= 200, $"内置词表仅 {BuiltInNames.Count} 条");
    }

    [Fact]
    public void EntriesValidAndUnique()
    {
        IReadOnlyList<BuiltInName> all = BuiltInNames.All;
        Assert.Equal(all.Count, BuiltInNames.Count);
        Assert.Equal(all.Count, all.Select(e => e.AppId).Distinct().Count());
        foreach (BuiltInName entry in all)
        {
            Assert.True(entry.AppId > 0);
            Assert.False(string.IsNullOrWhiteSpace(entry.English));
            Assert.False(string.IsNullOrWhiteSpace(entry.Chinese));
            Assert.True(NameResolver.ContainsCjk(entry.Chinese), $"appid {entry.AppId} 中文名不含 CJK：{entry.Chinese}");
        }
    }

    [Fact]
    public void TryGet()
    {
        Assert.True(BuiltInNames.TryGet(730, out BuiltInName cs2));
        Assert.Equal("Counter-Strike 2", cs2.English);
        Assert.False(BuiltInNames.TryGet(999999999, out _));
    }
}
