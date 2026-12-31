namespace SteamNameHelper.Core;

/// <summary>
/// 中文名解析：优先级 自定义 &gt; 内置词表 &gt; 商店缓存。空字符串视为无。
/// </summary>
public sealed class NameResolver
{
    private readonly IReadOnlyDictionary<uint, string> _custom;
    private readonly IReadOnlyDictionary<uint, string> _storeCache;

    public NameResolver(
        IReadOnlyDictionary<uint, string> custom,
        IReadOnlyDictionary<uint, string> storeCache)
    {
        _custom = custom ?? throw new ArgumentNullException(nameof(custom));
        _storeCache = storeCache ?? throw new ArgumentNullException(nameof(storeCache));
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

        if (_storeCache.TryGetValue(appId, out string? store) && !string.IsNullOrWhiteSpace(store))
        {
            return (store.Trim(), NameSource.Store);
        }

        return (null, NameSource.None);
    }

    /// <summary>
    /// 按显示模式格式化：ChineseOnly 返回中文；Bilingual 且英文非空、与中文不同、
    /// 中文不包含英文时返回「中文 (English)」，否则只返回中文。
    /// </summary>
    public static string FormatDisplayName(string chinese, string? english, DisplayMode mode)
    {
        ArgumentNullException.ThrowIfNull(chinese);
        string trimmedChinese = chinese.Trim();
        if (trimmedChinese.Length == 0)
        {
            return english?.Trim() ?? string.Empty;
        }

        if (mode != DisplayMode.Bilingual || string.IsNullOrWhiteSpace(english))
        {
            return trimmedChinese;
        }

        string trimmedEnglish = english.Trim();
        if (string.Equals(trimmedChinese, trimmedEnglish, StringComparison.OrdinalIgnoreCase)
            || trimmedChinese.Contains(trimmedEnglish, StringComparison.OrdinalIgnoreCase))
        {
            return trimmedChinese;
        }

        return $"{trimmedChinese} ({trimmedEnglish})";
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
