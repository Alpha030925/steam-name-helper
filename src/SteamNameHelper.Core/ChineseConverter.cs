using System.IO.Compression;

namespace SteamNameHelper.Core;

/// <summary>
/// 简体转繁体（逐字映射）：映射表 Data/s2t.txt（源文件入仓可审计，
/// gzip 压缩版嵌入程序集，由 OpenCC s2t 数据离线生成逐字表 2,743 条）。
/// 逐字转换不处理词组级异形（如「头发/髮」），游戏名场景足够；
/// 无映射字符（已是繁体、数字、英文、符号）原样保留。
/// </summary>
public static class ChineseConverter
{
    private static readonly Lazy<IReadOnlyDictionary<char, char>> Map = new(LoadMap);

    /// <summary>映射表条数（测试与诊断用）。</summary>
    public static int Count => Map.Value.Count;

    /// <summary>按显示脚本转换：简体原样返回，繁体逐字转换。</summary>
    public static string Convert(string text, ChineseScript script)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (script != ChineseScript.Traditional || text.Length == 0)
        {
            return text;
        }

        return string.Create(text.Length, text, static (span, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                span[i] = Map.Value.TryGetValue(source[i], out char traditional)
                    ? traditional
                    : source[i];
            }
        });
    }

    private static IReadOnlyDictionary<char, char> LoadMap()
    {
        var assembly = typeof(ChineseConverter).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(
            "SteamNameHelper.Core.Data.s2t.txt.gz");
        if (stream is null)
        {
            throw new SteamDataException("内置简繁映射表缺失（嵌入资源未找到）。");
        }

        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, System.Text.Encoding.UTF8);
        var map = new Dictionary<char, char>(2800);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 3 && line[1] == '\t')
            {
                map[line[0]] = line[2];
            }
        }

        return map;
    }
}
