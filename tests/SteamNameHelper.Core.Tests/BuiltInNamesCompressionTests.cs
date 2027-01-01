using System.IO.Compression;
using System.Reflection;
using System.Text;
using Xunit;

namespace SteamNameHelper.Core.Tests;

/// <summary>
/// 词表压缩嵌入校验：gzip 压缩嵌入、运行时解压加载。
/// 往返一致、损坏数据明确报错、嵌入资源确为压缩版且条数与源表一致。
/// </summary>
public class BuiltInNamesCompressionTests
{
    [Fact]
    public void DecompressRoundTripPreservesBytes()
    {
        // 构造与 names.json 同构的样本（中文 + 重复结构，压缩率有代表性）。
        var builder = new StringBuilder("[");
        for (int i = 0; i < 5000; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append($"{{\"appId\":{1000 + i},\"english\":\"Game {i}\",\"chinese\":\"游戏{i}\"}}");
        }
        builder.Append(']');
        byte[] original = Encoding.UTF8.GetBytes(builder.ToString());

        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(original, 0, original.Length);
        }

        Assert.True(compressed.Length < original.Length,
            $"压缩后应更小：{compressed.Length} vs {original.Length}");

        compressed.Position = 0;
        byte[] restored = BuiltInNames.DecompressTable(compressed);
        Assert.Equal(original, restored);
    }

    [Fact]
    public void DecompressCorruptDataThrowsSteamDataException()
    {
        byte[] garbage = Encoding.UTF8.GetBytes("this is not gzip data at all {{{");
        using var stream = new MemoryStream(garbage);
        Assert.Throws<SteamDataException>(() => BuiltInNames.DecompressTable(stream));
    }

    [Fact]
    public void EmbeddedResourceIsCompressedAndCountMatchesSourceTable()
    {
        Assembly assembly = typeof(BuiltInNames).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(BuiltInNames.ResourceName);
        Assert.NotNull(stream);

        // 压缩资源应远小于源表 17 MB（gzip 后约 5 MB），且解压后条数完整。
        // 注意 DecompressTable 会关闭传入流，长度须先取。
        long compressedLength = stream!.Length;
        Assert.True(compressedLength < 8 * 1024 * 1024,
            $"嵌入词表资源 {compressedLength} 字节，未被压缩？");

        byte[] json = BuiltInNames.DecompressTable(stream);
        Assert.True(json.Length > compressedLength);
        Assert.True(BuiltInNames.Count >= 201000,
            $"解压加载后词表仅 {BuiltInNames.Count} 条，应不少于 201000 条");
    }

    [Fact]
    public void EmbeddedTableMatchesSourceNamesJsonByteForByte()
    {
        // 防手工改 names.json 后忘记同步 names.json.gz（正常由刷新脚本同步生成）。
        // 测试在仓库内运行时校验；找不到源文件（脱离仓库运行）则跳过。
        string? dir = AppContext.BaseDirectory;
        string? sourcePath = null;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string candidate = Path.Combine(dir,
                "src", "SteamNameHelper.Core", "Data", "names.json");
            if (File.Exists(candidate)) { sourcePath = candidate; break; }
            dir = Path.GetDirectoryName(dir);
        }
        if (sourcePath is null) return;

        Assembly assembly = typeof(BuiltInNames).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(BuiltInNames.ResourceName);
        Assert.NotNull(stream);
        byte[] decompressed = BuiltInNames.DecompressTable(stream!);
        // Windows checkout 可能把源文件转 CRLF（.gitattributes 已固定 LF，
        // 此处再归一化兜底），比较前统一换行。
        static byte[] Normalize(byte[] bytes) =>
            Encoding.UTF8.GetBytes(
                Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n"));
        Assert.Equal(Normalize(File.ReadAllBytes(sourcePath)), Normalize(decompressed));
    }
}
