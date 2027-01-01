namespace SteamNameHelper.Core;

/// <summary>中文名的来源，优先级：自定义 &gt; 内置词表 &gt; 商店缓存。</summary>
public enum NameSource
{
    None,
    Custom,
    BuiltIn,
    Store,
}

/// <summary>游戏名的显示方式。</summary>
public enum DisplayMode
{
    /// <summary>仅显示中文名。</summary>
    ChineseOnly,

    /// <summary>显示「中文 (English)」。 </summary>
    Bilingual,
}

/// <summary>单个游戏的汉化状态（由 App 层结合已应用记录判定）。</summary>
public enum GameStatus
{
    /// <summary>有译名但尚未应用。</summary>
    NotLocalized,

    /// <summary>已应用中文名。</summary>
    Localized,

    /// <summary>没有任何来源的译名。</summary>
    NoTranslation,

    /// <summary>曾应用但被 Steam 更新覆盖。</summary>
    Overwritten,
}

/// <summary>内置词表条目。</summary>
public sealed record BuiltInName(uint AppId, string English, string Chinese);

/// <summary>扫描得到的单个游戏。属性可读写，供扫描合并与 App 层展示使用。</summary>
public sealed class GameEntry
{
    public uint AppId { get; set; }

    /// <summary>当前显示名（已安装取 appmanifest 的 name，未安装取 appinfo 的 common/name）。</summary>
    public string CurrentName { get; set; } = string.Empty;

    /// <summary>英文名：内置词表优先；否则当前名不含 CJK 时即当前名；含 CJK 时为 null。</summary>
    public string? EnglishName { get; set; }

    public bool Installed { get; set; }

    /// <summary>所属 Steam 库根目录；未安装游戏为 null。</summary>
    public string? LibraryPath { get; set; }

    /// <summary>appmanifest_*.acf 路径；未安装游戏为 null。</summary>
    public string? ManifestPath { get; set; }

    /// <summary>包含该游戏的 appinfo 文件（单文件或 v42 分片）路径；不在 appinfo 中为 null。</summary>
    public string? AppInfoPath { get; set; }

    public bool InAppInfo { get; set; }

    /// <summary>appinfo common/type（如 game、dlc）；未知为 null。</summary>
    public string? AppType { get; set; }
}

/// <summary>一条计划中的改名：把 AppId 在全部 TargetFiles 中的名字改为 NewName。</summary>
public sealed record PlannedChange(
    uint AppId,
    string CurrentName,
    string NewName,
    NameSource Source,
    IReadOnlyList<string> TargetFiles);

/// <summary>已应用改名的记录，用于检测被 Steam 覆盖。</summary>
public sealed record AppliedRecord(
    uint AppId,
    string OriginalName,
    string AppliedName,
    DisplayMode Mode,
    DateTimeOffset AppliedAtUtc);

/// <summary>界面主题。默认暗色（与历史版本一致），用户可切换为亮色并持久化。</summary>
public enum AppTheme
{
    Dark,
    Light,
}

/// <summary>
/// 应用设置，持久化为 settings.json。
/// 旧版本 settings.json 中的未知字段（如已移除的 demoMode）在反序列化时被忽略，不报错。
/// </summary>
public sealed class AppSettings
{
    public string? SteamPath { get; set; }

    public DisplayMode DisplayMode { get; set; } = DisplayMode.ChineseOnly;

    public bool AutoScanOnStart { get; set; } = true;

    public AppTheme Theme { get; set; } = AppTheme.Dark;
}

/// <summary>一份备份涉及的单个游戏明细：备份前名称 → 本次写入名称。</summary>
public sealed record BackupGameDetail(uint AppId, string OriginalName, string NewName);

/// <summary>
/// 一份备份的摘要信息。Games 为备份涉及的游戏明细；
/// HasGameDetails 为 false 表示旧版本备份（manifest 无明细记录），Games 为空，还原不受影响。
/// </summary>
public sealed record BackupInfo(
    string Id,
    string DirectoryPath,
    DateTimeOffset CreatedAtUtc,
    long SizeBytes,
    int FileCount,
    string Description,
    IReadOnlyList<BackupGameDetail> Games,
    bool HasGameDetails);

/// <summary>
/// 一次扫描的计数统计：Games 只含真游戏（type=game 或类型未知）；
/// 已知 type 非 game 的已安装条目（dlc/tool/demo/music 等）被过滤，
/// 按归一化小写 type 计数，供用户核对总数与 Steam 库的差异。
/// </summary>
public sealed record ScanStatistics(
    int GameCount,
    int FilteredNonGameCount,
    IReadOnlyDictionary<string, int> FilteredByType)
{
    /// <summary>被过滤非游戏的分类描述，如「DLC 2、工具 1、Demo 1、其他 3」；无过滤时为空串。</summary>
    public string DescribeFiltered()
    {
        if (FilteredNonGameCount == 0)
        {
            return string.Empty;
        }

        // 固定 DLC、工具、Demo、其他的展示顺序（字典枚举顺序不保证）。
        var parts = new List<string>();
        foreach ((string type, string label) in new[] { ("dlc", "DLC"), ("tool", "工具"), ("demo", "Demo") })
        {
            if (FilteredByType.TryGetValue(type, out int count) && count > 0)
            {
                parts.Add($"{label} {count}");
            }
        }

        int other = FilteredByType
            .Where(pair => pair.Key is not ("dlc" or "tool" or "demo"))
            .Sum(pair => pair.Value);
        if (other > 0)
        {
            parts.Add($"其他 {other}");
        }

        return string.Join("、", parts);
    }
}

/// <summary>一次库扫描的结果。AppInfoVersion 无 appinfo 时为 0。</summary>
public sealed record ScanResult(
    IReadOnlyList<GameEntry> Games,
    IReadOnlyList<string> LibraryPaths,
    IReadOnlyList<string> Warnings,
    int AppInfoVersion,
    ScanStatistics Statistics);

/// <summary>一次批量应用的结果。失败时 ChangedGames 为 0 且已回滚，BackupId 仍返回。</summary>
public sealed record ApplyResult(int ChangedGames, string? BackupId, IReadOnlyList<string> Errors);

/// <summary>商店批量查询进度。</summary>
public sealed record StoreQueryProgress(int Completed, int Total, uint CurrentAppId);

/// <summary>
/// 一次商店中文名查询的结论。必须区分「商店确无中文名」与「查询失败」：
/// 前者可写负缓存，后者（网络/限流/解析异常）绝不能缓存，否则一次抖动会长期查不到译名。
/// </summary>
public enum StoreLookupStatus
{
    /// <summary>查到含 CJK 的商店中文名。</summary>
    Found,

    /// <summary>商店确无中文名（无商店页或商店名不含 CJK），可写负缓存。</summary>
    NoChineseName,

    /// <summary>查询失败（重试耗尽/解析异常等），不可缓存，下次应重试。</summary>
    Failed,
}

/// <summary>一次商店查询结果；FromCache 为 true 时未发网络请求。</summary>
public sealed record StoreLookupResult(
    uint AppId, StoreLookupStatus Status, string? ChineseName, bool FromCache = false);

/// <summary>商店译名缓存条目；ChineseName 为 null 表示负缓存（商店无中文名）。</summary>
public sealed record StoreCacheEntry(string? ChineseName, DateTimeOffset QueriedAtUtc);

/// <summary>
/// 商店缓存策略：正缓存长期有效（商店中文名极少变更，且用户可用自定义译名覆盖）；
/// 负缓存 30 天过期——新游戏可能后续补中文名/上架商店页，过期后批量查询会自动重查，
/// 间隔足够长以免每次打开都对无中文名游戏重复发请求。
/// </summary>
public static class StoreCachePolicy
{
    public static readonly TimeSpan NegativeTtl = TimeSpan.FromDays(30);

    /// <summary>该缓存条目是否需要（重新）查询商店。</summary>
    public static bool ShouldQuery(StoreCacheEntry? entry, DateTimeOffset nowUtc) =>
        entry is null
        || (entry.ChineseName is null && nowUtc - entry.QueriedAtUtc >= NegativeTtl);
}

/// <summary>appinfo 中的一条记录摘要（common/name 与 common/type，缺失为 null）。</summary>
public sealed record AppInfoEntry(uint AppId, string? Name, string? Type);

/// <summary>导出用的一行。</summary>
public sealed record ExportRow(uint AppId, string CurrentName, string? ChineseName, string Source, bool Installed);

/// <summary>
/// Core 层的数据/IO 错误：文件损坏、格式不支持、校验失败等统一以此抛出，
/// 调用方只需处理这一种异常（参数错误仍抛 ArgumentException，取消仍抛 OperationCanceledException）。
/// </summary>
public class SteamDataException : Exception
{
    public SteamDataException(string message)
        : base(message)
    {
    }

    public SteamDataException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
