using SteamNameHelper.Core;

namespace SteamNameHelper.App.ViewModels;

/// <summary>汉化预览对话框的一行：原名、拟新名、来源、目标文件与可写性说明。</summary>
public sealed class PreviewItem
{
    public required uint AppId { get; init; }

    public required string CurrentName { get; init; }

    public required string NewName { get; init; }

    public required string SourceText { get; init; }

    public required string TargetFilesText { get; init; }

    public required string Note { get; init; }

    public required bool CanWrite { get; init; }

    /// <summary>可写入时对应的 Core 变更；不可写入或演示模式下为 null。</summary>
    public PlannedChange? Change { get; init; }
}

/// <summary>导入自定义译名时与现有译名冲突的一项。</summary>
public sealed class ConflictItem
{
    public required uint AppId { get; init; }

    public required string ExistingName { get; init; }

    public required string ImportedName { get; init; }
}

/// <summary>导入冲突对话框的选择结果。</summary>
public enum ImportConflictChoice
{
    Cancel,
    OverwriteConflicts,
    SkipConflicts,
}
