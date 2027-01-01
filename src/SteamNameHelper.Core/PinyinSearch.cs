using System.IO.Compression;
using System.Reflection;

namespace SteamNameHelper.Core;

/// <summary>
/// 拼音搜索：把中文名转成全拼串与首字母串，供搜索框匹配
/// （如输入 hsl 或 heishenhua 匹配「黑神话」）。
/// 映射表 Data/pinyin.txt（源文件入仓可审计，gzip 压缩版嵌入程序集，
/// 由 pypinyin 离线生成，覆盖 U+3400–U+9FFF 有读音汉字 26,712 个，
/// 多音字取最常用读音），首次使用时懒加载。
/// </summary>
public static class PinyinSearch
{
    private static readonly Lazy<IReadOnlyDictionary<char, string>> Map = new(LoadMap);

    /// <summary>映射表条数（测试与诊断用）。</summary>
    public static int Count => Map.Value.Count;

    /// <summary>
    /// 生成搜索索引串：全拼（无分隔）+ 空格 + 首字母串。
    /// 非汉字字符原样小写保留（数字、英文字母），其余符号丢弃。
    /// 例：「黑神话：悟空」→ "heishenhuawukong hshwk"。
    /// </summary>
    public static string BuildIndex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var full = new System.Text.StringBuilder(text.Length * 4);
        var initials = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (Map.Value.TryGetValue(c, out string? pinyin))
            {
                full.Append(pinyin);
                initials.Append(pinyin[0]);
            }
            else if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                full.Append(c);
                initials.Append(c);
            }
            else if (c >= 'A' && c <= 'Z')
            {
                char lower = char.ToLowerInvariant(c);
                full.Append(lower);
                initials.Append(lower);
            }
        }

        return initials.Length == 0 ? full.ToString() : $"{full} {initials}";
    }

    /// <summary>
    /// 关键词是否为纯拼音式输入（仅英文字母/数字）且能匹配该索引串。
    /// 全拼与首字母任一包含关键词即命中。
    /// </summary>
    public static bool MatchesIndex(string index, string keyword)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(keyword);
        string key = keyword.Trim().ToLowerInvariant();
        if (key.Length == 0 || key.Any(c => !((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))))
        {
            return false;
        }

        return index.Contains(key, StringComparison.Ordinal);
    }

    private static IReadOnlyDictionary<char, string> LoadMap()
    {
        var assembly = typeof(PinyinSearch).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(
            "SteamNameHelper.Core.Data.pinyin.txt.gz");
        if (stream is null)
        {
            throw new SteamDataException("内置拼音映射表缺失（嵌入资源未找到）。");
        }

        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, System.Text.Encoding.UTF8);
        var map = new Dictionary<char, string>(27000);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length >= 3 && line[1] == '\t')
            {
                map[line[0]] = line[2..];
            }
        }

        return map;
    }
}
