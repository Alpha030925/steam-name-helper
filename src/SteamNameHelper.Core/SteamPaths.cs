using SteamNameHelper.Core.Internal;

namespace SteamNameHelper.Core;

/// <summary>Steam 目录布局：库列表、appinfo 文件定位、根目录有效性判断。</summary>
public static class SteamPaths
{
    /// <summary>
    /// 解析 steamapps/libraryfolders.vdf 得到全部库路径。
    /// 支持新格式 "libraryfolders"{"0"{"path" "..."}} 与旧格式 "1" "D:\\..."。
    /// 结果含 steamRoot 本身在首位、去重（大小写不敏感）、路径规范化
    /// （Windows 形态统一反斜杠，POSIX 路径原样保留）。
    /// libraryfolders.vdf 不存在时仅返回 steamRoot；存在但损坏时抛 <see cref="SteamDataException"/>。
    /// </summary>
    public static IReadOnlyList<string> GetLibraryPaths(string steamRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(steamRoot);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string normalized = PathUtil.Normalize(path);
            if (normalized.Length > 0 && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        Add(steamRoot);

        string libraryFoldersPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(libraryFoldersPath))
        {
            return result;
        }

        string text;
        try
        {
            text = File.ReadAllText(libraryFoldersPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"读取 libraryfolders.vdf 失败：{libraryFoldersPath}（{ex.Message}）", ex);
        }

        TextVdf.KvNode root = TextVdf.Parse(text);
        TextVdf.KvNode? folders = root.Find("libraryfolders");
        if (folders is null)
        {
            // 容忍无外层包裹的写法：顶层直接是编号条目。
            folders = root;
        }

        foreach (TextVdf.KvNode child in folders.Children)
        {
            if (child.Value is not null)
            {
                // 旧格式：编号 key 直接对应路径字符串；非编号 key（如 TimeNextStatsReport）忽略。
                if (IsAllDigits(child.Key))
                {
                    Add(child.Value);
                }
            }
            else
            {
                // 新格式：编号块内含 path。
                Add(child.GetString("path"));
            }
        }

        return result;
    }

    /// <summary>appcache/appinfo.vdf 存在则返回其路径，否则 null。</summary>
    public static string? FindAppInfoFile(string steamRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(steamRoot);
        string path = Path.Combine(steamRoot, "appcache", "appinfo.vdf");
        return File.Exists(path) ? path : null;
    }

    /// <summary>appcache/appinfo/appinfo_*.vdf 分片文件，排序返回；目录不存在返回空。</summary>
    public static IReadOnlyList<string> FindAppInfoShardFiles(string steamRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(steamRoot);
        string directory = Path.Combine(steamRoot, "appcache", "appinfo");
        if (!Directory.Exists(directory))
        {
            return Array.Empty<string>();
        }

        string[] files = Directory.GetFiles(directory, "appinfo_*.vdf");
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        return files;
    }

    /// <summary>目录存在且含 steamapps 子目录或 steam.exe（任一即可）。</summary>
    public static bool IsValidSteamRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        return Directory.Exists(Path.Combine(path, "steamapps"))
            || File.Exists(Path.Combine(path, "steam.exe"));
    }

    private static bool IsAllDigits(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
