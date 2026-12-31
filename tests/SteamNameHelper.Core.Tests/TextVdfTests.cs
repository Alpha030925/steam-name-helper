using Xunit;

namespace SteamNameHelper.Core.Tests;

public class TextVdfTests
{
    private const string Manifest = """
        "AppState"
        {
            "appid"     "730"
            "Universe"  "1"
            "name"      "Counter-Strike 2"
            "StateFlags" "4"
            "installdir" "Counter-Strike Global Offensive"
        }
        """;

    [Fact]
    public void ParseAppManifest()
    {
        TextVdf.KvNode root = TextVdf.Parse(Manifest);
        Assert.Equal(string.Empty, root.Key);
        TextVdf.KvNode? appState = root.Find("appstate"); // 大小写不敏感
        Assert.NotNull(appState);
        Assert.Equal("730", appState.GetString("APPID"));
        Assert.Equal("Counter-Strike 2", TextVdf.GetAppManifestName(Manifest));
        Assert.Equal(730u, TextVdf.GetAppManifestAppId(Manifest));
    }

    [Fact]
    public void ParseCommentsEscapesAndUnquoted()
    {
        const string text = """
            // 顶部注释
            "root"
            {
                "path" "D:\\SteamLibrary" // 行尾注释
                "quote" "say \"hi\""
                unquoted value123
                "nested" { "a" "1" }
            }
            """;
        TextVdf.KvNode root = TextVdf.Parse(text).Find("root")!;
        Assert.Equal(@"D:\SteamLibrary", root.GetString("path"));
        Assert.Equal("say \"hi\"", root.GetString("quote"));
        Assert.Equal("value123", root.GetString("unquoted"));
        Assert.Equal("1", root.Find("nested")!.GetString("a"));
    }

    [Fact]
    public void FindReturnsFirstMatch()
    {
        const string text = "\"r\" { \"name\" \"first\" \"name\" \"second\" }";
        Assert.Equal("first", TextVdf.Parse(text).Find("r")!.GetString("name"));
    }

    [Fact]
    public void ReplaceNameOnlyTouchesValue()
    {
        string replaced = TextVdf.ReplaceAppManifestName(Manifest, "反恐精英 2");
        Assert.Equal("反恐精英 2", TextVdf.GetAppManifestName(replaced));
        // 除 name 值外其余文本原样保留：去掉新旧值后应完全一致。
        Assert.Equal(
            Manifest.Replace("\"Counter-Strike 2\"", "@"),
            replaced.Replace("\"反恐精英 2\"", "@"));
    }

    [Fact]
    public void ReplaceNameEscapesQuotesAndBackslash()
    {
        string replaced = TextVdf.ReplaceAppManifestName(Manifest, "反恐\"精英\\2");
        Assert.Contains("反恐\\\"精英\\\\2", replaced);
        Assert.Equal("反恐\"精英\\2", TextVdf.GetAppManifestName(replaced));
    }

    [Fact]
    public void ReplaceNameMissing_Throws()
    {
        Assert.Throws<SteamDataException>(() =>
            TextVdf.ReplaceAppManifestName("\"AppState\" { \"appid\" \"730\" }", "新名"));
    }

    [Fact]
    public void ReplaceNameControlChar_Throws()
    {
        Assert.Throws<SteamDataException>(() => TextVdf.ReplaceAppManifestName(Manifest, "坏\n名字"));
    }

    [Theory]
    [InlineData("\"AppState\" { \"name\" \"未闭合 }")]
    [InlineData("\"AppState\" { \"name\" \"x\"")]
    [InlineData("\"AppState\" { \"name\" }")]
    [InlineData("\"AppState\"")]
    [InlineData("}")]
    public void ParseCorrupt_Throws(string text)
    {
        SteamDataException ex = Assert.Throws<SteamDataException>(() => TextVdf.Parse(text));
        Assert.Contains("VDF 解析失败", ex.Message);
    }

    [Fact]
    public void ParseDepthExceeded_Throws()
    {
        var builder = new System.Text.StringBuilder();
        for (int i = 0; i < TextVdf.MaxDepth + 5; i++)
        {
            builder.Append("\"k\" { ");
        }

        Assert.Throws<SteamDataException>(() => TextVdf.Parse(builder.ToString()));
    }

    [Fact]
    public void GetAppManifestAppIdInvalid_ReturnsNull()
    {
        Assert.Null(TextVdf.GetAppManifestAppId("\"AppState\" { \"appid\" \"abc\" }"));
        Assert.Null(TextVdf.GetAppManifestAppId("\"AppState\" { }"));
    }
}

public class SteamPathsTests
{
    [Fact]
    public void LibraryFoldersNewFormat()
    {
        using var temp = new TempDir();
        string secondLibrary = temp.Combine("lib2");
        Directory.CreateDirectory(secondLibrary);
        temp.WriteFile("steamapps/libraryfolders.vdf", $$"""
            "libraryfolders"
            {
                "0" { "path" "{{VdfText.Escape(temp.Path)}}" "label" "" }
                "1" { "path" "{{VdfText.Escape(secondLibrary)}}" }
                "2" { "path" "D:/SteamLibrary" }
                "3" { "path" "{{VdfText.Escape(secondLibrary)}}" }
            }
            """);

        IReadOnlyList<string> paths = SteamPaths.GetLibraryPaths(temp.Path);
        Assert.Equal(3, paths.Count);
        Assert.Equal(temp.Path, paths[0]); // steamRoot 在首位且去重
        Assert.Equal(secondLibrary, paths[1]); // POSIX 路径原样保留
        Assert.Equal(@"D:\SteamLibrary", paths[2]); // Windows 形态规范化为反斜杠
    }

    [Fact]
    public void LibraryFoldersOldFormat()
    {
        using var temp = new TempDir();
        temp.WriteFile("steamapps/libraryfolders.vdf", """
            "LibraryFolders"
            {
                "TimeNextStatsReport" "1700000000"
                "1" "E:\\Games\\SteamLibrary"
                "2" "F:\\Steam"
            }
            """);

        IReadOnlyList<string> paths = SteamPaths.GetLibraryPaths(temp.Path);
        Assert.Equal(new[] { temp.Path, @"E:\Games\SteamLibrary", @"F:\Steam" }, paths);
    }

    [Fact]
    public void LibraryFoldersMissing_ReturnsRootOnly()
    {
        using var temp = new TempDir();
        Assert.Equal(new[] { temp.Path }, SteamPaths.GetLibraryPaths(temp.Path));
    }

    [Fact]
    public void LibraryFoldersCorrupt_Throws()
    {
        using var temp = new TempDir();
        temp.WriteFile("steamapps/libraryfolders.vdf", "\"libraryfolders\" { \"0\" {");
        Assert.Throws<SteamDataException>(() => SteamPaths.GetLibraryPaths(temp.Path));
    }

    [Fact]
    public void FindAppInfoFiles()
    {
        using var temp = new TempDir();
        Assert.Null(SteamPaths.FindAppInfoFile(temp.Path));
        Assert.Empty(SteamPaths.FindAppInfoShardFiles(temp.Path));

        string single = temp.WriteFile("appcache/appinfo.vdf", "x");
        Assert.Equal(single, SteamPaths.FindAppInfoFile(temp.Path));

        temp.WriteFile("appcache/appinfo/appinfo_01.vdf", "x");
        temp.WriteFile("appcache/appinfo/appinfo_00.vdf", "x");
        temp.WriteFile("appcache/appinfo/other.vdf", "x");
        IReadOnlyList<string> shards = SteamPaths.FindAppInfoShardFiles(temp.Path);
        Assert.Equal(2, shards.Count);
        Assert.EndsWith("appinfo_00.vdf", shards[0]);
        Assert.EndsWith("appinfo_01.vdf", shards[1]);
    }

    [Fact]
    public void IsValidSteamRoot()
    {
        using var temp = new TempDir();
        Assert.False(SteamPaths.IsValidSteamRoot(temp.Path));
        Assert.False(SteamPaths.IsValidSteamRoot(temp.Combine("missing")));

        Directory.CreateDirectory(temp.Combine("steamapps"));
        Assert.True(SteamPaths.IsValidSteamRoot(temp.Path));

        using var temp2 = new TempDir();
        temp2.WriteFile("steam.exe", "x");
        Assert.True(SteamPaths.IsValidSteamRoot(temp2.Path));
    }
}
