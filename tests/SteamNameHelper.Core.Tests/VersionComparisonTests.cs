using Xunit;

namespace SteamNameHelper.Core.Tests;

/// <summary>应用内检查更新的版本比较：语义化版本解析与预发布处理。</summary>
public class VersionComparisonTests
{
    [Theory]
    [InlineData("v1.5.2", "1.5.1", true)]
    [InlineData("1.6.0", "1.5.9", true)]
    [InlineData("v2.0.0", "1.9.9", true)]
    [InlineData("1.5.1", "1.5.1", false)]
    [InlineData("v1.5.1", "v1.5.1", false)]
    [InlineData("1.5.0", "1.5.1", false)]
    [InlineData("1.5", "1.5.0", false)]
    [InlineData("1.5.1", "1.5", true)]
    // 预发布低于同号正式版，高于更低正式版
    [InlineData("1.6.0", "1.6.0-beta.1", true)]
    [InlineData("1.6.0-beta.1", "1.6.0", false)]
    [InlineData("1.6.0-beta.1", "1.5.1", true)]
    [InlineData("1.6.0-beta.2", "1.6.0-beta.1", true)]
    [InlineData("1.6.0-beta.10", "1.6.0-beta.2", true)]
    [InlineData("1.6.0-alpha.1", "1.6.0-alpha", true)]
    [InlineData("1.6.0-rc.1", "1.6.0-beta.9", true)]
    // 构建元数据忽略
    [InlineData("1.5.2+build.7", "1.5.2", false)]
    [InlineData("1.5.3+build.7", "1.5.2", true)]
    // 无法解析时不误报新版
    [InlineData("", "1.5.1", false)]
    [InlineData(null, "1.5.1", false)]
    [InlineData("latest", "1.5.1", false)]
    [InlineData("v1.5.2", "未知", false)]
    [InlineData("1.5.2.1", "1.5.1", false)]
    [InlineData("1.-1.0", "1.5.1", false)]
    public void IsNewerCases(string? latest, string? current, bool expected)
    {
        Assert.Equal(expected, VersionComparison.IsNewer(latest, current));
    }

    [Theory]
    [InlineData("v1.5.2", "1.5.2")]
    [InlineData("1.5", "1.5.0")]
    [InlineData(" 2.0.0-beta.1 ", "2.0.0-beta.1")]
    public void TryParseNormalizes(string input, string expected)
    {
        Assert.True(VersionComparison.TryParse(input, out var version));
        Assert.Equal(expected, version.ToString());
    }

    [Fact]
    public void TryParseRejectsEmptyPrerelease()
    {
        Assert.False(VersionComparison.TryParse("1.6.0-", out _));
        Assert.False(VersionComparison.TryParse("1.6.0-beta..1", out _));
    }
}
