using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SteamNameHelper.Core.Internal;

namespace SteamNameHelper.Core;

/// <summary>
/// 本地 JSON 持久化：settings.json / custom-names.json / store-cache.json / applied-state.json，
/// 均位于 baseDirectory。写入为原子写（临时文件 + Move 覆盖）。
/// 恢复策略（明确行为，非静默吞错）：读到损坏 JSON 时把坏文件改名为 &lt;name&gt;.bad-&lt;时间戳&gt;
/// 保留现场，再返回默认值，应用不因坏文件崩溃；下一次保存会写出新文件。
/// </summary>
public sealed class JsonStore
{
    public const string SettingsFileName = "settings.json";
    public const string CustomNamesFileName = "custom-names.json";
    public const string StoreCacheFileName = "store-cache.json";
    public const string AppliedStateFileName = "applied-state.json";

    /// <summary>自定义名长度上限。</summary>
    public const int MaxCustomNameLength = 200;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public JsonStore(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        BaseDirectory = Path.GetFullPath(baseDirectory);
        Directory.CreateDirectory(BaseDirectory);
    }

    public string BaseDirectory { get; }

    public AppSettings LoadSettings()
    {
        string? json = ReadFileOrNull(SettingsFileName);
        if (json is null)
        {
            return new AppSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? new AppSettings();
        }
        catch (JsonException)
        {
            QuarantineCorruptFile(SettingsFileName);
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        WriteJson(SettingsFileName, JsonSerializer.Serialize(settings, SerializerOptions));
    }

    public Dictionary<uint, string> LoadCustomNames()
    {
        string? json = ReadFileOrNull(CustomNamesFileName);
        if (json is null)
        {
            return new Dictionary<uint, string>();
        }

        try
        {
            return ParseCustomNamesJson(json);
        }
        catch (SteamDataException)
        {
            QuarantineCorruptFile(CustomNamesFileName);
            return new Dictionary<uint, string>();
        }
    }

    public void SaveCustomNames(IReadOnlyDictionary<uint, string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        WriteJson(CustomNamesFileName, SerializeCustomNames(names));
    }

    /// <summary>只返回正结果的旧 API；新代码应使用 LoadStoreCacheEntries（含负缓存与时间戳）。</summary>
    public Dictionary<uint, string> LoadStoreCache() =>
        LoadStoreCacheEntries()
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value.ChineseName))
            .ToDictionary(pair => pair.Key, pair => pair.Value.ChineseName!);

    /// <summary>
    /// 读取商店缓存条目（正结果 + 负结果 + 查询时间）。
    /// 兼容旧格式 {"730":"反恐精英 2"}：迁移为正条目（时间戳记为 Unix 纪元，
    /// 正缓存长期有效不受影响），下一次保存自动写为 v2 格式，已有缓存不失效。
    /// </summary>
    public Dictionary<uint, StoreCacheEntry> LoadStoreCacheEntries()
    {
        string? json = ReadFileOrNull(StoreCacheFileName);
        if (json is null)
        {
            return new Dictionary<uint, StoreCacheEntry>();
        }

        try
        {
            return ParseStoreCacheEntries(json);
        }
        catch (SteamDataException)
        {
            QuarantineCorruptFile(StoreCacheFileName);
            return new Dictionary<uint, StoreCacheEntry>();
        }
    }

    /// <summary>旧 API：仅以正结果覆盖保存（会丢弃负缓存）；新代码应使用 SaveStoreCacheEntries。</summary>
    public void SaveStoreCache(IReadOnlyDictionary<uint, string> cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        var now = DateTimeOffset.UtcNow;
        SaveStoreCacheEntries(cache.ToDictionary(
            pair => pair.Key, pair => new StoreCacheEntry(pair.Value, now)));
    }

    public void SaveStoreCacheEntries(IReadOnlyDictionary<uint, StoreCacheEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var sorted = new Dictionary<uint, StoreCacheEntryDto>();
        foreach (uint appId in entries.Keys.OrderBy(id => id))
        {
            StoreCacheEntry entry = entries[appId];
            if (appId == 0 || entry is null
                || (entry.ChineseName is not null && string.IsNullOrWhiteSpace(entry.ChineseName)))
            {
                throw new SteamDataException($"商店缓存条目非法（appid {appId}，名称为空或 appid 为 0）。");
            }

            sorted[appId] = new StoreCacheEntryDto(entry.ChineseName?.Trim(), entry.QueriedAtUtc);
        }

        var file = new StoreCacheFile(2, sorted);
        WriteJson(StoreCacheFileName, JsonSerializer.Serialize(file, SerializerOptions));
    }

    private sealed record StoreCacheFile(int Version, Dictionary<uint, StoreCacheEntryDto> Entries);

    private sealed record StoreCacheEntryDto(string? Name, DateTimeOffset QueriedAtUtc);

    private static Dictionary<uint, StoreCacheEntry> ParseStoreCacheEntries(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new SteamDataException($"商店缓存不是合法 JSON：{ex.Message}", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new SteamDataException("商店缓存根节点应为对象。");
            }

            bool isV2 = document.RootElement.TryGetProperty("entries", out JsonElement entriesElement)
                && entriesElement.ValueKind == JsonValueKind.Object;
            if (!isV2)
            {
                // 旧格式 {appid: 名称}：全部为正结果。
                return ParseNameDictionary(json, strict: false)
                    .ToDictionary(
                        pair => pair.Key,
                        pair => new StoreCacheEntry(pair.Value, DateTimeOffset.UnixEpoch));
            }

            var result = new Dictionary<uint, StoreCacheEntry>();
            foreach (JsonProperty property in entriesElement.EnumerateObject())
            {
                if (!TryParseAppIdKey(property.Name, out uint appId)
                    || property.Value.ValueKind != JsonValueKind.Object)
                {
                    throw new SteamDataException($"商店缓存条目 \"{property.Name}\" 格式非法。");
                }

                string? name = null;
                if (property.Value.TryGetProperty("name", out JsonElement nameElement)
                    && nameElement.ValueKind != JsonValueKind.Null)
                {
                    if (nameElement.ValueKind != JsonValueKind.String)
                    {
                        throw new SteamDataException($"商店缓存条目 \"{property.Name}\" 的 name 不是字符串。");
                    }

                    name = ValidateCacheName(property.Name, nameElement.GetString() ?? string.Empty);
                }

                if (!property.Value.TryGetProperty("queriedAtUtc", out JsonElement timeElement)
                    || timeElement.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(timeElement.GetString(), out DateTimeOffset queriedAtUtc))
                {
                    throw new SteamDataException($"商店缓存条目 \"{property.Name}\" 缺少合法的 queriedAtUtc。");
                }

                if (!result.TryAdd(appId, new StoreCacheEntry(name, queriedAtUtc)))
                {
                    throw new SteamDataException($"商店缓存条目 \"{property.Name}\" 的 appid {appId} 重复。");
                }
            }

            return result;
        }
    }

    public Dictionary<uint, AppliedRecord> LoadAppliedState()
    {
        string? json = ReadFileOrNull(AppliedStateFileName);
        if (json is null)
        {
            return new Dictionary<uint, AppliedRecord>();
        }

        try
        {
            var state = JsonSerializer.Deserialize<Dictionary<uint, AppliedRecord>>(json, SerializerOptions);
            return state ?? new Dictionary<uint, AppliedRecord>();
        }
        catch (JsonException)
        {
            QuarantineCorruptFile(AppliedStateFileName);
            return new Dictionary<uint, AppliedRecord>();
        }
    }

    public void SaveAppliedState(IReadOnlyDictionary<uint, AppliedRecord> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var sorted = new Dictionary<uint, AppliedRecord>();
        foreach (uint appId in state.Keys.OrderBy(id => id))
        {
            sorted[appId] = state[appId];
        }

        WriteJson(AppliedStateFileName, JsonSerializer.Serialize(sorted, SerializerOptions));
    }

    /// <summary>
    /// 解析并严格校验自定义名 JSON（形态 {"730":"反恐精英 2"}）：
    /// appid 为正整数、名称 Trim 后非空、长度 ≤200、无控制字符。
    /// 任一非法条目抛 <see cref="SteamDataException"/> 并指出哪条。
    /// </summary>
    public static Dictionary<uint, string> ParseCustomNamesJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return ParseNameDictionary(json, strict: true);
    }

    /// <summary>
    /// 序列化自定义名：缩进 JSON、按 appid 排序、中文不转义。
    /// 写入前做与 <see cref="ParseCustomNamesJson"/> 相同的校验，非法条目抛错。
    /// </summary>
    public static string SerializeCustomNames(IReadOnlyDictionary<uint, string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var validated = new Dictionary<uint, string>();
        foreach ((uint appId, string name) in names)
        {
            validated[appId] = ValidateCustomName(appId.ToString(), appId, name);
        }

        return SerializeNameDictionary(validated);
    }

    private static Dictionary<uint, string> ParseNameDictionary(string json, bool strict)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new SteamDataException($"名称 JSON 不是合法 JSON：{ex.Message}", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new SteamDataException("名称 JSON 根节点应为对象（形态 {\"730\":\"反恐精英 2\"}）。");
            }

            var result = new Dictionary<uint, string>();
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!TryParseAppIdKey(property.Name, out uint appId))
                {
                    throw new SteamDataException($"名称 JSON 条目 \"{property.Name}\" 的 appid 不是正整数。");
                }

                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    throw new SteamDataException($"名称 JSON 条目 \"{property.Name}\" 的值不是字符串。");
                }

                string rawName = property.Value.GetString() ?? string.Empty;
                string name = strict
                    ? ValidateCustomName(property.Name, appId, rawName)
                    : ValidateCacheName(property.Name, rawName);

                if (!result.TryAdd(appId, name))
                {
                    throw new SteamDataException($"名称 JSON 条目 \"{property.Name}\" 的 appid {appId} 重复。");
                }
            }

            return result;
        }
    }

    private static bool TryParseAppIdKey(string key, out uint appId)
    {
        appId = 0;
        if (key.Length == 0 || key.Length > 10)
        {
            return false;
        }

        foreach (char c in key)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return uint.TryParse(key, out appId) && appId > 0;
    }

    private static string ValidateCustomName(string keyForMessage, uint appId, string? rawName)
    {
        if (appId == 0)
        {
            throw new SteamDataException($"自定义名条目 \"{keyForMessage}\" 的 appid 不是正整数。");
        }

        string name = (rawName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new SteamDataException($"自定义名条目 \"{keyForMessage}\"（appid {appId}）的名称为空。");
        }

        if (name.Length > MaxCustomNameLength)
        {
            throw new SteamDataException(
                $"自定义名条目 \"{keyForMessage}\"（appid {appId}）的名称超过 {MaxCustomNameLength} 字符。");
        }

        foreach (char c in name)
        {
            if (char.IsControl(c))
            {
                throw new SteamDataException(
                    $"自定义名条目 \"{keyForMessage}\"（appid {appId}）的名称包含控制字符 U+{(int)c:X4}。");
            }
        }

        return name;
    }

    private static string ValidateCacheName(string keyForMessage, string rawName)
    {
        string name = rawName.Trim();
        if (name.Length == 0)
        {
            throw new SteamDataException($"商店缓存条目 \"{keyForMessage}\" 的名称为空。");
        }

        return name;
    }

    private static string SerializeNameDictionary(IReadOnlyDictionary<uint, string> names)
    {
        var sorted = new Dictionary<uint, string>();
        foreach (uint appId in names.Keys.OrderBy(id => id))
        {
            sorted[appId] = names[appId].Trim();
        }

        return JsonSerializer.Serialize(sorted, SerializerOptions);
    }

    private string? ReadFileOrNull(string fileName)
    {
        string path = Path.Combine(BaseDirectory, fileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"读取 {fileName} 失败：{path}（{ex.Message}）", ex);
        }
    }

    private void WriteJson(string fileName, string json)
    {
        string path = Path.Combine(BaseDirectory, fileName);
        try
        {
            FileIo.WriteAllTextAtomic(path, json + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"写入 {fileName} 失败：{path}（{ex.Message}）", ex);
        }
    }

    /// <summary>把损坏文件改名为 &lt;name&gt;.bad-&lt;时间戳&gt; 保留现场；改名失败也不阻断返回默认值。</summary>
    private void QuarantineCorruptFile(string fileName)
    {
        string path = Path.Combine(BaseDirectory, fileName);
        string stamp = DateTime.Now.ToString("yyyyMMddHHmmssfff");
        string quarantinePath = $"{path}.bad-{stamp}";
        try
        {
            if (File.Exists(quarantinePath))
            {
                quarantinePath = $"{path}.bad-{stamp}-{Guid.NewGuid():N}"[..^24]; // 保留 GUID 前 8 位
            }

            File.Move(path, quarantinePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 隔离失败时下一次保存会直接覆盖坏文件；恢复默认值这一目标不受影响。
        }
    }
}
