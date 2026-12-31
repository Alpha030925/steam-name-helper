using System.Text;

namespace SteamNameHelper.Core;

/// <summary>文本 KeyValues（VDF/ACF）解析与 appmanifest 读写。</summary>
public static class TextVdf
{
    /// <summary>嵌套深度上限，防恶意/损坏输入导致栈溢出。</summary>
    public const int MaxDepth = 100;

    /// <summary>KeyValues 节点：要么是带 Value 的叶节点，要么是带 Children 的块节点。</summary>
    public sealed class KvNode
    {
        public KvNode(string key, string? value, IReadOnlyList<KvNode>? children = null)
        {
            Key = key;
            Value = value;
            Children = children ?? Array.Empty<KvNode>();
        }

        public string Key { get; }

        /// <summary>叶节点的值；块节点为 null。</summary>
        public string? Value { get; }

        public IReadOnlyList<KvNode> Children { get; }

        /// <summary>值 token 在原文中的起始偏移（含引号），无值时为 -1。供原地替换使用。</summary>
        internal int ValueTokenStart { get; set; } = -1;

        /// <summary>值 token 在原文中的结束偏移（不含），无值时为 -1。</summary>
        internal int ValueTokenEnd { get; set; } = -1;

        /// <summary>按 key 查找首个子节点（大小写不敏感）。</summary>
        public KvNode? Find(string key)
        {
            foreach (KvNode child in Children)
            {
                if (string.Equals(child.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return child;
                }
            }

            return null;
        }

        /// <summary>取子节点的字符串值（大小写不敏感，取首个）；不存在或为块节点时返回 null。</summary>
        public string? GetString(string key) => Find(key)?.Value;
    }

    /// <summary>
    /// 解析文本 KeyValues。支持引号字符串（\\ 与 \" 转义）、无引号 token、// 注释与嵌套块。
    /// 返回 Key 为空字符串的根节点。损坏输入抛 <see cref="SteamDataException"/> 并带位置信息。
    /// </summary>
    public static KvNode Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parser = new Parser(text);
        List<KvNode> children = parser.ParseNodes(depth: 0, topLevel: true);
        return new KvNode(string.Empty, null, children);
    }

    /// <summary>取 appmanifest 的 AppState/name；缺失返回 null，文本损坏抛错。</summary>
    public static string? GetAppManifestName(string text)
    {
        KvNode root = Parse(text);
        return root.Find("AppState")?.GetString("name");
    }

    /// <summary>取 appmanifest 的 AppState/appid；缺失或非正整数返回 null，文本损坏抛错。</summary>
    public static uint? GetAppManifestAppId(string text)
    {
        KvNode root = Parse(text);
        string? raw = root.Find("AppState")?.GetString("appid");
        if (raw is not null && uint.TryParse(raw.Trim(), out uint appId) && appId > 0)
        {
            return appId;
        }

        return null;
    }

    /// <summary>
    /// 只替换 AppState 下 name 的值 token，其余文本原样保留。
    /// newName 做 \\ 与 \" 转义；含控制字符/换行或找不到 name 时抛 <see cref="SteamDataException"/>。
    /// </summary>
    public static string ReplaceAppManifestName(string text, string newName)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(newName);
        foreach (char c in newName)
        {
            if (char.IsControl(c))
            {
                throw new SteamDataException($"新名称包含控制字符 U+{(int)c:X4}，拒绝写入。");
            }
        }

        KvNode root = Parse(text);
        KvNode? nameNode = root.Find("AppState")?.Find("name");
        if (nameNode is null || nameNode.Value is null || nameNode.ValueTokenStart < 0)
        {
            throw new SteamDataException("appmanifest 中找不到 AppState/name，无法改名。");
        }

        string escaped = newName.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return text[..nameNode.ValueTokenStart]
            + "\"" + escaped + "\""
            + text[nameNode.ValueTokenEnd..];
    }

    private sealed class Parser
    {
        private readonly string _text;
        private int _pos;

        public Parser(string text)
        {
            _text = text;
            // 跳过 BOM。
            if (_text.Length > 0 && _text[0] == '\uFEFF')
            {
                _pos = 1;
            }
        }

        public List<KvNode> ParseNodes(int depth, bool topLevel)
        {
            var nodes = new List<KvNode>();
            while (true)
            {
                SkipWhitespaceAndComments();
                if (_pos >= _text.Length)
                {
                    if (!topLevel)
                    {
                        throw Error("大括号未闭合，文件提前结束");
                    }

                    return nodes;
                }

                if (_text[_pos] == '}')
                {
                    if (topLevel)
                    {
                        throw Error("出现多余的 '}'");
                    }

                    _pos++;
                    return nodes;
                }

                nodes.Add(ParseNode(depth));
            }
        }

        private KvNode ParseNode(int depth)
        {
            string key = ReadToken(out _, out _);
            SkipWhitespaceAndComments();
            if (_pos >= _text.Length)
            {
                throw Error($"key \"{key}\" 后缺少值或块");
            }

            if (_text[_pos] == '{')
            {
                if (depth + 1 > MaxDepth)
                {
                    throw Error($"嵌套深度超过上限 {MaxDepth}");
                }

                _pos++;
                List<KvNode> children = ParseNodes(depth + 1, topLevel: false);
                return new KvNode(key, null, children);
            }

            if (_text[_pos] == '}')
            {
                throw Error($"key \"{key}\" 后缺少值");
            }

            string value = ReadToken(out int tokenStart, out int tokenEnd);
            return new KvNode(key, value)
            {
                ValueTokenStart = tokenStart,
                ValueTokenEnd = tokenEnd,
            };
        }

        private string ReadToken(out int tokenStart, out int tokenEnd)
        {
            SkipWhitespaceAndComments();
            if (_pos >= _text.Length)
            {
                throw Error("预期 token，但文件已结束");
            }

            tokenStart = _pos;
            if (_text[_pos] == '"')
            {
                _pos++;
                var builder = new StringBuilder();
                while (true)
                {
                    if (_pos >= _text.Length)
                    {
                        throw Error("引号字符串未闭合");
                    }

                    char c = _text[_pos++];
                    if (c == '"')
                    {
                        break;
                    }

                    if (c == '\\' && _pos < _text.Length)
                    {
                        char escaped = _text[_pos++];
                        switch (escaped)
                        {
                            case '\\':
                                builder.Append('\\');
                                break;
                            case '"':
                                builder.Append('"');
                                break;
                            case 'n':
                                builder.Append('\n');
                                break;
                            case 't':
                                builder.Append('\t');
                                break;
                            case 'r':
                                builder.Append('\r');
                                break;
                            default:
                                // 未知转义保留反斜杠，避免破坏单反斜杠写法的 Windows 路径。
                                builder.Append('\\').Append(escaped);
                                break;
                        }
                    }
                    else
                    {
                        builder.Append(c);
                    }
                }

                tokenEnd = _pos;
                return builder.ToString();
            }

            if (_text[_pos] is '{' or '}')
            {
                throw Error($"预期 token，但遇到 '{_text[_pos]}'");
            }

            int start = _pos;
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (char.IsWhiteSpace(c) || c is '{' or '}' or '"')
                {
                    break;
                }

                _pos++;
            }

            tokenEnd = _pos;
            return _text[start.._pos];
        }

        private void SkipWhitespaceAndComments()
        {
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (char.IsWhiteSpace(c))
                {
                    _pos++;
                    continue;
                }

                if (c == '/' && _pos + 1 < _text.Length && _text[_pos + 1] == '/')
                {
                    while (_pos < _text.Length && _text[_pos] != '\n')
                    {
                        _pos++;
                    }

                    continue;
                }

                break;
            }
        }

        private SteamDataException Error(string message)
        {
            int line = 1;
            int column = 1;
            for (int i = 0; i < _pos && i < _text.Length; i++)
            {
                if (_text[i] == '\n')
                {
                    line++;
                    column = 1;
                }
                else
                {
                    column++;
                }
            }

            return new SteamDataException($"VDF 解析失败（第 {line} 行第 {column} 列，偏移 {_pos}）：{message}。");
        }
    }
}
