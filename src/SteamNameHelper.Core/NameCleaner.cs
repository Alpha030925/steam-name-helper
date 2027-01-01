using System.Text;
using System.Text.RegularExpressions;

namespace SteamNameHelper.Core;

/// <summary>
/// 内置译名全中文化清洗（用户 2027-01-01 口径）：只保留汉字、阿拉伯数字（系列号）
/// 与中文标点（：！？、，。）；去除中英混排的英文部分、书名号/括号等特殊符号、
/// 日文假名。罗马数字系列号转阿拉伯数字（II→2、V→5；单个 I/X 歧义大，按字母去除）。
/// 与 tools/refresh-names/refresh_names.py 的 clean_chinese 规则保持一致，改一处须同步另一处。
/// 仅用于内置词表，用户自定义译名不清洗。
/// </summary>
public static partial class NameCleaner
{
    private static readonly Dictionary<string, int> Roman = new()
    {
        ["II"] = 2, ["III"] = 3, ["IV"] = 4, ["V"] = 5, ["VI"] = 6, ["VII"] = 7,
        ["VIII"] = 8, ["IX"] = 9, ["XI"] = 11, ["XII"] = 12, ["XIII"] = 13,
        ["XIV"] = 14, ["XV"] = 15, ["XVI"] = 16,
    };

    [GeneratedRegex(@"(?<![A-Za-z])(XVI|XIV|XIII|XII|XI|XV|IX|VIII|VII|VI|IV|III|II|V)(?![A-Za-z])")]
    private static partial Regex RomanRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"\s*：\s*")]
    private static partial Regex ColonRegex();

    [GeneratedRegex(@"：{2,}")]
    private static partial Regex MultiColonRegex();

    public static string CleanChinese(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        // 全角字母/数字转半角（女神异闻录６→女神异闻录6）。
        var normalized = new StringBuilder(name.Length);
        foreach (char ch in name)
        {
            normalized.Append(ch is >= '\uff01' and <= '\uff5e' ? (char)(ch - 0xFEE0) : ch);
        }

        string result = normalized.ToString()
            .Replace(":", "：")
            .Replace("!", "！")
            .Replace("?", "？");
        result = RomanRegex().Replace(result, match => Roman[match.Value].ToString());

        var kept = new StringBuilder(result.Length);
        foreach (char ch in result)
        {
            bool keep = ch is >= '\u4e00' and <= '\u9fff'
                || ch is >= '0' and <= '9'
                || ch is '：' or '！' or '？' or '、' or '，' or '。' or ' ';
            kept.Append(keep ? ch : ' ');
        }

        result = SpacesRegex().Replace(kept.ToString(), " ");
        result = ColonRegex().Replace(result, "：");
        result = MultiColonRegex().Replace(result, "：");
        return result.Trim(' ', '：', '！', '？', '、', '，', '。');
    }

    /// <summary>清洗后是否仍含汉字（无汉字条目不入词表）。</summary>
    public static bool HasCjk(string name) =>
        name.Any(ch => ch is >= '\u4e00' and <= '\u9fff');
}
