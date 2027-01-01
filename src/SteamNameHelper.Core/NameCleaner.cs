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

    [GeneratedRegex(@"(?<=\d),(?=\d{3}(?!\d))")]
    private static partial Regex ThousandsCommaRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])3D(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex ThreeDRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])2D(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex TwoDRegex();

    [GeneratedRegex(@"(?<=[\u4e00-\u9fff]) (?=[\u4e00-\u9fff])")]
    private static partial Regex CjkSpaceRegex();

    // 日文汉字变体转简体（与 refresh_names.py 的 _JAPANESE_KANJI 保持一致）。
    private static readonly Dictionary<char, char> JapaneseKanji = new()
    {
        ['竜'] = '龙', ['満'] = '满', ['伝'] = '传', ['弾'] = '弹', ['囲'] = '围',
        ['変'] = '变', ['黒'] = '黑', ['姫'] = '姬', ['剣'] = '剑', ['霊'] = '灵',
        ['辺'] = '边', ['続'] = '续', ['酔'] = '醉', ['標'] = '标', ['鍛'] = '锻',
        ['礎'] = '础', ['楯'] = '盾', ['枠'] = '框', ['組'] = '组', ['営'] = '营',
        ['絵'] = '绘', ['気'] = '气', ['発'] = '发', ['県'] = '县', ['桜'] = '樱',
        ['沢'] = '泽', ['広'] = '广', ['応'] = '应', ['対'] = '对', ['戦'] = '战',
        ['単'] = '单', ['売'] = '卖', ['読'] = '读', ['書'] = '书', ['帰'] = '归',
        ['実'] = '实', ['碁'] = '棋', ['謎'] = '谜', ['雛'] = '雏', ['蟲'] = '虫',
        ['島'] = '岛', ['円'] = '圆', ['駅'] = '驿', ['関'] = '关', ['開'] = '开',
        ['閉'] = '闭', ['間'] = '间', ['聞'] = '闻', ['声'] = '声', ['楽'] = '乐',
        ['薬'] = '药', ['医'] = '医', ['圧'] = '压', ['塩'] = '盐',
    };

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
            char half = ch is >= '\uff01' and <= '\uff5e' ? (char)(ch - 0xFEE0) : ch;
            normalized.Append(JapaneseKanji.GetValueOrDefault(half, half));
        }

        string result = normalized.ToString()
            .Replace(":", "：")
            .Replace("!", "！")
            .Replace("?", "？");
        // 千分位逗号不是分隔符（战锤40,000），先去掉避免洗成「40 000」；
        // 3D/2D 是维度不是系列号，转中文避免洗成数字头（3D找茬→三维找茬）。
        result = ThousandsCommaRegex().Replace(result, "");
        result = ThreeDRegex().Replace(result, "三维");
        result = TwoDRegex().Replace(result, "二维");
        result = RomanRegex().Replace(result, match => Roman[match.Value].ToString());

        var kept = new StringBuilder(result.Length);
        foreach (char ch in result)
        {
            bool keep = ch is >= '\u4e00' and <= '\u9fff'
                || ch is >= '0' and <= '9'
                || ch is '：' or '！' or '？' or '、' or '，' or '。' or ' ';
            kept.Append(keep ? ch : ' ');
        }

        result = SpacesRegex().Replace(kept.ToString(), " ").Trim();
        // 汉字间空格多为假名/符号被删后的残留（真 三国无双→真三国无双）；
        // 英文主名带走后剩下的重复数字头去掉（SiNKR 2 / 冰钩 2→冰钩 2）。
        result = CjkSpaceRegex().Replace(result, "");
        result = RemoveDuplicateDigitHead(result);
        result = ColonRegex().Replace(result, "：");
        result = MultiColonRegex().Replace(result, "：");
        return result.Trim(' ', '：', '！', '？', '、', '，', '。');
    }

    // .NET 正则前瞻内反向引用不可靠，手动判断：数字头在后文以独立数字重复出现则去掉。
    private static string RemoveDuplicateDigitHead(string value)
    {
        int i = 0;
        while (i < value.Length && char.IsAsciiDigit(value[i]))
        {
            i++;
        }

        if (i == 0 || i >= value.Length || value[i] != ' ')
        {
            return value;
        }

        string head = value[..i];
        string rest = value[(i + 1)..];
        for (int j = 0; j + head.Length <= rest.Length; j++)
        {
            if (rest.AsSpan(j, head.Length).SequenceEqual(head)
                && j > 0 && rest[j - 1] is ' ' or '：'
                && (j + head.Length == rest.Length || rest[j + head.Length] is ' ' or '：'))
            {
                return rest;
            }
        }

        return value;
    }

    /// <summary>清洗后是否仍含汉字（无汉字条目不入词表）。</summary>
    public static bool HasCjk(string name) =>
        name.Any(ch => ch is >= '\u4e00' and <= '\u9fff');
}
