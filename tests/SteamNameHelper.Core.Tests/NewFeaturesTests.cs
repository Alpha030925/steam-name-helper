using SteamNameHelper.Core;
using Xunit;

namespace SteamNameHelper.Core.Tests;

public class NewFeaturesTests
{
    [Fact]
    public void PinyinIndex_FullAndInitials()
    {
        string index = PinyinSearch.BuildIndex("黑神话：悟空");
        Assert.Contains("heishenhuawukong", index);
        Assert.Contains("hshwk", index);
        Assert.True(PinyinSearch.MatchesIndex(index, "hsl") is false);
        Assert.True(PinyinSearch.MatchesIndex(index, "hsh"));
        Assert.True(PinyinSearch.MatchesIndex(index, "heishenhua"));
        Assert.False(PinyinSearch.MatchesIndex(index, "黑神话"));
        Assert.True(PinyinSearch.Count > 20000);
    }

    [Fact]
    public void PinyinIndex_KeepsDigitsAndLetters()
    {
        string index = PinyinSearch.BuildIndex("文明6");
        Assert.True(PinyinSearch.MatchesIndex(index, "wenming6"));
        Assert.True(PinyinSearch.MatchesIndex(index, "wm6"));
    }

    [Fact]
    public void TraditionalConversion_ChinesePartOnly()
    {
        Assert.Equal("潛水員戴夫", ChineseConverter.Convert("潜水员戴夫", ChineseScript.Traditional));
        Assert.Equal("潜水员戴夫", ChineseConverter.Convert("潜水员戴夫", ChineseScript.Simplified));
        Assert.Equal(
            "潛水員戴夫 (DAVE THE DIVER)",
            NameResolver.FormatDisplayName(
                "潜水员戴夫", "DAVE THE DIVER", DisplayMode.Bilingual, ChineseScript.Traditional));
        Assert.True(ChineseConverter.Count > 2000);
    }

    [Fact]
    public void BackupRetention_SelectsOldestBeyondKeep()
    {
        var backups = Enumerable.Range(1, 12)
            .Select(i => new BackupInfo(
                $"b{i}", $"/tmp/b{i}", DateTimeOffset.UtcNow.AddMinutes(-i),
                0, 1, "d", Array.Empty<BackupGameDetail>(), false))
            .ToList(); // b1 最新 … b12 最旧（倒序输入）
        Assert.Equal(new[] { "b11", "b12" }, BackupService.SelectBackupsToDelete(backups, 10));
        Assert.Empty(BackupService.SelectBackupsToDelete(backups, 0));
        Assert.Empty(BackupService.SelectBackupsToDelete(backups, 12));
        Assert.Equal(11, BackupService.SelectBackupsToDelete(backups, 1).Count);
    }

    [Fact]
    public void IssueUrl_PrefillsAndEncodes()
    {
        string url = IssueReport.BuildNameCorrectionUrl(1245620, "ELDEN RING", "艾尔登法环");
        Assert.StartsWith("https://github.com/Alpha030925/steam-name-helper/issues/new?", url);
        Assert.Contains("template=name-correction.yml", url);
        Assert.Contains("appid=1245620", url);
        Assert.Contains("game-name=ELDEN%20RING", url);
        Assert.Contains("current-name=%E8%89%BE", url);
    }
}
