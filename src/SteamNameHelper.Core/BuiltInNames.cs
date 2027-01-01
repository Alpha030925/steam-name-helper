using System.Reflection;
using System.Text.Json;

namespace SteamNameHelper.Core;

/// <summary>
/// 内置中文名词表，从嵌入资源 Data/names.json 加载（JSON 数组 [{appId, english, chinese}]）。
/// 首次访问时惰性加载并缓存；加载失败抛 <see cref="SteamDataException"/> 并说明原因。
/// 重复 appId 以首条为准。
/// </summary>
public static class BuiltInNames
{
    private const string ResourceName = "SteamNameHelper.Core.Data.names.json";

    private sealed class Table
    {
        public required IReadOnlyList<BuiltInName> All { get; init; }
        public required IReadOnlyDictionary<uint, BuiltInName> ByAppId { get; init; }
    }

    private static readonly Lazy<Table> LazyTable = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>全部词表条目，按 AppId 升序。</summary>
    public static IReadOnlyList<BuiltInName> All => LazyTable.Value.All;

    public static int Count => LazyTable.Value.All.Count;

    public static bool TryGet(uint appId, out BuiltInName name)
    {
        if (LazyTable.Value.ByAppId.TryGetValue(appId, out BuiltInName? found))
        {
            name = found;
            return true;
        }

        name = null!;
        return false;
    }

    private static Table Load()
    {
        Assembly assembly = typeof(BuiltInNames).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            throw new SteamDataException(
                $"内置词表嵌入资源缺失（{ResourceName}），程序集构建不完整。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(stream);
        }
        catch (JsonException ex)
        {
            throw new SteamDataException($"内置词表 names.json 不是合法 JSON：{ex.Message}", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new SteamDataException("内置词表 names.json 根节点应为数组。");
            }

            var byAppId = new Dictionary<uint, BuiltInName>();
            int index = 0;
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                BuiltInName entry = ParseEntry(element, index);
                // 重复 appId 以首条为准，不崩。
                byAppId.TryAdd(entry.AppId, entry);
                index++;
            }

            var all = byAppId.Values.OrderBy(entry => entry.AppId).ToList();
            return new Table { All = all, ByAppId = byAppId };
        }
    }

    private static BuiltInName ParseEntry(JsonElement element, int index)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new SteamDataException($"内置词表第 {index} 条不是对象。");
        }

        uint? appId = null;
        string? english = null;
        string? chinese = null;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.NameEquals("appId"))
            {
                if (property.Value.ValueKind == JsonValueKind.Number
                    && property.Value.TryGetUInt32(out uint parsed)
                    && parsed > 0)
                {
                    appId = parsed;
                }
            }
            else if (property.NameEquals("english"))
            {
                english = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
            }
            else if (property.NameEquals("chinese"))
            {
                chinese = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
            }
        }

        if (appId is null || string.IsNullOrWhiteSpace(english) || string.IsNullOrWhiteSpace(chinese))
        {
            throw new SteamDataException(
                $"内置词表第 {index} 条字段不完整（需要正整数 appId、非空 english 与 chinese）。");
        }

        // 加载时再过一遍全中文化清洗：词表文件即使混入中英混排/特殊符号，
        // 显示与写入 Steam 的也始终是纯中文名。清洗后无汉字视为词表损坏。
        string cleaned = NameCleaner.CleanChinese(chinese.Trim());
        if (!NameCleaner.HasCjk(cleaned))
        {
            throw new SteamDataException(
                $"内置词表第 {index} 条中文名全中文化后无汉字（{chinese}）。");
        }

        return new BuiltInName(appId.Value, english.Trim(), cleaned);
    }
}
