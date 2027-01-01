using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SteamNameHelper.Core.Internal;

namespace SteamNameHelper.Core;

/// <summary>
/// Steam appinfo 文件读写：单文件 v39/v40/v41 与 v42 分片文件。
/// RewriteNames 替换目标 appid 的 common/name 与 common/name_localized 全部语言值
/// 字节区间（Steam 界面优先显示 name_localized/schinese，只改 common/name 会被
/// 官方中英混排本地化名盖过，如「冰与火之舞 A Dance of Fire and Ice」），其余字节原样保留，
/// 并同步修正各版本的 size / binary SHA-1 / string table offset / index 偏移与 CRC。
/// 损坏或截断输入抛 <see cref="SteamDataException"/>，绝不返回半成品。
/// </summary>
public static class AppInfoFile
{
    private const uint MagicV39 = 0x07564427;
    private const uint MagicV40 = 0x07564428;
    private const uint MagicV41 = 0x07564429;
    private const uint MagicV42 = 0x0756442A;

    private const int V42HeaderSize = 44;
    private const int Sha1Size = 20;
    private const int MaxKvDepth = 100;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding LenientUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>读 magic 返回版本 39/40/41/42；不支持或文件过短抛错并说明 magic。</summary>
    public static int DetectVersion(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] header = new byte[4];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            int read = 0;
            while (read < header.Length)
            {
                int n = stream.Read(header, read, header.Length - read);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            if (read < header.Length)
            {
                throw new SteamDataException($"appinfo 文件过短（{read} 字节）：{path}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"读取 appinfo 文件失败：{path}（{ex.Message}）", ex);
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
        return VersionFromMagic(magic, path);
    }

    /// <summary>
    /// 读取全部条目的 appid 与 common/name、common/type、本地化名（缺失为 null）。
    /// 单文件 v39–v41 或单个 v42 分片均可。损坏/截断抛错，不返回半成品。
    /// </summary>
    public static IReadOnlyList<AppInfoEntry> ReadEntries(string path)
    {
        ParsedFile parsed = ParseFile(path);
        var entries = new List<AppInfoEntry>(parsed.Records.Count);
        foreach (Record record in parsed.Records)
        {
            entries.Add(new AppInfoEntry(record.AppId, record.Name, record.Type, record.ParentAppId, record.LocalizedName));
        }

        return entries;
    }

    /// <summary>
    /// 就地重写目标 appid 的 common/name 与 name_localized 全部语言值（临时文件 + Move 原子替换）。
    /// 先全部校验定位、后一次性写：任一目标不存在或无 common/name 时抛错且不写文件。
    /// newNames 为空直接返回不写。
    /// </summary>
    public static void RewriteNames(string path, IReadOnlyDictionary<uint, string> newNames)
    {
        ArgumentNullException.ThrowIfNull(newNames);
        if (newNames.Count == 0)
        {
            return;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var newNameBytes = new Dictionary<uint, byte[]>();
        foreach ((uint appId, string name) in newNames)
        {
            if (appId == 0)
            {
                throw new SteamDataException("RewriteNames：appid 不能为 0。");
            }

            NameValidation.ValidateWritableName(name, $"RewriteNames appid {appId}");
            newNameBytes[appId] = LenientUtf8.GetBytes(name);
        }

        ParsedFile parsed = ParseFile(path);

        // 全部校验定位后才构建新文件内容。
        var targets = new Dictionary<Record, byte[]>();
        foreach ((uint appId, byte[] nameBytes) in newNameBytes)
        {
            bool found = false;
            foreach (Record record in parsed.Records)
            {
                if (record.AppId != appId)
                {
                    continue;
                }

                found = true;
                if (record.NameValueStart < 0)
                {
                    throw new SteamDataException($"appid {appId} 在 appinfo 中没有 common/name，无法改名：{path}");
                }

                targets[record] = nameBytes;
            }

            if (!found)
            {
                throw new SteamDataException($"appid {appId} 不在 appinfo 中：{path}");
            }
        }

        byte[] rebuilt = parsed.Version == 42
            ? BuildV42(parsed, targets)
            : BuildSingleFile(parsed, targets);

        try
        {
            FileIo.WriteAllBytesAtomic(path, rebuilt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"写入 appinfo 文件失败：{path}（{ex.Message}）", ex);
        }
    }

    // ---------- 解析 ----------

    private sealed class Record
    {
        public required uint AppId { get; init; }
        public string? Name { get; set; }
        public string? LocalizedName { get; set; }
        public string? Type { get; set; }
        public uint ParentAppId { get; set; }

        /// <summary>common/name 值字节区间（不含结尾 NUL），无 name 时为 -1。</summary>
        public int NameValueStart { get; set; } = -1;
        public int NameValueEnd { get; set; } = -1;

        /// <summary>全部待替换名称值区间：common/name + name_localized 各语言值。</summary>
        public List<(int Start, int End)> NameValueRanges { get; } = new();

        // v39–v41
        public int RecordStart { get; set; }
        public int KvStart { get; set; }
        public int KvEnd { get; set; }
        public int SizeFieldPos { get; set; } = -1;
        public uint RecordSize { get; set; }
        public int BinarySha1Pos { get; set; } = -1;

        // v42
        public uint DataOffset { get; set; }
        public uint DataSize { get; set; }
        public int IndexDataOffsetFieldPos { get; set; } = -1;
        public int IndexDataSizeFieldPos { get; set; } = -1;
    }

    private sealed class ParsedFile
    {
        public required int Version { get; init; }
        public required byte[] Bytes { get; init; }
        public required List<Record> Records { get; init; }

        // v39–v41
        public int HeaderSize { get; set; }
        public int TerminatorPos { get; set; }
        public long StringTableOffset { get; set; }

        // v42
        public int IndexStart { get; set; }
        public int IndexSize { get; set; }
        public int StringTableStart { get; set; }
        public int StringTableSize { get; set; }
        public int DataStart { get; set; }
        public int DataSize { get; set; }
    }

    private static int VersionFromMagic(uint magic, string path) => magic switch
    {
        MagicV39 => 39,
        MagicV40 => 40,
        MagicV41 => 41,
        MagicV42 => 42,
        _ => throw new SteamDataException($"不支持的 appinfo magic 0x{magic:X8}：{path}"),
    };

    private static ParsedFile ParseFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"读取 appinfo 文件失败：{path}（{ex.Message}）", ex);
        }

        if (bytes.Length < 8)
        {
            throw new SteamDataException($"appinfo 文件过短（{bytes.Length} 字节）：{path}");
        }

        uint magic = ReadU32(bytes, 0, path);
        int version = VersionFromMagic(magic, path);
        return version == 42 ? ParseV42(bytes, path) : ParseSingleFile(bytes, version, path);
    }

    private static ParsedFile ParseSingleFile(byte[] bytes, int version, string path)
    {
        int headerSize = version == 41 ? 16 : 8;
        EnsureRange(bytes, 0, headerSize, path, "header");

        IReadOnlyList<string>? stringTable = null;
        long stringTableOffset = 0;
        if (version == 41)
        {
            stringTableOffset = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(8, 8));
            if (stringTableOffset < headerSize || stringTableOffset > bytes.Length - 4L)
            {
                throw new SteamDataException(
                    $"appinfo v41 string table offset 越界（{stringTableOffset}，文件长 {bytes.Length}）：{path}");
            }

            int tablePos = (int)stringTableOffset;
            uint count = ReadU32(bytes, tablePos, path);
            if (count > (uint)(bytes.Length - tablePos - 4))
            {
                throw new SteamDataException($"appinfo v41 string table 条目数异常（{count}）：{path}");
            }

            var table = new List<string>((int)count);
            int pos = tablePos + 4;
            for (uint i = 0; i < count; i++)
            {
                table.Add(ReadCStringStrict(bytes, ref pos, bytes.Length, path, "string table"));
            }

            EnsureTrailingZeros(bytes, pos, path, "string table 之后");
            stringTable = table;
        }

        // 记录固定字段：infoState, lastUpdated, token, sha1(20), changeNumber，v40+ 另加 binarySha1(20)。
        int fixedSize = version == 39 ? 40 : 60;
        var records = new List<Record>();
        int cursor = headerSize;
        int terminatorPos;
        while (true)
        {
            EnsureRange(bytes, cursor, 4, path, "记录 appid（文件可能被截断）");
            uint appId = ReadU32(bytes, cursor, path);
            if (appId == 0)
            {
                terminatorPos = cursor;
                cursor += 4;
                break;
            }

            EnsureRange(bytes, cursor, 8, path, $"appid {appId} 记录头");
            uint size = ReadU32(bytes, cursor + 4, path);
            long recordEndLong = (long)cursor + 8 + size;
            if (size < fixedSize || recordEndLong > bytes.Length)
            {
                throw new SteamDataException(
                    $"appid {appId} 记录 size 异常（{size}，文件长 {bytes.Length}）：{path}");
            }

            int recordEnd = (int)recordEndLong;
            int kvStart = cursor + 8 + fixedSize;
            var record = new Record
            {
                AppId = appId,
                RecordStart = cursor,
                KvStart = kvStart,
                KvEnd = recordEnd,
                SizeFieldPos = cursor + 4,
                RecordSize = size,
                BinarySha1Pos = version == 39 ? -1 : kvStart - Sha1Size,
            };
            FillNameAndType(bytes, kvStart, recordEnd, stringTable, record, path);
            records.Add(record);
            cursor = recordEnd;
        }

        if (version == 41)
        {
            if (stringTableOffset < cursor)
            {
                throw new SteamDataException(
                    $"appinfo v41 string table 与记录区重叠（offset {stringTableOffset}，记录结束于 {cursor}）：{path}");
            }
        }
        else
        {
            EnsureTrailingZeros(bytes, cursor, path, "记录结束标记之后");
        }

        return new ParsedFile
        {
            Version = version,
            Bytes = bytes,
            Records = records,
            HeaderSize = headerSize,
            TerminatorPos = terminatorPos,
            StringTableOffset = stringTableOffset,
        };
    }

    private static ParsedFile ParseV42(byte[] bytes, string path)
    {
        EnsureRange(bytes, 0, V42HeaderSize, path, "v42 header");
        uint appCount = ReadU32(bytes, 16, path);
        uint indexSize = ReadU32(bytes, 20, path);
        uint stringCount = ReadU32(bytes, 24, path);
        uint stringTableSize = ReadU32(bytes, 28, path);
        uint dataSize = ReadU32(bytes, 32, path);

        long totalLong = (long)V42HeaderSize + indexSize + stringTableSize + dataSize;
        if (totalLong > bytes.Length)
        {
            throw new SteamDataException(
                $"appinfo v42 分片长度异常（header 声明 {totalLong} 字节，文件长 {bytes.Length}）：{path}");
        }

        EnsureTrailingZeros(bytes, (int)totalLong, path, "v42 数据区之后");

        int indexStart = V42HeaderSize;
        int stringTableStart = indexStart + (int)indexSize;
        int dataStart = stringTableStart + (int)stringTableSize;

        if (appCount > indexSize / 16)
        {
            throw new SteamDataException($"appinfo v42 appCount 异常（{appCount}，index {indexSize} 字节）：{path}");
        }

        if (stringCount > stringTableSize)
        {
            throw new SteamDataException($"appinfo v42 stringCount 异常（{stringCount}）：{path}");
        }

        // string table：stringCount 个零结尾字符串，无 count 前缀。
        var stringTable = new List<string>((int)stringCount);
        int tablePos = stringTableStart;
        int tableEnd = stringTableStart + (int)stringTableSize;
        for (uint i = 0; i < stringCount; i++)
        {
            stringTable.Add(ReadCStringStrict(bytes, ref tablePos, tableEnd, path, "v42 string table"));
        }

        EnsureTrailingZeros(bytes, tablePos, tableEnd, path, "v42 string table 填充区");

        // index：appCount 条变长条目。
        var records = new List<Record>((int)appCount);
        int indexEnd = indexStart + (int)indexSize;
        int pos = indexStart;
        for (uint i = 0; i < appCount; i++)
        {
            int entryStart = pos;
            EnsureRange(bytes, pos, 16, indexEnd, path, $"v42 index 条目 {i}");
            uint appId = ReadU32(bytes, pos, path);
            uint dataOffset = ReadU32(bytes, pos + 4, path);
            uint entryDataSize = ReadU32(bytes, pos + 8, path);
            uint summarySize = ReadU32(bytes, pos + 12, path);
            long summaryEndLong = (long)pos + 16 + summarySize;
            if (summaryEndLong > indexEnd)
            {
                throw new SteamDataException(
                    $"appinfo v42 index 条目 {i}（appid {appId}）summarySize 越界（{summarySize}）：{path}");
            }

            int summaryEnd = (int)summaryEndLong;
            ValidateIndexSummary(bytes, pos + 16, summaryEnd, appId, path);

            if (appId == 0)
            {
                throw new SteamDataException($"appinfo v42 index 条目 {i} 的 appid 为 0：{path}");
            }

            if (entryDataSize <= Sha1Size || (long)dataOffset + entryDataSize > dataSize)
            {
                throw new SteamDataException(
                    $"appid {appId} 的 v42 数据区间越界（offset {dataOffset}，size {entryDataSize}，数据区 {dataSize}）：{path}");
            }

            var record = new Record
            {
                AppId = appId,
                DataOffset = dataOffset,
                DataSize = entryDataSize,
                IndexDataOffsetFieldPos = entryStart + 4,
                IndexDataSizeFieldPos = entryStart + 8,
                KvStart = dataStart + (int)dataOffset + Sha1Size,
                KvEnd = dataStart + (int)dataOffset + (int)entryDataSize,
            };
            FillNameAndType(bytes, record.KvStart, record.KvEnd, stringTable, record, path);
            records.Add(record);
            pos = summaryEnd;
        }

        return new ParsedFile
        {
            Version = 42,
            Bytes = bytes,
            Records = records,
            IndexStart = indexStart,
            IndexSize = (int)indexSize,
            StringTableStart = stringTableStart,
            StringTableSize = (int)stringTableSize,
            DataStart = dataStart,
            DataSize = (int)dataSize,
        };
    }

    /// <summary>
    /// 校验 v42 index 条目的 summary 字段能完整落在 summarySize 区间内。
    /// 字段口径：changeNumber, lastUpdated, token(u64), prerelease(u8), sha1(20), type, parent,
    /// exfgls(u8), additionalContentCount + count*u32, releaseState i32×3, overrideInverse(u8),
    /// overrideCountries 零结尾字符串。解析后允许区间内有未知尾随字节（向前兼容），按 summarySize 跳到下一条。
    /// </summary>
    private static void ValidateIndexSummary(byte[] bytes, int start, int end, uint appId, string path)
    {
        int pos = start;
        void Need(int count, string field)
        {
            if (count < 0 || pos > end - count)
            {
                throw new SteamDataException(
                    $"appid {appId} 的 v42 index summary 截断（字段 {field}）：{path}");
            }

            pos += count;
        }

        Need(4, "changeNumber");
        Need(4, "lastUpdated");
        Need(8, "token");
        Need(1, "prerelease");
        Need(Sha1Size, "sha1");
        Need(4, "type");
        Need(4, "parent");
        Need(1, "exfgls");
        Need(4, "additionalContentCount");
        uint additionalCount = ReadU32(bytes, pos - 4, path);
        if (additionalCount > (uint)((end - pos) / 4))
        {
            throw new SteamDataException(
                $"appid {appId} 的 v42 additionalContentCount 异常（{additionalCount}）：{path}");
        }

        Need((int)additionalCount * 4, "additionalContent");
        Need(4, "releaseState");
        Need(4, "releaseStateOverride");
        Need(4, "releaseStateSteamChina");
        Need(1, "overrideInverse");
        // overrideCountries：零结尾字符串，必须落在 summary 区间内。
        int nul = Array.IndexOf(bytes, (byte)0, pos, end - pos);
        if (nul < 0)
        {
            throw new SteamDataException(
                $"appid {appId} 的 v42 overrideCountries 未以零结尾：{path}");
        }
    }

    // ---------- 二进制 KV ----------

    private sealed class KvEntry
    {
        public required string Key { get; init; }
        public required byte Type { get; init; }
        public string? StringValue { get; set; }
        public long NumberValue { get; set; }
        public List<KvEntry>? Children { get; set; }
        public int ValueStart { get; set; } = -1;
        public int ValueEnd { get; set; } = -1;
    }

    private static void FillNameAndType(
        byte[] bytes, int kvStart, int kvEnd, IReadOnlyList<string>? stringTable, Record record, string path)
    {
        int pos = kvStart;
        KvEntry root = ReadKvEntry(bytes, ref pos, kvEnd, stringTable, depth: 0, record.AppId, path);
        // 根条目之后允许尾随 0x08（部分写出方会多写结束标记），其余字节视为损坏。
        for (int i = pos; i < kvEnd; i++)
        {
            if (bytes[i] != 0x08)
            {
                throw new SteamDataException(
                    $"appid {record.AppId} 的 binary KV 根条目后有未预期字节 0x{bytes[i]:X2}（偏移 {i}）：{path}");
            }
        }

        if (root.Type != 0x00 || !string.Equals(root.Key, "appinfo", StringComparison.OrdinalIgnoreCase))
        {
            throw new SteamDataException(
                $"appid {record.AppId} 的 binary KV 根条目不是 appinfo map（key=\"{root.Key}\"，type=0x{root.Type:X2}）：{path}");
        }

        KvEntry? common = root.Children?.FirstOrDefault(
            child => child.Type == 0x00 && string.Equals(child.Key, "common", StringComparison.OrdinalIgnoreCase));
        if (common?.Children is null)
        {
            return;
        }

        KvEntry? name = common.Children.FirstOrDefault(
            child => string.Equals(child.Key, "name", StringComparison.OrdinalIgnoreCase));
        if (name is { Type: 0x01 })
        {
            record.Name = name.StringValue;
            record.NameValueStart = name.ValueStart;
            record.NameValueEnd = name.ValueEnd;
            record.NameValueRanges.Add((name.ValueStart, name.ValueEnd));
        }

        // common/name_localized/{schinese,tchinese,english,...}：Steam 界面按界面语言
        // 优先显示本地化名，官方名常为中英混排（如「冰与火之舞 A Dance of Fire and Ice」），
        // 只改 common/name 时会被它盖过。改名须同步替换全部语言值；
        // 读取时以 schinese（其次 tchinese）为当前显示名。
        KvEntry? localized = common.Children.FirstOrDefault(
            child => child.Type == 0x00
                && string.Equals(child.Key, "name_localized", StringComparison.OrdinalIgnoreCase));
        if (localized?.Children is not null)
        {
            string? simplified = null;
            string? traditional = null;
            foreach (KvEntry lang in localized.Children)
            {
                if (lang.Type != 0x01 || lang.ValueStart < 0)
                {
                    continue;
                }

                record.NameValueRanges.Add((lang.ValueStart, lang.ValueEnd));
                if (string.Equals(lang.Key, "schinese", StringComparison.OrdinalIgnoreCase))
                {
                    simplified = lang.StringValue;
                }
                else if (string.Equals(lang.Key, "tchinese", StringComparison.OrdinalIgnoreCase))
                {
                    traditional = lang.StringValue;
                }
            }

            record.LocalizedName = simplified ?? traditional;
        }

        KvEntry? type = common.Children.FirstOrDefault(
            child => string.Equals(child.Key, "type", StringComparison.OrdinalIgnoreCase));
        if (type is { Type: 0x01 })
        {
            record.Type = type.StringValue;
        }

        // common/parent：DLC 等附加内容指向父游戏（字符串或 int 两种写出形态都见过）。
        KvEntry? parent = common.Children.FirstOrDefault(
            child => string.Equals(child.Key, "parent", StringComparison.OrdinalIgnoreCase));
        if (parent is { Type: 0x01 }
            && uint.TryParse(parent.StringValue, out uint parentId))
        {
            record.ParentAppId = parentId;
        }
        else if (parent is { Type: 0x02 } && parent.NumberValue > 0)
        {
            record.ParentAppId = (uint)parent.NumberValue;
        }
    }

    private static KvEntry ReadKvEntry(
        byte[] bytes, ref int pos, int end, IReadOnlyList<string>? stringTable, int depth, uint appId, string path)
    {
        if (depth > MaxKvDepth)
        {
            throw new SteamDataException($"appid {appId} 的 binary KV 嵌套深度超过上限 {MaxKvDepth}：{path}");
        }

        EnsureRange(bytes, pos, 1, end, path, $"appid {appId} binary KV 条目类型");
        byte type = bytes[pos++];
        if (type == 0x08)
        {
            throw new SteamDataException($"appid {appId} 的 binary KV 在预期条目处遇到结束标记：{path}");
        }

        string key = ReadKvKey(bytes, ref pos, end, stringTable, appId, path);
        var entry = new KvEntry { Key = key, Type = type };

        switch (type)
        {
            case 0x00: // map
                entry.Children = new List<KvEntry>();
                while (true)
                {
                    EnsureRange(bytes, pos, 1, end, path, $"appid {appId} binary KV map 子条目");
                    if (bytes[pos] == 0x08)
                    {
                        pos++;
                        break;
                    }

                    entry.Children.Add(ReadKvEntry(bytes, ref pos, end, stringTable, depth + 1, appId, path));
                }

                break;
            case 0x01: // string
                entry.ValueStart = pos;
                entry.StringValue = ReadCStringLenient(bytes, ref pos, end, appId, path, out int valueEnd);
                entry.ValueEnd = valueEnd;
                break;
            case 0x02: // int32
                EnsureRange(bytes, pos, 4, end, path, $"appid {appId} binary KV int32");
                entry.NumberValue = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos, 4));
                pos += 4;
                break;
            case 0x03: // float32
            case 0x04: // pointer
            case 0x06: // color
                SkipBytes(ref pos, end, 4, appId, path);
                break;
            case 0x05: // wstring UTF-16LE 零结尾
                SkipWString(bytes, ref pos, end, appId, path);
                break;
            case 0x07: // uint64
            case 0x0A: // int64
                SkipBytes(ref pos, end, 8, appId, path);
                break;
            default:
                throw new SteamDataException(
                    $"appid {appId} 的 binary KV 出现未知类型 0x{type:X2}（key=\"{key}\"，偏移 {pos}）：{path}");
        }

        return entry;
    }

    private static string ReadKvKey(
        byte[] bytes, ref int pos, int end, IReadOnlyList<string>? stringTable, uint appId, string path)
    {
        if (stringTable is null)
        {
            return ReadCStringStrict(bytes, ref pos, end, path, $"appid {appId} binary KV key");
        }

        EnsureRange(bytes, pos, 4, end, path, $"appid {appId} binary KV key 索引");
        int index = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos, 4));
        pos += 4;
        if (index < 0 || index >= stringTable.Count)
        {
            throw new SteamDataException(
                $"appid {appId} 的 binary KV key 索引越界（{index}，string table 共 {stringTable.Count} 条）：{path}");
        }

        return stringTable[index];
    }

    private static void SkipBytes(ref int pos, int end, int count, uint appId, string path)
    {
        if (pos > end - count)
        {
            throw new SteamDataException($"appid {appId} 的 binary KV 数值字段截断（偏移 {pos}）：{path}");
        }

        pos += count;
    }

    private static void SkipWString(byte[] bytes, ref int pos, int end, uint appId, string path)
    {
        while (true)
        {
            if (pos > end - 2)
            {
                throw new SteamDataException($"appid {appId} 的 binary KV wstring 未闭合：{path}");
            }

            ushort unit = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
            pos += 2;
            if (unit == 0)
            {
                return;
            }
        }
    }

    // ---------- 重建 ----------

    private static byte[] BuildSingleFile(ParsedFile parsed, Dictionary<Record, byte[]> targets)
    {
        byte[] bytes = parsed.Bytes;
        long totalDelta = 0;
        foreach ((Record record, byte[] nameBytes) in targets)
        {
            foreach ((int start, int end) in record.NameValueRanges)
            {
                totalDelta += nameBytes.Length - (end - start);
            }
        }

        using var output = new MemoryStream(bytes.Length + (int)Math.Max(0, totalDelta));
        byte[] header = bytes[..parsed.HeaderSize];
        if (parsed.Version == 41)
        {
            BinaryPrimitives.WriteInt64LittleEndian(
                header.AsSpan(8, 8), parsed.StringTableOffset + totalDelta);
        }

        output.Write(header);

        foreach (Record record in parsed.Records)
        {
            if (!targets.TryGetValue(record, out byte[]? nameBytes))
            {
                output.Write(bytes, record.RecordStart, record.KvEnd - record.RecordStart);
                continue;
            }

            byte[] newKv = SpliceAll(bytes, record.KvStart, record.KvEnd, record.NameValueRanges, nameBytes);
            byte[] prefix = bytes[record.RecordStart..record.KvStart];
            long newSize = (long)record.RecordSize + (newKv.Length - (record.KvEnd - record.KvStart));
            if (newSize <= 0 || newSize > uint.MaxValue)
            {
                throw new SteamDataException($"appid {record.AppId} 改名后记录 size 溢出。");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                prefix.AsSpan(record.SizeFieldPos - record.RecordStart, 4), (uint)newSize);
            if (record.BinarySha1Pos >= 0)
            {
                byte[] sha1 = SHA1.HashData(newKv);
                sha1.CopyTo(prefix.AsSpan(record.BinarySha1Pos - record.RecordStart, Sha1Size));
            }

            output.Write(prefix);
            output.Write(newKv);
        }

        // 结束标记及其后内容（v41 含 string table）原样保留。
        output.Write(bytes, parsed.TerminatorPos, bytes.Length - parsed.TerminatorPos);
        return output.ToArray();
    }

    private static byte[] BuildV42(ParsedFile parsed, Dictionary<Record, byte[]> targets)
    {
        byte[] bytes = parsed.Bytes;
        byte[] indexBytes = bytes[parsed.IndexStart..(parsed.IndexStart + parsed.IndexSize)];
        byte[] stringTableBytes = bytes[parsed.StringTableStart..(parsed.StringTableStart + parsed.StringTableSize)];

        // 按数据区偏移排序重建 data 区，保留条目间空隙与尾部字节，逐条修正 offset。
        var sorted = parsed.Records.OrderBy(r => r.DataOffset).ToList();
        using var dataOutput = new MemoryStream(parsed.DataSize);
        long cursor = 0;
        foreach (Record record in sorted)
        {
            if (record.DataOffset < cursor)
            {
                throw new SteamDataException($"appid {record.AppId} 的 v42 数据区间与前一条目重叠。");
            }

            int gap = (int)(record.DataOffset - cursor);
            if (gap > 0)
            {
                dataOutput.Write(bytes, parsed.DataStart + (int)cursor, gap);
            }

            long newOffset = dataOutput.Length;
            int entryStart = parsed.DataStart + (int)record.DataOffset;
            int entryEnd = entryStart + (int)record.DataSize;
            byte[] entryBytes;
            if (targets.TryGetValue(record, out byte[]? nameBytes))
            {
                entryBytes = SpliceAll(bytes, entryStart, entryEnd, record.NameValueRanges, nameBytes);
                byte[] sha1 = SHA1.HashData(entryBytes.AsSpan(Sha1Size));
                sha1.CopyTo(entryBytes.AsSpan(0, Sha1Size));
            }
            else
            {
                entryBytes = bytes[entryStart..entryEnd];
            }

            if (newOffset > uint.MaxValue)
            {
                throw new SteamDataException($"appid {record.AppId} 改名后 v42 数据区间溢出。");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                indexBytes.AsSpan(record.IndexDataOffsetFieldPos - parsed.IndexStart, 4), (uint)newOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(
                indexBytes.AsSpan(record.IndexDataSizeFieldPos - parsed.IndexStart, 4), (uint)entryBytes.Length);

            dataOutput.Write(entryBytes);
            cursor = (long)record.DataOffset + record.DataSize;
        }

        if (cursor < parsed.DataSize)
        {
            dataOutput.Write(bytes, parsed.DataStart + (int)cursor, parsed.DataSize - (int)cursor);
        }

        byte[] newData = dataOutput.ToArray();
        byte[] header = bytes[..V42HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32, 4), (uint)newData.Length);
        uint indexCrc = Crc32.Compute(indexBytes, stringTableBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36, 4), indexCrc);
        uint headerCrc = Crc32.Compute(header.AsSpan(0, 40));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40, 4), headerCrc);

        using var output = new MemoryStream(V42HeaderSize + indexBytes.Length + stringTableBytes.Length + newData.Length);
        output.Write(header);
        output.Write(indexBytes);
        output.Write(stringTableBytes);
        output.Write(newData);
        return output.ToArray();
    }

    /// <summary>
    /// 取 bytes[rangeStart..rangeEnd] 并把其中全部名称值区间换成 replacement
    /// （common/name + name_localized 各语言）。区间须互不重叠，按起点排序拼接。
    /// </summary>
    private static byte[] SpliceAll(
        byte[] bytes, int rangeStart, int rangeEnd,
        List<(int Start, int End)> ranges, byte[] replacement)
    {
        var sorted = ranges.OrderBy(range => range.Start).ToList();
        int newLength = rangeEnd - rangeStart;
        foreach ((int start, int end) in sorted)
        {
            newLength += replacement.Length - (end - start);
        }

        var result = new byte[newLength];
        int src = rangeStart;
        int dst = 0;
        foreach ((int start, int end) in sorted)
        {
            if (start < src || end < start || end > rangeEnd)
            {
                throw new SteamDataException("appinfo 名称值区间重叠或越界，无法改名。");
            }

            bytes.AsSpan(src, start - src).CopyTo(result.AsSpan(dst));
            dst += start - src;
            replacement.CopyTo(result.AsSpan(dst));
            dst += replacement.Length;
            src = end;
        }

        bytes.AsSpan(src, rangeEnd - src).CopyTo(result.AsSpan(dst));
        return result;
    }

    // ---------- 基础读取 ----------

    private static uint ReadU32(byte[] bytes, int pos, string path)
    {
        EnsureRange(bytes, pos, 4, path, "uint32 字段");
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos, 4));
    }

    private static void EnsureRange(byte[] bytes, int pos, int count, string path, string what) =>
        EnsureRange(bytes, pos, count, bytes.Length, path, what);

    private static void EnsureRange(byte[] bytes, int pos, int count, int end, string path, string what)
    {
        if (pos < 0 || count < 0 || pos > end - count || end > bytes.Length)
        {
            throw new SteamDataException(
                $"appinfo 文件截断或偏移越界（{what}，偏移 {pos}，需 {count} 字节，界限 {end}）：{path}");
        }
    }

    private static void EnsureTrailingZeros(byte[] bytes, int from, string path, string what) =>
        EnsureTrailingZeros(bytes, from, bytes.Length, path, what);

    private static void EnsureTrailingZeros(byte[] bytes, int from, int end, string path, string what)
    {
        for (int i = from; i < end; i++)
        {
            if (bytes[i] != 0)
            {
                throw new SteamDataException($"appinfo {what}存在未预期字节 0x{bytes[i]:X2}（偏移 {i}）：{path}");
            }
        }
    }

    private static string ReadCStringStrict(byte[] bytes, ref int pos, int end, string path, string what)
    {
        int start = pos;
        int nul = FindNul(bytes, pos, end);
        if (nul < 0)
        {
            throw new SteamDataException($"appinfo {what} 未以零结尾（偏移 {start}）：{path}");
        }

        pos = nul + 1;
        try
        {
            return StrictUtf8.GetString(bytes, start, nul - start);
        }
        catch (DecoderFallbackException ex)
        {
            throw new SteamDataException($"appinfo {what} 不是合法 UTF-8（偏移 {start}）：{path}", ex);
        }
    }

    private static string ReadCStringLenient(
        byte[] bytes, ref int pos, int end, uint appId, string path, out int valueEnd)
    {
        int start = pos;
        int nul = FindNul(bytes, pos, end);
        if (nul < 0)
        {
            throw new SteamDataException($"appid {appId} 的 binary KV 字符串未以零结尾（偏移 {start}）：{path}");
        }

        valueEnd = nul;
        pos = nul + 1;
        // 值字符串用替换式解码：个别非 UTF-8 字节不让整文件读取失败；改名时该区间会被整体替换。
        return LenientUtf8.GetString(bytes, start, nul - start);
    }

    private static int FindNul(byte[] bytes, int pos, int end)
    {
        if (pos < 0 || pos >= end)
        {
            return -1;
        }

        int index = Array.IndexOf(bytes, (byte)0, pos, end - pos);
        return index;
    }
}
