namespace SteamNameHelper.Core;

/// <summary>
/// 中文名解析：优先级 自定义 &gt; 内置词表。空字符串视为无。
/// </summary>
public sealed class NameResolver
{
    private readonly IReadOnlyDictionary<uint, string> _custom;

    public NameResolver(IReadOnlyDictionary<uint, string> custom)
    {
        _custom = custom ?? throw new ArgumentNullException(nameof(custom));
    }

    /// <summary>解析某 appid 的中文名与来源；无任何来源时返回 (null, None)。</summary>
    public (string? Chinese, NameSource Source) ResolveChinese(uint appId)
    {
        if (_custom.TryGetValue(appId, out string? custom) && !string.IsNullOrWhiteSpace(custom))
        {
            return (custom.Trim(), NameSource.Custom);
        }

        if (BuiltInNames.TryGet(appId, out BuiltInName builtIn)
            && !string.IsNullOrWhiteSpace(builtIn.Chinese))
        {
            return (builtIn.Chinese.Trim(), NameSource.BuiltIn);
        }

        return (null, NameSource.None);
    }

    /// <summary>
    /// 按显示模式格式化：ChineseOnly 返回中文；Bilingual 时返回「中文 (English)」，
    /// 括号内只保留英文原名（词表英文名混入的中文/日文等先剔除）；提取不到英文、
    /// 或中文已包含英文时只返回中文。
    /// </summary>
    public static string FormatDisplayName(string chinese, string? english, DisplayMode mode)
        => FormatDisplayName(chinese, english, mode, ChineseScript.Simplified);

    /// <summary>同上，另按脚本转换中文部分（繁体模式逐字转繁体，括号内英文不受影响）。</summary>
    public static string FormatDisplayName(
        string chinese, string? english, DisplayMode mode, ChineseScript script)
    {
        ArgumentNullException.ThrowIfNull(chinese);
        string trimmedChinese = ChineseConverter.Convert(chinese.Trim(), script);
        if (trimmedChinese.Length == 0)
        {
            return english?.Trim() ?? string.Empty;
        }

        if (mode != DisplayMode.Bilingual || string.IsNullOrWhiteSpace(english))
        {
            return trimmedChinese;
        }

        string englishOnly = ExtractEnglishOnly(english);
        if (englishOnly.Length == 0
            || string.Equals(trimmedChinese, englishOnly, StringComparison.OrdinalIgnoreCase)
            || trimmedChinese.Contains(englishOnly, StringComparison.OrdinalIgnoreCase))
        {
            return trimmedChinese;
        }

        return $"{trimmedChinese} ({englishOnly})";
    }

    /// <summary>
    /// 从原名中只保留英文部分：剔除 CJK/假名/谚文/全角字符与 ®™ 等符号，
    /// 去掉原名自带的括号字符避免嵌套，折叠多余空格与首尾分隔符。
    /// 无英文字母时返回空字符串。
    /// </summary>
    public static string ExtractEnglishOnly(string original)
    {
        ArgumentNullException.ThrowIfNull(original);
        var builder = new System.Text.StringBuilder(original.Length);
        bool hasLetter = false;
        foreach (char c in original)
        {
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
            {
                hasLetter = true;
                builder.Append(c);
            }
            else if ((c >= '0' && c <= '9')
                || c is ' ' or '-' or '\'' or ':' or '&' or '.' or ',' or '!' or '?' or '+')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append(' ');
            }
        }

        if (!hasLetter)
        {
            return string.Empty;
        }

        string collapsed = string.Join(
            ' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Trim(' ', '-', ':', ',', '.', '&', '+');
    }

    /// <summary>是否包含 CJK 字符（U+3400–U+4DBF、U+4E00–U+9FFF、U+F900–U+FAFF）。</summary>
    public static bool ContainsCjk(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (char c in text)
        {
            if ((c >= '\u3400' && c <= '\u4DBF')
                || (c >= '\u4E00' && c <= '\u9FFF')
                || (c >= '\uF900' && c <= '\uFAFF'))
            {
                return true;
            }
        }

        return false;
    }
}
