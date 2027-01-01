using Xunit;

namespace SteamNameHelper.Core.Tests;

public class ApplyServiceTests
{
    private static string ManifestText(uint appId, string name) => $$"""
        "AppState"
        {
            "appid" "{{appId}}"
            "name" "{{name}}"
            "installdir" "game{{appId}}"
        }
        """;

    /// <summary>造假 Steam 树：manifest + appinfo v41，返回 (steamRoot, manifestPath, appInfoPath)。</summary>
    private static (string Root, string Manifest, string AppInfo) CreateFakeSteam(TempDir temp)
    {
        string manifest = temp.WriteFile(
            "steam/steamapps/appmanifest_730.acf", ManifestText(730, "Counter-Strike 2"));
        string appInfo = temp.WriteBytes(
            "steam/appcache/appinfo.vdf",
            AppInfoTestData.BuildSingleFile(
                41,
                (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")),
                (570, AppInfoTestData.MakeRoot("Dota 2", "game"))));
        return (temp.Combine("steam"), manifest, appInfo);
    }

    [Fact]
    public void ApplyChangesManifestAndAppInfoWithBackup()
    {
        using var temp = new TempDir();
        (string _, string manifest, string appInfo) = CreateFakeSteam(temp);
        var backups = new BackupService(temp.Combine("data"));
        var apply = new ApplyService(backups);

        ApplyResult result = apply.Apply(
            new[]
            {
                new PlannedChange(730, "Counter-Strike 2", "反恐精英 2", NameSource.BuiltIn,
                    new[] { manifest, appInfo }),
                new PlannedChange(570, "Dota 2", "刀塔 2", NameSource.BuiltIn,
                    new[] { appInfo }),
            },
            "汉化 2 个游戏");

        Assert.Equal(2, result.ChangedGames);
        Assert.Empty(result.Errors);
        Assert.NotNull(result.BackupId);
        Assert.Equal("反恐精英 2", TextVdf.GetAppManifestName(File.ReadAllText(manifest)));
        IReadOnlyList<AppInfoEntry> entries = AppInfoFile.ReadEntries(appInfo);
        Assert.Equal("反恐精英 2", entries[0].Name);
        Assert.Equal("刀塔 2", entries[1].Name);

        IReadOnlyList<BackupInfo> listed = backups.ListBackups();
        Assert.Single(listed);
        Assert.Equal(result.BackupId, listed[0].Id);
        Assert.Equal(2, listed[0].FileCount); // manifest + appinfo 各一份，去重
        // 备份 manifest 记录每款游戏明细（原名 -> 汉化名）。
        Assert.True(listed[0].HasGameDetails);
        Assert.Equal(
            new[]
            {
                new BackupGameDetail(730, "Counter-Strike 2", "反恐精英 2"),
                new BackupGameDetail(570, "Dota 2", "刀塔 2"),
            },
            listed[0].Games);
    }

    [Fact]
    public void ApplyFailureRollsBackEverything()
    {
        using var temp = new TempDir();
        (string _, string manifest, string appInfo) = CreateFakeSteam(temp);
        byte[] manifestBefore = File.ReadAllBytes(manifest);
        byte[] appInfoBefore = File.ReadAllBytes(appInfo);
        var backups = new BackupService(temp.Combine("data"));
        var apply = new ApplyService(backups);

        // manifest 先写成功，appinfo 因目标 appid 不存在失败 → 全部回滚。
        ApplyResult result = apply.Apply(
            new[]
            {
                new PlannedChange(730, "Counter-Strike 2", "反恐精英 2", NameSource.BuiltIn,
                    new[] { manifest }),
                new PlannedChange(999999, "Ghost", "幽灵", NameSource.Custom,
                    new[] { appInfo }),
            },
            "注定失败");

        Assert.Equal(0, result.ChangedGames);
        Assert.NotEmpty(result.Errors);
        Assert.NotNull(result.BackupId);
        Assert.Equal(manifestBefore, File.ReadAllBytes(manifest));
        Assert.Equal(appInfoBefore, File.ReadAllBytes(appInfo));
    }

    [Fact]
    public void ApplyEmptyChanges()
    {
        using var temp = new TempDir();
        var apply = new ApplyService(new BackupService(temp.Path));
        ApplyResult result = apply.Apply(Array.Empty<PlannedChange>(), "空");
        Assert.Equal(0, result.ChangedGames);
        Assert.Null(result.BackupId);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ApplyDuplicateChangeThrows()
    {
        using var temp = new TempDir();
        (string _, string _, string appInfo) = CreateFakeSteam(temp);
        var apply = new ApplyService(new BackupService(temp.Combine("data")));
        Assert.Throws<SteamDataException>(() => apply.Apply(
            new[]
            {
                new PlannedChange(730, "Counter-Strike 2", "反恐精英 2", NameSource.BuiltIn, new[] { appInfo }),
                new PlannedChange(730, "Counter-Strike 2", "另一个名字", NameSource.Custom, new[] { appInfo }),
            },
            "重复"));
    }

    [Fact]
    public void ApplyUnsupportedExtensionThrows()
    {
        using var temp = new TempDir();
        string file = temp.WriteFile("game.txt", "x");
        var apply = new ApplyService(new BackupService(temp.Combine("data")));
        Assert.Throws<SteamDataException>(() => apply.Apply(
            new[] { new PlannedChange(730, "a", "反恐", NameSource.Custom, new[] { file }) }, "x"));
    }
}

public class LibraryScannerTests
{
    private static string ManifestText(uint appId, string name) => $$"""
        "AppState"
        {
            "appid" "{{appId}}"
            "name" "{{name}}"
        }
        """;

    [Fact]
    public void ScanMergesInstalledAndAppInfo()
    {
        using var temp = new TempDir();
        string secondLibrary = temp.Combine("lib2");
        Directory.CreateDirectory(Path.Combine(secondLibrary, "steamapps"));

        temp.WriteFile("steam/steamapps/libraryfolders.vdf", $$"""
            "libraryfolders"
            {
                "0" { "path" "{{VdfText.Escape(temp.Combine("steam"))}}" }
                "1" { "path" "{{VdfText.Escape(secondLibrary)}}" }
            }
            """);
        temp.WriteFile("steam/steamapps/appmanifest_730.acf", ManifestText(730, "Counter-Strike 2"));
        temp.WriteFile("steam/steamapps/appmanifest_999001.acf", ManifestText(999001, "中文游戏"));
        temp.WriteFile("steam/steamapps/appmanifest_999002.acf", ManifestText(999002, "Obscure Indie Game"));
        temp.WriteFile("steam/steamapps/appmanifest_bad.acf", "\"AppState\" { \"appid\" ");
        File.WriteAllText(
            Path.Combine(secondLibrary, "steamapps", "appmanifest_570.acf"),
            ManifestText(570, "Dota 2"));

        string appInfoPath = temp.WriteBytes(
            "steam/appcache/appinfo.vdf",
            AppInfoTestData.BuildSingleFile(
                41,
                (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")),
                (440, AppInfoTestData.MakeRoot("Team Fortress 2", "game")),
                (1234, AppInfoTestData.MakeRoot("Some DLC", "dlc")),
                (5678, AppInfoTestData.MakeRoot("Some Tool", "tool"))));

        ScanResult result = new LibraryScanner().Scan(temp.Combine("steam"));

        Assert.Equal(41, result.AppInfoVersion);
        Assert.Equal(2, result.LibraryPaths.Count);
        Assert.Contains(result.Warnings, w => w.Contains("appmanifest_bad.acf"));

        var byId = result.Games.ToDictionary(g => g.AppId);
        Assert.Equal(5, byId.Count); // 730, 570, 999001, 999002, 440（dlc/tool 被过滤）

        GameEntry cs2 = byId[730];
        Assert.True(cs2.Installed);
        Assert.True(cs2.InAppInfo);
        Assert.Equal(appInfoPath, cs2.AppInfoPath);
        Assert.Equal("game", cs2.AppType);
        Assert.Equal("Counter-Strike 2", cs2.EnglishName); // 内置词表
        Assert.NotNull(cs2.ManifestPath);

        GameEntry dota = byId[570];
        Assert.True(dota.Installed);
        Assert.False(dota.InAppInfo);
        Assert.Equal(secondLibrary, dota.LibraryPath);

        GameEntry tf2 = byId[440];
        Assert.False(tf2.Installed);
        Assert.True(tf2.InAppInfo);
        Assert.Equal("Team Fortress 2", tf2.CurrentName);
        Assert.Null(tf2.ManifestPath);

        Assert.Null(byId[999001].EnglishName); // 当前名含 CJK 且不在词表
        Assert.Equal("Obscure Indie Game", byId[999002].EnglishName);

        // AppId 升序
        Assert.Equal(result.Games.Select(g => g.AppId).OrderBy(id => id), result.Games.Select(g => g.AppId));
    }

    [Fact]
    public void ScanFiltersInstalledNonGamesKeepsUnknownTypeAndDedupes()
    {
        using var temp = new TempDir();
        string secondLibrary = temp.Combine("lib2");
        Directory.CreateDirectory(Path.Combine(secondLibrary, "steamapps"));
        temp.WriteFile("steam/steamapps/libraryfolders.vdf", $$"""
            "libraryfolders"
            {
                "0" { "path" "{{VdfText.Escape(temp.Combine("steam"))}}" }
                "1" { "path" "{{VdfText.Escape(secondLibrary)}}" }
            }
            """);

        // 已安装：真游戏 730、DLC 1234、工具 5678、Demo 999、原声带 888、类型未知 777（不在 appinfo）。
        temp.WriteFile("steam/steamapps/appmanifest_730.acf", ManifestText(730, "Counter-Strike 2"));
        temp.WriteFile("steam/steamapps/appmanifest_1234.acf", ManifestText(1234, "Some DLC"));
        temp.WriteFile("steam/steamapps/appmanifest_5678.acf", ManifestText(5678, "Steamworks Common Redistributables"));
        temp.WriteFile("steam/steamapps/appmanifest_999.acf", ManifestText(999, "Some Game Demo"));
        temp.WriteFile("steam/steamapps/appmanifest_888.acf", ManifestText(888, "Some Soundtrack"));
        temp.WriteFile("steam/steamapps/appmanifest_777.acf", ManifestText(777, "Obscure Installed Game"));
        // 第二个库重复出现 730，应去重保留首个。
        File.WriteAllText(
            Path.Combine(secondLibrary, "steamapps", "appmanifest_730.acf"),
            ManifestText(730, "Counter-Strike 2 Copy"));

        temp.WriteBytes(
            "steam/appcache/appinfo.vdf",
            AppInfoTestData.BuildSingleFile(
                41,
                (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")),
                (1234, AppInfoTestData.MakeRoot("Some DLC", "dlc")),
                (5678, AppInfoTestData.MakeRoot("Steamworks Common Redistributables", "tool")),
                (999, AppInfoTestData.MakeRoot("Some Game Demo", "demo")),
                (888, AppInfoTestData.MakeRoot("Some Soundtrack", "music")),
                (440, AppInfoTestData.MakeRoot("Team Fortress 2", "game")),
                (1235, AppInfoTestData.MakeRoot("Uninstalled DLC", "dlc"))));

        ScanResult result = new LibraryScanner().Scan(temp.Combine("steam"));

        // 只保留真游戏（730 已安装、440 未安装）与类型未知已安装条目（777，避免误删）。
        Assert.Equal(new uint[] { 440, 730, 777 }, result.Games.Select(g => g.AppId).ToArray());
        Assert.Equal("Counter-Strike 2", result.Games.Single(g => g.AppId == 730).CurrentName);
        Assert.Contains(result.Warnings, w => w.Contains("重复"));

        // 按类型统计被过滤的非游戏，便于用户核对总数差异。
        Assert.Equal(3, result.Statistics.GameCount);
        Assert.Equal(4, result.Statistics.FilteredNonGameCount);
        Assert.Equal(1, result.Statistics.FilteredByType["dlc"]);
        Assert.Equal(1, result.Statistics.FilteredByType["tool"]);
        Assert.Equal(1, result.Statistics.FilteredByType["demo"]);
        Assert.Equal(1, result.Statistics.FilteredByType["music"]);
        Assert.Equal("DLC 1、工具 1、Demo 1、其他 1", result.Statistics.DescribeFiltered());

        // 总数构成诊断：已安装 730+777、未安装 440、类型未知 777、appinfo 共 7 条，
        // 未安装 DLC 1235 计入跳过分类。
        Assert.Equal(2, result.Statistics.InstalledCount);
        Assert.Equal(1, result.Statistics.UninstalledCount);
        Assert.Equal(1, result.Statistics.UnknownTypeCount);
        Assert.Equal(7, result.Statistics.AppInfoEntryCount);
        Assert.Equal(1, result.Statistics.SkippedUninstalledByType!["dlc"]);
        Assert.Contains("已安装 2、未安装 1", result.Statistics.DescribeComposition());
    }

    [Fact]
    public void ScanFiltersEntriesWithParentApp()
    {
        using var temp = new TempDir();
        // 已安装条目 type 误标 game 但带 common/parent（附加内容），不应计入游戏总数。
        temp.WriteFile("steam/steamapps/appmanifest_730.acf", ManifestText(730, "Counter-Strike 2"));
        temp.WriteFile("steam/steamapps/appmanifest_2001.acf", ManifestText(2001, "Some Addon"));
        BinKv RootWithParent(string name, string parent) => BinKv.Map(
            "appinfo",
            BinKv.Map("common",
                BinKv.Str("name", name),
                BinKv.Str("type", "game"),
                BinKv.Str("parent", parent)));
        temp.WriteBytes(
            "steam/appcache/appinfo.vdf",
            AppInfoTestData.BuildSingleFile(
                41,
                (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")),
                (2001, RootWithParent("Some Addon", "730")),
                (2002, RootWithParent("Uninstalled Addon", "730")),
                (440, AppInfoTestData.MakeRoot("Team Fortress 2", "game"))));

        ScanResult result = new LibraryScanner().Scan(temp.Combine("steam"));

        Assert.Equal(new uint[] { 440, 730 }, result.Games.Select(g => g.AppId).ToArray());
        Assert.Equal(1, result.Statistics.FilteredByType["有父应用"]);
        Assert.Equal(1, result.Statistics.SkippedUninstalledByType!["有父应用"]);
    }

    [Fact]
    public void ScanV42Shards()
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(temp.Combine("steam", "steamapps"));
        temp.WriteBytes(
            "steam/appcache/appinfo/appinfo_00.vdf",
            AppInfoTestData.BuildV42Shard((440, AppInfoTestData.MakeRoot("Team Fortress 2", "game"))));
        temp.WriteBytes(
            "steam/appcache/appinfo/appinfo_01.vdf",
            AppInfoTestData.BuildV42Shard((620, AppInfoTestData.MakeRoot("Portal 2", "game"))));

        ScanResult result = new LibraryScanner().Scan(temp.Combine("steam"));
        Assert.Equal(42, result.AppInfoVersion);
        Assert.Equal(2, result.Games.Count);
        Assert.All(result.Games, g => Assert.False(g.Installed));
        Assert.EndsWith("appinfo_01.vdf", result.Games.Single(g => g.AppId == 620).AppInfoPath);
    }

    [Fact]
    public void ScanCorruptAppInfoWarnsButKeepsInstalled()
    {
        using var temp = new TempDir();
        temp.WriteFile("steam/steamapps/appmanifest_730.acf", ManifestText(730, "Counter-Strike 2"));
        byte[] full = AppInfoTestData.BuildSingleFile(
            41, (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")));
        temp.WriteBytes("steam/appcache/appinfo.vdf", full[..(full.Length / 2)]);

        ScanResult result = new LibraryScanner().Scan(temp.Combine("steam"));
        Assert.Single(result.Games);
        Assert.True(result.Games[0].Installed);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void ScanMissingRootThrows()
    {
        using var temp = new TempDir();
        Assert.Throws<SteamDataException>(() => new LibraryScanner().Scan(temp.Combine("missing")));
    }
}

public class ExporterTests
{
    [Fact]
    public void CsvEscaping()
    {
        var rows = new[]
        {
            new ExportRow(730, "Counter-Strike 2", "反恐精英 2", "BuiltIn", true),
            new ExportRow(1, "Game, With Comma", "带\"引号\"", "Custom", false),
            new ExportRow(2, "Line1\nLine2", null, "None", false),
        };
        string csv = Exporter.ToCsv(rows);
        string[] lines = csv.Split("\r\n");
        Assert.Equal("AppId,CurrentName,ChineseName,Source,Installed", lines[0]);
        Assert.Equal("730,Counter-Strike 2,反恐精英 2,BuiltIn,True", lines[1]);
        Assert.Equal("1,\"Game, With Comma\",\"带\"\"引号\"\"\",Custom,False", lines[2]);
        Assert.Contains("\"Line1\nLine2\",,None,False", csv);
        Assert.EndsWith("\r\n", csv);
    }

    [Fact]
    public void JsonExport()
    {
        var rows = new[] { new ExportRow(730, "Counter-Strike 2", "反恐精英 2", "BuiltIn", true) };
        string json = Exporter.ToJson(rows);
        Assert.Contains("反恐精英 2", json); // 中文不转义
        Assert.Contains("\"appId\": 730", json);
        Assert.Contains("\"installed\": true", json);
    }

}
