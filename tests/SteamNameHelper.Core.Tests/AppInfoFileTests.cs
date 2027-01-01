using System.Buffers.Binary;
using System.Security.Cryptography;
using Xunit;

namespace SteamNameHelper.Core.Tests;

public class AppInfoFileTests
{
    [Theory]
    [InlineData(39)]
    [InlineData(40)]
    [InlineData(41)]
    public void SingleFile_ReadEntries(int version)
    {
        using var temp = new TempDir();
        string path = temp.WriteBytes("appinfo.vdf", AppInfoTestData.BuildSingleFile(
            version,
            (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")),
            (570, AppInfoTestData.MakeRoot("Dota 2", "game")),
            (1234, AppInfoTestData.MakeRoot("Some DLC", "dlc"))));

        Assert.Equal(version, AppInfoFile.DetectVersion(path));
        IReadOnlyList<AppInfoEntry> entries = AppInfoFile.ReadEntries(path);
        Assert.Equal(3, entries.Count);
        Assert.Equal(new AppInfoEntry(730, "Counter-Strike 2", "game"), entries[0]);
        Assert.Equal(new AppInfoEntry(570, "Dota 2", "game"), entries[1]);
        Assert.Equal(new AppInfoEntry(1234, "Some DLC", "dlc"), entries[2]);
    }

    [Theory]
    [InlineData(39)]
    [InlineData(40)]
    [InlineData(41)]
    public void SingleFile_RewriteLongerAndShorter(int version)
    {
        using var temp = new TempDir();
        byte[] original = AppInfoTestData.BuildSingleFile(
            version,
            (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")),
            (570, AppInfoTestData.MakeRoot("Dota 2", "game")));
        string path = temp.WriteBytes("appinfo.vdf", original);

        AppInfoFile.RewriteNames(path, new Dictionary<uint, string>
        {
            [730] = "反恐精英 2：全球攻势特别版", // 变长
            [570] = "刀塔", // 变短
        });

        IReadOnlyList<AppInfoEntry> entries = AppInfoFile.ReadEntries(path);
        Assert.Equal("反恐精英 2：全球攻势特别版", entries[0].Name);
        Assert.Equal("刀塔", entries[1].Name);
        Assert.Equal("game", entries[0].Type);

        VerifySingleFileStructure(File.ReadAllBytes(path), version, expectedCount: 2);
    }

    [Theory]
    [InlineData(39)]
    [InlineData(40)]
    [InlineData(41)]
    public void SingleFile_RewriteOneLeavesOtherUntouched(int version)
    {
        using var temp = new TempDir();
        string path = temp.WriteBytes("appinfo.vdf", AppInfoTestData.BuildSingleFile(
            version,
            (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")),
            (570, AppInfoTestData.MakeRoot("Dota 2", "game"))));

        AppInfoFile.RewriteNames(path, new Dictionary<uint, string> { [570] = "刀塔 2" });

        IReadOnlyList<AppInfoEntry> entries = AppInfoFile.ReadEntries(path);
        Assert.Equal("Counter-Strike 2", entries[0].Name);
        Assert.Equal("刀塔 2", entries[1].Name);
        VerifySingleFileStructure(File.ReadAllBytes(path), version, expectedCount: 2);
    }

    [Theory]
    [InlineData(39)]
    [InlineData(40)]
    [InlineData(41)]
    public void SingleFile_RewriteAlsoReplacesLocalizedNames(int version)
    {
        // 回归：Steam 界面优先显示 name_localized/schinese，官方名中英混排
        // （如「冰与火之舞 A Dance of Fire and Ice」）；只改 common/name 会被盖过，
        // 改名须同步替换 name_localized 全部语言值。
        using var temp = new TempDir();
        string path = temp.WriteBytes("appinfo.vdf", AppInfoTestData.BuildSingleFile(
            version,
            (977950, AppInfoTestData.MakeRootWithLocalized(
                "A Dance of Fire and Ice", "game",
                ("english", "A Dance of Fire and Ice"),
                ("schinese", "冰与火之舞 A Dance of Fire and Ice"),
                ("tchinese", "冰與火之舞 A Dance of Fire and Ice"))),
            (570, AppInfoTestData.MakeRoot("Dota 2", "game"))));

        IReadOnlyList<AppInfoEntry> before = AppInfoFile.ReadEntries(path);
        Assert.Equal("冰与火之舞 A Dance of Fire and Ice", before[0].LocalizedName);

        AppInfoFile.RewriteNames(path, new Dictionary<uint, string> { [977950] = "冰与火之舞" });

        IReadOnlyList<AppInfoEntry> entries = AppInfoFile.ReadEntries(path);
        Assert.Equal("冰与火之舞", entries[0].Name);
        Assert.Equal("冰与火之舞", entries[0].LocalizedName);
        Assert.Equal("Dota 2", entries[1].Name);
        // 全部语言值都已替换，文件中不再残留混排/英文名。
        string raw = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Assert.DoesNotContain("A Dance of Fire and Ice", raw);
        Assert.DoesNotContain("冰與火之舞", raw);
        VerifySingleFileStructure(File.ReadAllBytes(path), version, expectedCount: 2);
    }

    [Fact]
    public void V42_RewriteAlsoReplacesLocalizedNames()
    {
        using var temp = new TempDir();
        string path = temp.WriteBytes("appinfo_0.vdf", AppInfoTestData.BuildV42Shard(
            (2488340, AppInfoTestData.MakeRootWithLocalized(
                "Dream Town Island", "game",
                ("english", "Dream Town Island"),
                ("schinese", "创造都市岛物语 Dream Town Island"))),
            (570, AppInfoTestData.MakeRoot("Dota 2", "game"))));

        AppInfoFile.RewriteNames(path, new Dictionary<uint, string> { [2488340] = "创造都市岛物语" });

        IReadOnlyList<AppInfoEntry> entries = AppInfoFile.ReadEntries(path);
        Assert.Equal("创造都市岛物语", entries[0].Name);
        Assert.Equal("创造都市岛物语", entries[0].LocalizedName);
        Assert.Equal("Dota 2", entries[1].Name);
        string raw = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Assert.DoesNotContain("Dream Town Island", raw);
        VerifyV42Structure(File.ReadAllBytes(path), expectedCount: 2);
    }

    /// <summary>逐项校验 size / binary SHA-1 / string table offset（v41）。</summary>
    private static void VerifySingleFileStructure(byte[] bytes, int version, int expectedCount)
    {
        int headerSize = version == 41 ? 16 : 8;
        int fixedSize = version == 39 ? 40 : 60;
        int pos = headerSize;
        int count = 0;
        while (true)
        {
            uint appId = AppInfoTestData.ReadU32(bytes, pos);
            if (appId == 0)
            {
                pos += 4;
                break;
            }

            uint size = AppInfoTestData.ReadU32(bytes, pos + 4);
            int recordEnd = pos + 8 + (int)size;
            Assert.True(recordEnd <= bytes.Length, $"appid {appId} 记录越界");
            int kvStart = pos + 8 + fixedSize;
            if (version >= 40)
            {
                byte[] expectedSha = SHA1.HashData(bytes[kvStart..recordEnd]);
                Assert.Equal(expectedSha, bytes[(kvStart - 20)..kvStart]);
            }

            count++;
            pos = recordEnd;
        }

        Assert.Equal(expectedCount, count);
        if (version == 41)
        {
            long offset = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(8, 8));
            Assert.Equal(pos, offset); // string table 紧跟结束标记，offset 已随改名平移
            uint tableCount = AppInfoTestData.ReadU32(bytes, (int)offset);
            Assert.True(tableCount > 0);
            // 表内应能找到 common/name 等 key
            string tableText = System.Text.Encoding.UTF8.GetString(bytes, (int)offset + 4, bytes.Length - (int)offset - 4);
            Assert.Contains("common", tableText);
            Assert.Contains("name", tableText);
        }
        else
        {
            Assert.Equal(bytes.Length, pos);
        }
    }

    [Fact]
    public void V42_ReadAndRewrite()
    {
        using var temp = new TempDir();
        byte[] original = AppInfoTestData.BuildV42Shard(
            (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")),
            (570, AppInfoTestData.MakeRoot("Dota 2", "game")),
            (440, AppInfoTestData.MakeRoot("Team Fortress 2", "game")));
        string path = temp.WriteBytes("appinfo_00.vdf", original);

        Assert.Equal(42, AppInfoFile.DetectVersion(path));
        IReadOnlyList<AppInfoEntry> before = AppInfoFile.ReadEntries(path);
        Assert.Equal(3, before.Count);
        Assert.Equal("Counter-Strike 2", before[0].Name);

        AppInfoFile.RewriteNames(path, new Dictionary<uint, string>
        {
            [730] = "反恐精英 2：全球攻势特别版", // 变长，后续条目 offset 平移
            [440] = "军团要塞", // 变短
        });

        IReadOnlyList<AppInfoEntry> after = AppInfoFile.ReadEntries(path);
        Assert.Equal("反恐精英 2：全球攻势特别版", after[0].Name);
        Assert.Equal("Dota 2", after[1].Name);
        Assert.Equal("军团要塞", after[2].Name);
        VerifyV42Structure(File.ReadAllBytes(path), expectedCount: 3);
    }

    /// <summary>逐项校验 v42 index 偏移、dataSize、双 CRC 与 binary SHA-1。</summary>
    private static void VerifyV42Structure(byte[] bytes, int expectedCount)
    {
        uint appCount = AppInfoTestData.ReadU32(bytes, 16);
        uint indexSize = AppInfoTestData.ReadU32(bytes, 20);
        uint stringTableSize = AppInfoTestData.ReadU32(bytes, 28);
        uint dataSize = AppInfoTestData.ReadU32(bytes, 32);
        uint indexCrc = AppInfoTestData.ReadU32(bytes, 36);
        uint headerCrc = AppInfoTestData.ReadU32(bytes, 40);

        Assert.Equal((uint)expectedCount, appCount);
        Assert.Equal(bytes.Length, 44 + (int)indexSize + (int)stringTableSize + (int)dataSize);

        byte[] indexBytes = bytes[44..(44 + (int)indexSize)];
        byte[] stringTableBytes = bytes[(44 + (int)indexSize)..(44 + (int)indexSize + (int)stringTableSize)];
        Assert.Equal(AppInfoTestData.Crc32Bitwise(indexBytes.Concat(stringTableBytes).ToArray()), indexCrc);
        Assert.Equal(AppInfoTestData.Crc32Bitwise(bytes[..40]), headerCrc);

        int dataStart = 44 + (int)indexSize + (int)stringTableSize;
        int pos = 44;
        uint previousEnd = 0;
        for (int i = 0; i < expectedCount; i++)
        {
            uint dataOffset = AppInfoTestData.ReadU32(bytes, pos + 4);
            uint entryDataSize = AppInfoTestData.ReadU32(bytes, pos + 8);
            uint summarySize = AppInfoTestData.ReadU32(bytes, pos + 12);
            Assert.Equal(previousEnd, dataOffset); // 条目连续排布，offset 已正确平移
            int entryStart = dataStart + (int)dataOffset;
            int entryEnd = entryStart + (int)entryDataSize;
            byte[] expectedSha = SHA1.HashData(bytes[(entryStart + 20)..entryEnd]);
            Assert.Equal(expectedSha, bytes[entryStart..(entryStart + 20)]);
            previousEnd = dataOffset + entryDataSize;
            pos += 16 + (int)summarySize;
        }

        Assert.Equal(dataSize, previousEnd);
    }

    [Fact]
    public void RewriteUnknownAppId_ThrowsAndFileUnchanged()
    {
        using var temp = new TempDir();
        byte[] original = AppInfoTestData.BuildSingleFile(
            41, (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")));
        string path = temp.WriteBytes("appinfo.vdf", original);

        Assert.Throws<SteamDataException>(() =>
            AppInfoFile.RewriteNames(path, new Dictionary<uint, string> { [999999] = "不存在" }));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void RewriteEntryWithoutName_ThrowsAndFileUnchanged()
    {
        using var temp = new TempDir();
        byte[] original = AppInfoTestData.BuildV42Shard(
            (730, AppInfoTestData.MakeRoot(name: null, type: "game")));
        string path = temp.WriteBytes("appinfo_00.vdf", original);

        IReadOnlyList<AppInfoEntry> entries = AppInfoFile.ReadEntries(path);
        Assert.Null(entries[0].Name);
        Assert.Equal("game", entries[0].Type);

        Assert.Throws<SteamDataException>(() =>
            AppInfoFile.RewriteNames(path, new Dictionary<uint, string> { [730] = "反恐精英 2" }));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void RewriteEmptyNames_DoesNotTouchFile()
    {
        using var temp = new TempDir();
        byte[] original = AppInfoTestData.BuildSingleFile(
            40, (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")));
        string path = temp.WriteBytes("appinfo.vdf", original);

        AppInfoFile.RewriteNames(path, new Dictionary<uint, string>());
        Assert.Equal(original, File.ReadAllBytes(path));

        // 空字典直接返回，连不存在的路径也不报错。
        AppInfoFile.RewriteNames(temp.Combine("missing.vdf"), new Dictionary<uint, string>());
    }

    [Fact]
    public void UnsupportedMagic_Throws()
    {
        using var temp = new TempDir();
        string path = temp.WriteBytes("appinfo.vdf", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
        SteamDataException ex = Assert.Throws<SteamDataException>(() => AppInfoFile.DetectVersion(path));
        Assert.Contains("0x04030201", ex.Message);
        Assert.Throws<SteamDataException>(() => AppInfoFile.ReadEntries(path));
    }

    [Theory]
    [InlineData(39)]
    [InlineData(41)]
    public void TruncatedSingleFile_Throws(int version)
    {
        using var temp = new TempDir();
        byte[] full = AppInfoTestData.BuildSingleFile(
            version,
            (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")),
            (570, AppInfoTestData.MakeRoot("Dota 2", "game")));
        string path = temp.WriteBytes("appinfo.vdf", full[..(full.Length / 2)]);
        Assert.Throws<SteamDataException>(() => AppInfoFile.ReadEntries(path));
    }

    [Fact]
    public void TruncatedV42_Throws()
    {
        using var temp = new TempDir();
        byte[] full = AppInfoTestData.BuildV42Shard(
            (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game")));
        string path = temp.WriteBytes("appinfo_00.vdf", full[..(full.Length - 10)]);
        Assert.Throws<SteamDataException>(() => AppInfoFile.ReadEntries(path));
    }

    [Fact]
    public void RewriteNameWithQuotesAndBackslash()
    {
        using var temp = new TempDir();
        string path = temp.WriteBytes("appinfo.vdf", AppInfoTestData.BuildSingleFile(
            40, (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game"))));
        AppInfoFile.RewriteNames(path, new Dictionary<uint, string> { [730] = "反恐\"精英\\2" });
        Assert.Equal("反恐\"精英\\2", AppInfoFile.ReadEntries(path)[0].Name);
    }

    [Fact]
    public void RewriteControlCharName_Throws()
    {
        using var temp = new TempDir();
        string path = temp.WriteBytes("appinfo.vdf", AppInfoTestData.BuildSingleFile(
            40, (730, AppInfoTestData.MakeRoot("Counter-Strike 2", "game"))));
        Assert.Throws<SteamDataException>(() =>
            AppInfoFile.RewriteNames(path, new Dictionary<uint, string> { [730] = "坏\n名字" }));
    }
}
