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

    public string Description => string.IsNullOrWhiteSpace(Info.Description) ? "（无描述）" : Info.Description;

    public string CreatedText => Info.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    public int FileCount => Info.FileCount;

    public string SizeText => FormatSize(Info.SizeBytes);

    public string DirectoryPath => Info.DirectoryPath;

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
