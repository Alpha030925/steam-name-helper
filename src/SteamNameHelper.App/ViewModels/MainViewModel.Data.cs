using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SteamNameHelper.App.Dialogs;
using SteamNameHelper.App.Services;
using SteamNameHelper.Core;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.ViewModels;

/// <summary>自定义译名编辑与导入导出、备份管理、操作日志与数据目录。</summary>
public partial class MainViewModel
{
    [RelayCommand]
    private void EditName(GameRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        var hasCustom = _customNames.TryGetValue(row.AppId, out var customName);
        var dialog = new EditNameDialog(row, hasCustom ? customName : null, hasCustom)
        {
            Owner = Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            if (dialog.Cleared)
            {
                _customNames.Remove(row.AppId);
                _gateway.SaveCustomNames(_customNames);
                RefreshRows();
                AddLog($"已清除自定义译名：{row.AppId} {row.CurrentName}。");
                ShowInfo("已清除", $"已清除 {row.CurrentName} 的自定义译名。", InfoBarSeverity.Success);
            }
            else if (!string.IsNullOrWhiteSpace(dialog.ResultName))
            {
                _customNames[row.AppId] = dialog.ResultName.Trim();
                _gateway.SaveCustomNames(_customNames);
                RefreshRows();
                AddLog($"已保存自定义译名：{row.AppId} -> {dialog.ResultName.Trim()}。");
                ShowInfo("已保存", $"自定义译名已保存：{dialog.ResultName.Trim()}。", InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowInfo("保存失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"保存自定义译名失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private void ImportCustom()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入自定义译名",
            Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        Dictionary<uint, string> imported;
        try
        {
            var json = File.ReadAllText(dialog.FileName, Encoding.UTF8);
            imported = JsonStore.ParseCustomNamesJson(json);
        }
        catch (Exception ex)
        {
            ShowInfo("导入失败", $"无法解析所选文件：{ex.Message}", InfoBarSeverity.Error);
            AddLog($"导入自定义译名失败：{ex.Message}");
            return;
        }

        var conflicts = imported
            .Where(pair => _customNames.TryGetValue(pair.Key, out var existing)
                && !string.Equals(existing, pair.Value, StringComparison.Ordinal))
            .Select(pair => new ConflictItem
            {
                AppId = pair.Key,
                ExistingName = _customNames[pair.Key],
                ImportedName = pair.Value,
            })
            .OrderBy(item => item.AppId)
            .ToList();

        var choice = ImportConflictChoice.OverwriteConflicts;
        if (conflicts.Count > 0)
        {
            var conflictDialog = new ImportConflictDialog(conflicts)
            {
                Owner = Application.Current.MainWindow,
            };
            if (conflictDialog.ShowDialog() != true
                || conflictDialog.Choice == ImportConflictChoice.Cancel)
            {
                AddLog("已取消导入自定义译名。");
                return;
            }

            choice = conflictDialog.Choice;
        }

        try
        {
            var conflictIds = conflicts.Select(item => item.AppId).ToHashSet();
            var merged = 0;
            foreach (var pair in imported)
            {
                if (choice == ImportConflictChoice.SkipConflicts && conflictIds.Contains(pair.Key))
                {
                    continue;
                }

                _customNames[pair.Key] = pair.Value;
                merged++;
            }

            _gateway.SaveCustomNames(_customNames);
            RefreshRows();
            AddLog($"导入自定义译名完成：合并 {merged} 条，冲突 {conflicts.Count} 条" +
                (choice == ImportConflictChoice.SkipConflicts ? "（已跳过冲突）。" : "。"));
            ShowInfo("导入完成", $"已合并 {merged} 条自定义译名。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowInfo("导入失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"导入自定义译名失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private void ExportCustom()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出自定义译名",
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = "custom-names.json",
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var json = JsonStore.SerializeCustomNames(_customNames);
            File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            AddLog($"已导出 {_customNames.Count} 条自定义译名到 {dialog.FileName}。");
            ShowInfo("导出完成", $"已导出 {_customNames.Count} 条自定义译名。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowInfo("导出失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"导出自定义译名失败：{ex.Message}");
        }
    }

    /// <summary>导出未汉化清单：单个入口，格式由保存对话框所选文件类型/扩展名决定。</summary>
    [RelayCommand]
    private void ExportUnlocalized()
    {
        var rows = _allRows
            .Where(row => row.Status is GameStatus.NoTranslation or GameStatus.NotLocalized)
            .OrderBy(row => row.AppId)
            .Select(row => new ExportRow(
                row.AppId, row.CurrentName, row.ChineseName, row.Source.ToString(), row.Installed))
            .ToList();
        if (rows.Count == 0)
        {
            ShowInfo("无可导出项", _allRows.Count == 0
                ? "请先扫描游戏库。"
                : "当前没有无译名或未汉化的游戏。", InfoBarSeverity.Informational);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出未汉化清单",
            Filter = "CSV 文件 (*.csv)|*.csv|JSON 文件 (*.json)|*.json",
            FileName = "unlocalized.csv",
            AddExtension = true,
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var format = Exporter.ResolveFormat(dialog.FileName);
            var content = Exporter.Serialize(rows, format);
            // CSV 使用 UTF-8 BOM，方便 Excel 直接打开中文。
            File.WriteAllText(dialog.FileName, content, new UTF8Encoding(format == ExportFormat.Csv));
            AddLog($"已导出未汉化清单 {rows.Count} 条到 {dialog.FileName}。");
            ShowInfo("导出完成", $"已导出 {rows.Count} 条未汉化清单。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowInfo("导出失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"导出未汉化清单失败：{ex.Message}");
        }
    }

    /// <summary>报告译名问题：打开 GitHub 译名纠错表单并预填 AppId/英文名/当前译名。</summary>
    [RelayCommand]
    private void ReportNameIssue(GameRowViewModel? row)
    {
        row ??= SelectedGame;
        if (row is null)
        {
            return;
        }

        string url = IssueReport.BuildNameCorrectionUrl(row.AppId, row.EnglishName, row.ChineseName);
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            AddLog($"已打开译名纠错表单：{row.AppId} {row.CurrentName}。");
        }
        catch (Exception ex)
        {
            ShowInfo("打开浏览器失败",
                $"无法打开纠错表单（可能无网络或无默认浏览器）。链接：{url}",
                InfoBarSeverity.Warning);
            AddLog($"打开译名纠错表单失败：{ex.Message}；链接：{url}");
        }
    }

    [RelayCommand]
    private void RefreshBackups()
    {
        try
        {
            var backups = _backupService.ListBackups()
                .OrderByDescending(info => info.CreatedAtUtc)
                .Select(info => new BackupRowViewModel(info))
                .ToList();
            Backups.Clear();
            foreach (var backup in backups)
            {
                Backups.Add(backup);
            }

            HasBackups = Backups.Count > 0;
            SelectedBackup = Backups.FirstOrDefault(b => b.Id == SelectedBackup?.Id)
                ?? Backups.FirstOrDefault();
        }
        catch (Exception ex)
        {
            HasBackups = Backups.Count > 0;
            AddLog($"读取备份列表失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task RestoreBackupAsync(BackupRowViewModel? backup)
    {
        backup ??= SelectedBackup;
        if (backup is null || IsBusy)
        {
            return;
        }

        var confirm = new ConfirmDialog(
            "还原备份",
            $"将还原 {backup.CreatedText} 的备份（{backup.Description}，{backup.FileCount} 个文件，{backup.SizeText}）。" +
            $"{Environment.NewLine}涉及游戏：{Environment.NewLine}{FormatBackupGames(backup)}" +
            $"{Environment.NewLine}当前对应的 Steam 文件将被覆盖，还原后已应用状态与撤销记录将被清空。是否继续？",
            "还原",
            isDanger: true)
        {
            Owner = Application.Current.MainWindow,
        };
        if (confirm.ShowDialog() != true)
        {
            return;
        }

        IsBusy = true;
        BusyText = "正在还原备份…";
        try
        {
            var id = backup.Id;
            await Task.Run(() => _backupService.RestoreBackup(id));
            _appliedState.Clear();
            SaveAppliedState();
            _lastApplyStore.Delete();
            UpdateLastApplyState();
            AddLog($"已还原备份 {id}（{backup.Description}），并清空已应用状态。");
            if (backup.HasGameDetails)
            {
                foreach (var game in backup.Games)
                {
                    AddLog($"还原涉及游戏：{game.OriginalName} → {game.NewName}（AppId {game.AppId}）");
                }
            }
            else
            {
                AddLog("该备份为旧版备份，无游戏明细记录。");
            }
            ShowInfo("还原完成", "备份已还原，正在重新扫描游戏库。", InfoBarSeverity.Success);
            RefreshBackups();
            IsBusy = false;
            BusyText = string.Empty;
            await ScanInternalAsync();
            RefreshRows();
        }
        catch (Exception ex)
        {
            ShowInfo("还原失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"还原备份失败：{ex.Message}");
            CrashLog.Write(ex, "MainViewModel.RestoreBackupAsync");
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
        }
    }

    [RelayCommand]
    private void DeleteBackup(BackupRowViewModel? backup)
    {
        backup ??= SelectedBackup;
        if (backup is null)
        {
            return;
        }

        var confirm = new ConfirmDialog(
            "删除备份",
            $"确定删除 {backup.CreatedText} 的备份（{backup.Description}，{backup.SizeText}）？" +
            $"{Environment.NewLine}涉及游戏：{Environment.NewLine}{FormatBackupGames(backup)}" +
            $"{Environment.NewLine}删除后无法恢复。",
            "删除",
            isDanger: true)
        {
            Owner = Application.Current.MainWindow,
        };
        if (confirm.ShowDialog() != true)
        {
            return;
        }

        try
        {
            _backupService.DeleteBackup(backup.Id);
            AddLog($"已删除备份 {backup.Id}（{backup.Description}）。");
            ShowInfo("已删除", "备份已删除。", InfoBarSeverity.Success);
            RefreshBackups();
        }
        catch (Exception ex)
        {
            ShowInfo("删除失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"删除备份失败：{ex.Message}");
        }
    }

    /// <summary>备份涉及游戏的逐行清单；旧版备份明确标注无明细。</summary>
    private static string FormatBackupGames(BackupRowViewModel backup) =>
        backup.HasGameDetails
            ? string.Join(
                Environment.NewLine,
                backup.Games.Select(game =>
                    $"• {game.OriginalName} → {game.NewName}（AppId {game.AppId}）"))
            : "旧版备份，无游戏明细记录。";

    [RelayCommand]
    private void ClearLog()
    {
        LogLines.Clear();
        AddLog("日志已清空。");
    }

    [RelayCommand]
    private void CopyLog()
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, LogLines));
            ShowInfo("已复制", "操作日志已复制到剪贴板。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowInfo("复制失败", ex.Message, InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private void OpenDataDirectory()
    {
        try
        {
            Directory.CreateDirectory(CrashLog.DataDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = CrashLog.DataDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowInfo("打开失败", $"无法打开数据目录：{ex.Message}", InfoBarSeverity.Error);
            AddLog($"打开数据目录失败：{ex.Message}");
        }
    }
}
