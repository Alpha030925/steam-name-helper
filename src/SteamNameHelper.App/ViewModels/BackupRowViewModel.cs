using SteamNameHelper.Core;

namespace SteamNameHelper.App.ViewModels;

/// <summary>备份管理列表行：包装 Core 的 BackupInfo 并格式化时间与大小。</summary>
public sealed class BackupRowViewModel
{
    public BackupRowViewModel(BackupInfo info)
    {
        Info = info;
    }

    public BackupInfo Info { get; }

    public string Id => Info.Id;

    /// <summary>是否为最新一份备份（列表按时间倒序，首项置 true）。</summary>
    public bool IsLatest { get; set; }

    /// <summary>卡片次行：游戏数 · 文件数 · 大小（真实记录字段）。</summary>
    public string MetaText => HasGameDetails
        ? $"{Games.Count} 款游戏 · {FileCount} 个文件 · {SizeText}"
        : $"{FileCount} 个文件 · {SizeText}";

    public string Description => string.IsNullOrWhiteSpace(Info.Description) ? "（无描述）" : Info.Description;

    public string CreatedText => Info.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    public int FileCount => Info.FileCount;

    public string SizeText => FormatSize(Info.SizeBytes);

    public string DirectoryPath => Info.DirectoryPath;

    /// <summary>备份涉及的游戏明细（旧版备份为空）。</summary>
    public IReadOnlyList<BackupGameDetail> Games => Info.Games;

    public bool HasGameDetails => Info.HasGameDetails;

    public string GameCountText => HasGameDetails ? $"{Games.Count} 个" : "旧版";

    public string DetailHeaderText => HasGameDetails
        ? $"涉及 {Games.Count} 个游戏（备份前名称 → 写入名称）"
        : "旧版备份，无游戏明细记录（还原不受影响）";

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{size:0.##} {units[unit]}";
    }
}
