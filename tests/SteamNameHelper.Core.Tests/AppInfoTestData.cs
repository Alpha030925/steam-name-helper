using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SteamNameHelper.Core.Tests;

/// <summary>二进制 KV 测试节点。</summary>
internal sealed class BinKv
{
    public required byte Type { get; init; }
    public required string Key { get; init; }
    public string? StringValue { get; init; }
    public long NumberValue { get; init; }
    public List<BinKv> Children { get; init; } = new();

    public static BinKv Map(string key, params BinKv[] children) =>
        new() { Type = 0x00, Key = key, Children = children.ToList() };

    public static BinKv Str(string key, string value) =>
        new() { Type = 0x01, Key = key, StringValue = value };

    public static BinKv Int(string key, int value) =>
        new() { Type = 0x02, Key = key, NumberValue = value };

    public static BinKv Float(string key, float value) =>
        new() { Type = 0x03, Key = key, NumberValue = BitConverter.SingleToInt32Bits(value) };

    public static BinKv Pointer(string key, uint value) =>
        new() { Type = 0x04, Key = key, NumberValue = value };

    public static BinKv WString(string key, string value) =>
        new() { Type = 0x05, Key = key, StringValue = value };

    public static BinKv Color(string key, uint value) =>
        new() { Type = 0x06, Key = key, NumberValue = value };

    public static BinKv UInt64(string key, ulong value) =>
        new() { Type = 0x07, Key = key, NumberValue = (long)value };

    public static BinKv Int64(string key, long value) =>
        new() { Type = 0x0A, Key = key, NumberValue = value };
}

/// <summary>
/// 按任务给定的格式口径构造 appinfo 样本文件（v39/v40/v41 单文件与 v42 分片）。
/// CRC 用逐位实现，与 Core 的查表实现互相独立校验。
/// </summary>
internal static class AppInfoTestData
{
    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>标准 appinfo 根结构，extended 里塞各种数值类型以覆盖跳过逻辑。</summary>
    public static BinKv MakeRoot(string? name, string? type)
    {
        var commonChildren = new List<BinKv>();
        if (name is not null)
        {
            commonChildren.Add(BinKv.Str("name", name));
        }

        if (type is not null)
        {
            commonChildren.Add(BinKv.Str("type", type));
        }

        commonChildren.Add(BinKv.Str("oslist", "windows"));
        return BinKv.Map(
            "appinfo",
            BinKv.Map("common", commonChildren.ToArray()),
            BinKv.Map(
                "extended",
                BinKv.Int("state", 4),
                BinKv.Float("score", 1.5f),
                BinKv.Pointer("ptr", 0xDEADBEEF),
                BinKv.WString("gamedir", "游戏目录"),
                BinKv.Color("color", 0xFF112233),
                BinKv.UInt64("big", 0x1122334455667788),
                BinKv.Int64("signed", -42)));
    }

    /// <summary>带 common/name_localized 的根结构（官方本地化名常中英混排）。</summary>
    public static BinKv MakeRootWithLocalized(
        string name, string type, params (string Language, string Value)[] localized) =>
        BinKv.Map(
            "appinfo",
            BinKv.Map(
                "common",
                BinKv.Str("name", name),
                BinKv.Map(
                    "name_localized",
                    localized.Select(pair => BinKv.Str(pair.Language, pair.Value)).ToArray()),
                BinKv.Str("type", type),
                BinKv.Str("oslist", "windows")),
            BinKv.Map("extended", BinKv.Int("state", 4)));

    public static byte[] BuildSingleFile(int version, params (uint AppId, BinKv Root)[] entries)
    {
        bool useStringTable = version == 41;
        var serializer = new KvSerializer(useStringTable);
        foreach ((_, BinKv root) in entries)
        {
            serializer.Collect(root);
        }

        using var output = new MemoryStream();
        WriteU32(output, version switch
        {
            39 => 0x07564427u,
            40 => 0x07564428u,
            41 => 0x07564429u,
            _ => throw new ArgumentOutOfRangeException(nameof(version)),
        });
        WriteU32(output, 1); // universe
        if (version == 41)
        {
            WriteI64(output, 0); // stringTableOffset 占位，稍后回填
        }

        foreach ((uint appId, BinKv root) in entries)
        {
            byte[] kv = serializer.Write(root);
            int fixedSize = version == 39 ? 40 : 60;
            WriteU32(output, appId);
            WriteU32(output, (uint)(fixedSize + kv.Length));
            WriteU32(output, 2); // infoState
            WriteU32(output, 1700000000); // lastUpdated
            WriteU64(output, 0x1122334455667788); // token
            output.Write(SHA1.HashData(Utf8.GetBytes("text-sha-" + appId))); // 文本形 sha1
            WriteU32(output, 12345); // changeNumber
            if (version >= 40)
            {
                output.Write(SHA1.HashData(kv)); // binarySha1
            }

            output.Write(kv);
        }

        WriteU32(output, 0); // 记录结束标记

        byte[] bytes = output.ToArray();
        if (version == 41)
        {
            long offset = bytes.Length;
            using var withTable = new MemoryStream();
            withTable.Write(bytes);
            WriteU32(withTable, (uint)serializer.Table.Count);
            foreach (string key in serializer.Table)
            {
                WriteCString(withTable, key);
            }

            bytes = withTable.ToArray();
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8, 8), offset);
        }

        return bytes;
    }

    public static byte[] BuildV42Shard(params (uint AppId, BinKv Root)[] entries) =>
        BuildV42Shard(entries, additionalContent: new uint[] { 111, 222 }, overrideCountries: "CN");

    public static byte[] BuildV42Shard(
        (uint AppId, BinKv Root)[] entries, uint[] additionalContent, string overrideCountries)
    {
        var serializer = new KvSerializer(useStringTable: true);
        foreach ((_, BinKv root) in entries)
        {
            serializer.Collect(root);
        }

        // data 区
        using var data = new MemoryStream();
        var offsets = new List<(uint Offset, uint Size)>();
        foreach ((uint appId, BinKv root) in entries)
        {
            byte[] kv = serializer.Write(root);
            uint offset = (uint)data.Length;
            data.Write(SHA1.HashData(kv));
            data.Write(kv);
            offsets.Add((offset, (uint)(20 + kv.Length)));
            _ = appId;
        }

        // string table（无 count 前缀）
        using var stringTable = new MemoryStream();
        foreach (string key in serializer.Table)
        {
            WriteCString(stringTable, key);
        }

        // index
        using var index = new MemoryStream();
        for (int i = 0; i < entries.Length; i++)
        {
            uint appId = entries[i].AppId;
            using var summary = new MemoryStream();
            WriteU32(summary, 777); // changeNumber
            WriteU32(summary, 1700000000); // lastUpdated
            WriteU64(summary, 0xAABBCCDDEEFF0011); // token
            summary.WriteByte(0); // prerelease
            summary.Write(SHA1.HashData(Utf8.GetBytes("text-sha-" + appId)));
            WriteU32(summary, 1); // type
            WriteU32(summary, 0); // parent
            summary.WriteByte(0); // exfgls
            WriteU32(summary, (uint)additionalContent.Length);
            foreach (uint extra in additionalContent)
            {
                WriteU32(summary, extra);
            }

            WriteI32(summary, 4); // releaseState
            WriteI32(summary, 0); // releaseStateOverride
            WriteI32(summary, 0); // releaseStateSteamChina
            summary.WriteByte(0); // overrideInverse
            WriteCString(summary, overrideCountries);
            byte[] summaryBytes = summary.ToArray();

            WriteU32(index, appId);
            WriteU32(index, offsets[i].Offset);
            WriteU32(index, offsets[i].Size);
            WriteU32(index, (uint)summaryBytes.Length);
            index.Write(summaryBytes);
        }

        byte[] indexBytes = index.ToArray();
        byte[] stringTableBytes = stringTable.ToArray();
        byte[] dataBytes = data.ToArray();

        var header = new byte[44];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), 0x0756442A);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), 1); // universe
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), 0); // shardIndex
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), 1); // shardCount
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16, 4), (uint)entries.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20, 4), (uint)indexBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24, 4), (uint)serializer.Table.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28, 4), (uint)stringTableBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32, 4), (uint)dataBytes.Length);
        uint indexCrc = Crc32Bitwise(indexBytes.Concat(stringTableBytes).ToArray());
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36, 4), indexCrc);
        uint headerCrc = Crc32Bitwise(header[..40]);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40, 4), headerCrc);

        return header.Concat(indexBytes).Concat(stringTableBytes).Concat(dataBytes).ToArray();
    }

    /// <summary>逐位 CRC-32（IEEE/zlib 口径），独立于 Core 查表实现。</summary>
    public static uint Crc32Bitwise(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        return crc ^ 0xFFFFFFFF;
    }

    public static uint ReadU32(byte[] bytes, int pos) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos, 4));

    private sealed class KvSerializer
    {
        private readonly bool _useStringTable;
        private readonly Dictionary<string, int> _index = new();

        public KvSerializer(bool useStringTable) => _useStringTable = useStringTable;

        public List<string> Table { get; } = new();

        public void Collect(BinKv node)
        {
            if (_useStringTable && !_index.ContainsKey(node.Key))
            {
                _index[node.Key] = Table.Count;
                Table.Add(node.Key);
            }

            foreach (BinKv child in node.Children)
            {
                Collect(child);
            }
        }

        public byte[] Write(BinKv root)
        {
            using var output = new MemoryStream();
            WriteNode(output, root);
            return output.ToArray();
        }

        private void WriteNode(Stream output, BinKv node)
        {
            output.WriteByte(node.Type);
            if (_useStringTable)
            {
                WriteI32(output, _index[node.Key]);
            }
            else
            {
                WriteCString(output, node.Key);
            }

            switch (node.Type)
            {
                case 0x00:
                    foreach (BinKv child in node.Children)
                    {
                        WriteNode(output, child);
                    }

                    output.WriteByte(0x08);
                    break;
                case 0x01:
                    WriteCString(output, node.StringValue!);
                    break;
                case 0x02:
                case 0x03:
                case 0x04:
                case 0x06:
                    WriteI32(output, (int)node.NumberValue);
                    break;
                case 0x05:
                    output.Write(Encoding.Unicode.GetBytes(node.StringValue!));
                    output.Write(new byte[2]);
                    break;
                case 0x07:
                case 0x0A:
                    WriteI64(output, node.NumberValue);
                    break;
                default:
                    throw new InvalidOperationException($"未知测试 KV 类型 {node.Type}");
            }
        }
    }

    private static void WriteCString(Stream output, string value)
    {
        output.Write(Utf8.GetBytes(value));
        output.WriteByte(0);
    }

    private static void WriteU32(Stream output, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        output.Write(buffer);
    }

    private static void WriteI32(Stream output, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        output.Write(buffer);
    }

    private static void WriteU64(Stream output, ulong value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        output.Write(buffer);
    }

    private static void WriteI64(Stream output, long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        output.Write(buffer);
    }
}
