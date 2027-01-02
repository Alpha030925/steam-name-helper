namespace SteamNameHelper.Core;

/// <summary>中文名的来源，优先级：自定义 &gt; 内置词表。</summary>
public enum NameSource
{
    None,
    Custom,
    BuiltIn,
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

    /// <summary>
    /// 当前显示名：appinfo 有 name_localized/schinese（或 tchinese）时取本地化名
    /// （与 Steam 界面显示一致，官方本地化名常中英混排）；否则已安装取
    /// appmanifest 的 name，未安装取 appinfo 的 common/name。
    /// </summary>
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

    /// <summary>appinfo common/parent（DLC 等附加内容的父游戏 appid）；无为 0。</summary>
    public uint ParentAppId { get; set; }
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

/// <summary>中文显示脚本：简体（默认）或繁体（拟显示名逐字转繁体，双语括号英文不受影响）。</summary>
public enum ChineseScript
{
    Simplified,
    Traditional,
}

/// <summary>界面主题。默认深色模式（与历史版本一致），用户可切换为浅色模式并持久化；枚举值名保持 Dark/Light，兼容旧 settings.json。</summary>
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

    /// <summary>启动时检查 GitHub Releases 最新版（联网行为之一，可在设置页关闭）。</summary>
    public bool CheckForUpdatesOnStart { get; set; } = true;

    public AppTheme Theme { get; set; } = AppTheme.Dark;

    /// <summary>中文显示脚本（简体/繁体），持久化。</summary>
    public ChineseScript Script { get; set; } = ChineseScript.Simplified;

    /// <summary>一直固定中文名：计划任务多触发自动修复被 Steam 覆盖的汉化名（默认关）。字段名保留兼容旧 settings.json。</summary>
    public bool AutoRepairOnLogon { get; set; }

    /// <summary>是否已展示过首次汉化后的自动修复引导（记住选择，不重复打扰）。</summary>
    public bool AutoRepairPromptShown { get; set; }

    /// <summary>备份保留最近次数，超限自动清理最旧；0 表示关闭自动清理。默认 10。</summary>
    public int BackupRetentionCount { get; set; } = 10;

    /// <summary>详情面板显示游戏封面图；关闭后不联网取图。默认开。</summary>
    public bool ShowCoverArt { get; set; } = true;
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
    IReadOnlyDictionary<string, int> FilteredByType,
    int InstalledCount = 0,
    int UninstalledCount = 0,
    int UnknownTypeCount = 0,
    int AppInfoEntryCount = 0,
    IReadOnlyDictionary<string, int>? SkippedUninstalledByType = null)
{
    /// <summary>
    /// 总数构成诊断行，如「已安装 120、未安装 629（appinfo 共 1500 条，
    /// 未安装非游戏跳过 DLC 700、工具 20；类型未知保留 2）」，
    /// 供用户核对总数与 Steam 入库数的差异来源。
    /// </summary>
    public string DescribeComposition()
    {
        var skipped = SkippedUninstalledByType;
        string skippedText = skipped is { Count: > 0 }
            ? "，未安装非游戏跳过 " + string.Join("、",
                skipped.OrderByDescending(pair => pair.Value)
                    .Select(pair => $"{pair.Key} {pair.Value}"))
            : string.Empty;
        string unknownText = UnknownTypeCount > 0
            ? $"；类型未知保留 {UnknownTypeCount}"
            : string.Empty;
        return $"已安装 {InstalledCount}、未安装 {UninstalledCount}" +
               $"（appinfo 共 {AppInfoEntryCount} 条{skippedText}{unknownText}）";
    }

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

/// <summary>
/// appinfo 中的一条记录摘要（common/name、common/type，缺失为 null；
/// ParentAppId 为 common/parent，DLC 等附加内容指向父游戏，0 表示无；
/// LocalizedName 为 common/name_localized 的 schinese（其次 tchinese），
/// Steam 界面优先显示它，缺失为 null）。
/// </summary>
public sealed record AppInfoEntry(
    uint AppId, string? Name, string? Type, uint ParentAppId = 0, string? LocalizedName = null);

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
