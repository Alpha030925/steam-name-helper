using Xunit;

namespace SteamNameHelper.Core.Tests;

public class JsonStoreTests
{
    [Fact]
    public void SettingsRoundTrip()
    {
        using var temp = new TempDir();
        var store = new JsonStore(temp.Combine("data"));
        AppSettings defaults = store.LoadSettings();
        Assert.Null(defaults.SteamPath);
        Assert.Equal(DisplayMode.ChineseOnly, defaults.DisplayMode);
        Assert.True(defaults.AutoScanOnStart);
        Assert.Equal(AppTheme.Dark, defaults.Theme); // 默认暗色

        store.SaveSettings(new AppSettings
        {
            SteamPath = @"D:\Steam",
            DisplayMode = DisplayMode.Bilingual,
            AutoScanOnStart = false,
            Theme = AppTheme.Light,
        });

        string json = File.ReadAllText(Path.Combine(store.BaseDirectory, "settings.json"));
        Assert.Contains("\"Bilingual\"", json); // 枚举字符串形态

        AppSettings loaded = store.LoadSettings();
        Assert.Equal(@"D:\Steam", loaded.SteamPath);
        Assert.Equal(DisplayMode.Bilingual, loaded.DisplayMode);
        Assert.False(loaded.AutoScanOnStart);
        Assert.Equal(AppTheme.Light, loaded.Theme);
    }

    [Fact]
    public void LegacySettingsWithDemoModeFieldLoadsAndIgnoresIt()
    {
        using var temp = new TempDir();
        var store = new JsonStore(temp.Combine("data"));
        // 旧版本 settings.json 残留 demoMode 字段：应兼容忽略、不报错、不隔离文件。
        File.WriteAllText(
            Path.Combine(store.BaseDirectory, "settings.json"),
            """{"steamPath":"D:\\Steam","displayMode":"Bilingual","autoScanOnStart":false,"demoMode":true}""");
        AppSettings loaded = store.LoadSettings();
        Assert.Equal(@"D:\Steam", loaded.SteamPath);
        Assert.Equal(DisplayMode.Bilingual, loaded.DisplayMode);
        Assert.False(loaded.AutoScanOnStart);
        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.True(File.Exists(Path.Combine(store.BaseDirectory, "settings.json")));
    }

    [Fact]
    public void NamesAndStateRoundTrip()
    {
        using var temp = new TempDir();
        var store = new JsonStore(temp.Path);

        store.SaveCustomNames(new Dictionary<uint, string> { [730] = "反恐精英 2", [570] = "刀塔 2" });
        Assert.Equal("反恐精英 2", store.LoadCustomNames()[730]);
        string customJson = File.ReadAllText(Path.Combine(store.BaseDirectory, "custom-names.json"));
        Assert.Contains("反恐精英 2", customJson); // 中文不转义
        Assert.True(customJson.IndexOf("570", StringComparison.Ordinal)
            < customJson.IndexOf("730", StringComparison.Ordinal)); // 按 appid 排序

        store.SaveStoreCache(new Dictionary<uint, string> { [440] = "军团要塞 2" });
        Assert.Equal("军团要塞 2", store.LoadStoreCache()[440]);

        var appliedAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        store.SaveAppliedState(new Dictionary<uint, AppliedRecord>
        {
            [730] = new AppliedRecord(730, "Counter-Strike 2", "反恐精英 2", DisplayMode.Bilingual, appliedAt),
        });
        AppliedRecord loaded = store.LoadAppliedState()[730];
        Assert.Equal("反恐精英 2", loaded.AppliedName);
        Assert.Equal(DisplayMode.Bilingual, loaded.Mode);
        Assert.Equal(appliedAt, loaded.AppliedAtUtc);
    }

    [Fact]
    public void StoreCacheLegacyFormatMigratesAndNegativeEntriesRoundTrip()
    {
        using var temp = new TempDir();
        var store = new JsonStore(temp.Path);
        // 旧格式：纯 {appid: 名称}，只有正结果、无时间戳。
        File.WriteAllText(
            Path.Combine(store.BaseDirectory, "store-cache.json"),
            """{"730":"反恐精英 2"}""");

        Dictionary<uint, StoreCacheEntry> migrated = store.LoadStoreCacheEntries();
        Assert.Equal("反恐精英 2", migrated[730].ChineseName);

        var queriedAt = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        migrated[570] = new StoreCacheEntry(null, queriedAt); // 负缓存：商店无中文名
        store.SaveStoreCacheEntries(migrated);

        string json = File.ReadAllText(Path.Combine(store.BaseDirectory, "store-cache.json"));
        Assert.Contains("\"version\": 2", json);
        Assert.Contains("反恐精英 2", json);

        Dictionary<uint, StoreCacheEntry> loaded = store.LoadStoreCacheEntries();
        Assert.Equal("反恐精英 2", loaded[730].ChineseName); // 旧正缓存不失效
        Assert.Null(loaded[570].ChineseName);
        Assert.Equal(queriedAt, loaded[570].QueriedAtUtc);

        // 旧 API 仍可用且只返回正结果。
        Assert.Equal("反恐精英 2", store.LoadStoreCache()[730]);
        Assert.False(store.LoadStoreCache().ContainsKey(570));
    }

    [Fact]
    public void CorruptFileQuarantinedAndDefaultsReturned()
    {
        using var temp = new TempDir();
        var store = new JsonStore(temp.Path);
        File.WriteAllText(Path.Combine(store.BaseDirectory, "settings.json"), "{ 不是 JSON");
        File.WriteAllText(Path.Combine(store.BaseDirectory, "custom-names.json"), "[1,2,3]");

        AppSettings settings = store.LoadSettings();
        Assert.Equal(DisplayMode.ChineseOnly, settings.DisplayMode);
        Assert.Empty(store.LoadCustomNames());

        string[] badFiles = Directory.GetFiles(store.BaseDirectory, "*.bad-*");
        Assert.Equal(2, badFiles.Length);
        Assert.False(File.Exists(Path.Combine(store.BaseDirectory, "settings.json")));
    }

    [Theory]
    [InlineData("""{"abc":"名字"}""")] // appid 非数字
    [InlineData("""{"0":"名字"}""")] // appid 为 0
    [InlineData("""{"-1":"名字"}""")] // appid 为负
    [InlineData("""{"730":""}""")] // 空名
    [InlineData("""{"730":"   "}""")] // 纯空白
    [InlineData("""{"730":123}""")] // 值非字符串
    [InlineData("""{"730":"a","0730":"b"}""")] // appid 重复
    [InlineData("""["730"]""")] // 根非对象
    [InlineData("""{不是JSON""")]
    public void ParseCustomNamesJsonInvalid(string json)
    {
        Assert.Throws<SteamDataException>(() => JsonStore.ParseCustomNamesJson(json));
    }

    [Fact]
    public void ParseCustomNamesJsonTooLongAndControlChar()
    {
        string tooLong = "{\"730\":\"" + new string('名', JsonStore.MaxCustomNameLength + 1) + "\"}";
        SteamDataException ex = Assert.Throws<SteamDataException>(() => JsonStore.ParseCustomNamesJson(tooLong));
        Assert.Contains("730", ex.Message);

        Assert.Throws<SteamDataException>(() =>
            JsonStore.ParseCustomNamesJson("{\"730\":\"坏\\u0001名字\"}"));
    }

    [Fact]
    public void ParseAndSerializeCustomNames()
    {
        Dictionary<uint, string> parsed = JsonStore.ParseCustomNamesJson(
            """{"730":" 反恐精英 2 ","570":"刀塔 2"}""");
        Assert.Equal("反恐精英 2", parsed[730]); // Trim

        string json = JsonStore.SerializeCustomNames(
            new Dictionary<uint, string> { [730] = "反恐精英 2", [570] = "刀塔 2" });
        Assert.Contains("反恐精英 2", json);
        Assert.Contains("\n", json); // 缩进多行
        Assert.Equal(parsed, JsonStore.ParseCustomNamesJson(json));

        Assert.Throws<SteamDataException>(() =>
            JsonStore.SerializeCustomNames(new Dictionary<uint, string> { [730] = "" }));
    }
}
