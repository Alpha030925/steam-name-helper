using System.Windows;
using CommunityToolkit.Mvvm.Input;
using SteamNameHelper.App.Dialogs;
using SteamNameHelper.App.Services;
using SteamNameHelper.Core;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.ViewModels;

/// <summary>汉化应用、撤销上次应用与商店中文名查询。</summary>
public partial class MainViewModel
{
    private bool CanApplySelected() => !IsBusy && !IsQuerying && !IsQueryingSingle && SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanApplySelected))]
    private async Task ApplySelectedAsync()
    {
        var selected = _allRows.Where(row => row.IsSelected).ToList();
        if (selected.Count == 0)
        {
            ShowInfo("未勾选游戏", "请先勾选需要汉化的游戏。", InfoBarSeverity.Warning);
            return;
        }

        var items = selected.Select(BuildPreviewItem).ToList();
        var writable = items.Where(item => item.CanWrite).ToList();
        var dialog = new PreviewDialog(items)
        {
            Owner = Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true)
        {
            AddLog("已取消汉化预览。");
            return;
        }

        if (writable.Count == 0)
        {
            ShowInfo("无可写入项", "勾选项均无法写入（无译名、已汉化或无目标文件）。", InfoBarSeverity.Warning);
            return;
        }

        if (!ConfirmIfSteamRunning("汉化"))
        {
            return;
        }

        var changes = writable.Select(item => item.Change!).ToList();
        await ExecuteApplyAsync(changes, DescribeChanges("一键汉化", changes), isUndo: false);
    }

    private PreviewItem BuildPreviewItem(GameRowViewModel row)
    {
        var targets = row.TargetFiles;
        string note;
        bool canWrite;
        PlannedChange? change = null;

        if (row.ChineseName is null)
        {
            note = "无译名，无法写入";
            canWrite = false;
        }
        else if (string.Equals(row.CurrentName, row.DisplayName, StringComparison.Ordinal))
        {
            note = "已是拟显示名称，无需写入";
            canWrite = false;
        }
        else if (targets.Count == 0)
        {
            note = "无可写入目标文件，已排除";
            canWrite = false;
        }
        else
        {
            note = "可写入";
            canWrite = true;
            change = new PlannedChange(row.AppId, row.CurrentName, row.DisplayName, row.Source, targets);
        }

        return new PreviewItem
        {
            AppId = row.AppId,
            CurrentName = row.CurrentName,
            NewName = row.DisplayNameText,
            SourceText = row.SourceText,
            TargetFilesText = row.TargetFilesText,
            Note = note,
            CanWrite = canWrite,
            Change = change,
        };
    }

    private bool CanUndoLastApply() => !IsBusy && !IsQuerying && !IsQueryingSingle && HasLastApply;

    [RelayCommand(CanExecute = nameof(CanUndoLastApply))]
    private async Task UndoLastApplyAsync()
    {
        LastApplyBatch? batch;
        try
        {
            batch = _lastApplyStore.Load();
        }
        catch (Exception ex)
        {
            ShowInfo("撤销失败", $"读取上次应用记录失败：{ex.Message}", InfoBarSeverity.Error);
            AddLog($"撤销失败，读取记录出错：{ex.Message}");
            UpdateLastApplyState();
            return;
        }

        if (batch is null || batch.Items.Count == 0)
        {
            ShowInfo("无可撤销记录", "没有上次应用记录。", InfoBarSeverity.Informational);
            UpdateLastApplyState();
            return;
        }

        var undoLines = string.Join(
            Environment.NewLine,
            batch.Items.Select(item =>
                $"• {item.AppliedName}（AppId {item.AppId}）→ 恢复为 {item.OriginalName}"));
        var confirm = new ConfirmDialog(
            "撤销上次应用",
            $"将撤销以下 {batch.Items.Count} 个游戏的汉化名称，恢复为汉化前的原名" +
            $"（应用时间 {batch.AppliedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}）：{Environment.NewLine}{undoLines}" +
            $"{Environment.NewLine}写入前会自动备份当前文件。",
            "撤销")
        {
            Owner = Application.Current.MainWindow,
        };
        if (confirm.ShowDialog() != true)
        {
            return;
        }

        if (!ConfirmIfSteamRunning("撤销"))
        {
            return;
        }

        var changes = batch.Items
            .Select(item => new PlannedChange(
                item.AppId,
                item.AppliedName,
                item.OriginalName,
                NameSource.None,
                item.TargetFiles))
            .ToList();
        await ExecuteApplyAsync(changes, DescribeChanges("撤销上次应用", changes), isUndo: true);
    }

    /// <summary>备份描述带具体游戏名：最多列 3 款，其余以「等」收尾，完整明细在 manifest 中。</summary>
    private static string DescribeChanges(string action, IReadOnlyList<PlannedChange> changes)
    {
        var names = string.Join("、", changes.Take(3).Select(change => change.NewName));
        var suffix = changes.Count > 3 ? " 等" : string.Empty;
        return $"{action} {changes.Count} 个游戏：{names}{suffix}";
    }

    /// <summary>Steam 运行中时弹出风险警告，返回是否继续。</summary>
    private bool ConfirmIfSteamRunning(string action)
    {
        if (!SteamLocator.IsSteamRunning())
        {
            return true;
        }

        var dialog = new ConfirmDialog(
            "Steam 正在运行",
            $"检测到 Steam 客户端正在运行。继续{action}可能因文件占用写入失败，或被 Steam 退出时覆盖。建议先退出 Steam 再操作。是否仍要继续？",
            "仍要继续",
            isDanger: true)
        {
            Owner = Application.Current.MainWindow,
        };
        var proceed = dialog.ShowDialog() == true;
        AddLog(proceed
            ? $"Steam 运行中，用户选择继续{action}。"
            : $"Steam 运行中，用户取消{action}。");
        return proceed;
    }

    /// <summary>
    /// 执行写入并维护已应用状态与上次应用记录。
    /// 写入后重扫，以重扫结果逐项核实成功项，避免部分失败时误记状态。
    /// </summary>
    private async Task ExecuteApplyAsync(IReadOnlyList<PlannedChange> changes, string description, bool isUndo)
    {
        IsBusy = true;
        BusyText = isUndo ? "正在撤销…" : "正在写入汉化名称…";
        try
        {
            var result = await Task.Run(() => _applyService.Apply(changes, description));
            foreach (var error in result.Errors)
            {
                AddLog($"写入错误：{error}");
            }

            AddLog($"{description}：成功 {result.ChangedGames} 个" +
                (result.BackupId is null ? "。" : $"，备份 {result.BackupId}。"));
            if (result.Errors.Count == 0)
            {
                foreach (var change in changes)
                {
                    AddLog($"{(isUndo ? "撤销" : "汉化")}：{change.CurrentName}" +
                        $"（AppId {change.AppId}）→ {change.NewName}");
                }
            }
            RefreshBackups();

            // 重扫核实：仅把当前名确已变为新名的项记入已应用状态。
            IsBusy = false;
            BusyText = string.Empty;
            await ScanInternalAsync();
            var verified = changes
                .Where(change => _allRows.Any(row =>
                    row.AppId == change.AppId
                    && string.Equals(row.CurrentName, change.NewName, StringComparison.Ordinal)))
                .ToList();
            if (_allRows.Count == 0 && result.Errors.Count == 0)
            {
                // 重扫无数据（如库为空）时退回按无错误全量记录。
                verified = changes.ToList();
            }

            if (isUndo)
            {
                if (result.Errors.Count == 0)
                {
                    foreach (var change in changes)
                    {
                        _appliedState.Remove(change.AppId);
                    }

                    _lastApplyStore.Delete();
                    AddLog("已撤销上次应用并清除记录。");
                }
                else
                {
                    AddLog("撤销存在错误，保留上次应用记录以便重试。");
                }
            }
            else if (verified.Count > 0)
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var change in verified)
                {
                    _appliedState[change.AppId] = new AppliedRecord(
                        change.AppId, change.CurrentName, change.NewName, _displayMode, now);
                }

                _lastApplyStore.Save(new LastApplyBatch(
                    now,
                    verified.Select(change => new LastApplyItem(
                        change.AppId,
                        change.CurrentName,
                        change.NewName,
                        change.TargetFiles.ToList(),
                        change.Source.ToString())).ToList()));
            }

            SaveAppliedState();
            UpdateLastApplyState();
            RefreshRows();

            if (result.Errors.Count == 0)
            {
                ShowInfo(
                    isUndo ? "撤销完成" : "汉化完成",
                    $"已成功处理 {result.ChangedGames} 个游戏。" +
                    (result.BackupId is null ? string.Empty : "写入前备份已保存在备份管理中。"),
                    InfoBarSeverity.Success);
            }
            else
            {
                ShowInfo(
                    isUndo ? "撤销部分失败" : "汉化部分失败",
                    $"成功 {result.ChangedGames} 个，{result.Errors.Count} 项错误，详情见操作日志。",
                    InfoBarSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            ShowInfo(isUndo ? "撤销失败" : "汉化失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"{description}失败：{ex.Message}");
            CrashLog.Write(ex, "MainViewModel.ExecuteApplyAsync");
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
            UpdateEmptyState();
        }
    }

    private void SaveAppliedState()
    {
        try
        {
            _gateway.SaveAppliedState(_appliedState);
        }
        catch (Exception ex)
        {
            AddLog($"保存已应用状态失败：{ex.Message}");
        }
    }

    private bool CanQueryStore() => !IsBusy && !IsQuerying && !IsQueryingSingle;

    [RelayCommand(CanExecute = nameof(CanQueryStore))]
    private async Task QueryStoreAsync()
    {
        // 只查尚无译名且缓存未命中的游戏：正缓存已有译名不会进 targets；
        // 负缓存未过期（30 天内已确认商店无中文名）的跳过，不重复发请求。
        var now = DateTimeOffset.UtcNow;
        var noTranslation = _allRows
            .Where(row => row.ChineseName is null)
            .Select(row => row.AppId)
            .Distinct()
            .ToList();
        List<uint> targets;
        lock (_storeCacheGate)
        {
            targets = noTranslation
                .Where(appId => StoreCachePolicy.ShouldQuery(
                    _storeCacheEntries.GetValueOrDefault(appId), now))
                .ToList();
        }

        int skippedByNegativeCache = noTranslation.Count - targets.Count;
        if (targets.Count == 0)
        {
            ShowInfo("无需查询", _allRows.Count == 0
                ? "请先扫描游戏库。"
                : skippedByNegativeCache > 0
                    ? $"无译名游戏均已在近期确认商店无中文名（负缓存 {skippedByNegativeCache} 个，30 天后自动重查），或均已有译名。"
                    : "当前游戏均已有译名，无需查询商店。", InfoBarSeverity.Informational);
            return;
        }

        _storeQueryCts = new CancellationTokenSource();
        IsQuerying = true;
        StoreProgressValue = 0;
        StoreProgressMax = targets.Count;
        StoreProgressText = $"正在查询商店中文名 0/{targets.Count}";
        AddLog($"开始查询商店中文名：共 {targets.Count} 个无译名游戏（{StoreNameClient.DefaultMaxConcurrency} 路并发" +
            (skippedByNegativeCache > 0 ? $"，负缓存跳过 {skippedByNegativeCache} 个" : string.Empty) + "）。");

        int foundCount = 0;
        int noChineseCount = 0;
        int failedCount = 0;
        int sinceSave = 0;
        try
        {
            var progress = new Progress<StoreQueryProgress>(report =>
            {
                StoreProgressValue = report.Completed;
                StoreProgressMax = Math.Max(1, report.Total);
                StoreProgressText = $"正在查询商店中文名 {report.Completed}/{report.Total}（AppId {report.CurrentAppId}）";
            });
            using var client = new StoreNameClient();
            await client.GetChineseNamesAsync(targets, progress, _storeQueryCts.Token, onCompleted: lookup =>
            {
                // 并发线程回调：增量写入缓存并定期落盘，取消/崩溃不丢已查到的结果。
                // Failed 不写缓存，下次查询会重试。
                lock (_storeCacheGate)
                {
                    switch (lookup.Status)
                    {
                        case StoreLookupStatus.Found:
                            _storeCacheEntries[lookup.AppId] =
                                new StoreCacheEntry(lookup.ChineseName, DateTimeOffset.UtcNow);
                            foundCount++;
                            break;
                        case StoreLookupStatus.NoChineseName:
                            _storeCacheEntries[lookup.AppId] =
                                new StoreCacheEntry(null, DateTimeOffset.UtcNow);
                            noChineseCount++;
                            break;
                        default:
                            failedCount++;
                            break;
                    }

                    if (++sinceSave >= 20)
                    {
                        sinceSave = 0;
                        SaveStoreCacheLocked();
                    }
                }
            });
            AddLog($"商店查询完成：获得 {foundCount} 个中文名，{noChineseCount} 个商店无中文名（已负缓存），{failedCount} 个查询失败。");
            ShowInfo("查询完成",
                $"获得 {foundCount} 个商店中文名；{noChineseCount} 个商店未提供中文名" +
                (failedCount > 0 ? $"；{failedCount} 个查询失败，可稍后重试。" : "。"),
                failedCount > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            AddLog($"商店查询已取消：已完成结果已保存（获得 {foundCount} 个中文名，{noChineseCount} 个无中文名，{failedCount} 个失败）。");
            ShowInfo("查询已取消", $"已取消查询，已查到的 {foundCount} 个中文名已保存。", InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            AddLog($"商店查询失败：{ex.Message}");
            ShowInfo("查询失败", $"商店中文名查询失败：{ex.Message}。其他功能不受影响。", InfoBarSeverity.Error);
        }
        finally
        {
            lock (_storeCacheGate)
            {
                SaveStoreCacheLocked();
            }

            RefreshRows();
            IsQuerying = false;
            StoreProgressText = string.Empty;
            _storeQueryCts.Dispose();
            _storeQueryCts = null;
        }
    }

    private bool CanQueryStoreSingle() =>
        !IsBusy && !IsQuerying && !IsQueryingSingle && SelectedGame is not null;

    /// <summary>
    /// 单个游戏查询商店中文名（详情面板按钮）：正缓存命中直接回填不发请求；
    /// 负缓存命中时强制刷新（用户显式点击即想确认最新状态）；结果即时回填并写缓存。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanQueryStoreSingle))]
    private async Task QueryStoreSingleAsync()
    {
        var row = SelectedGame;
        if (row is null)
        {
            return;
        }

        _storeQueryCts = new CancellationTokenSource();
        IsQueryingSingle = true;
        SingleQueryStatusText = $"正在查询商店中文名：{row.CurrentName}（AppId {row.AppId}）…";
        try
        {
            Dictionary<uint, StoreCacheEntry> cacheSnapshot;
            lock (_storeCacheGate)
            {
                cacheSnapshot = new Dictionary<uint, StoreCacheEntry>(_storeCacheEntries);
            }

            using var client = new StoreNameClient();
            var lookup = await client.LookupChineseNameCachedAsync(
                row.AppId, cacheSnapshot, DateTimeOffset.UtcNow,
                forceRefreshNegative: true, _storeQueryCts.Token);

            if (!lookup.FromCache && lookup.Status != StoreLookupStatus.Failed)
            {
                lock (_storeCacheGate)
                {
                    _storeCacheEntries[row.AppId] = new StoreCacheEntry(
                        lookup.Status == StoreLookupStatus.Found ? lookup.ChineseName : null,
                        DateTimeOffset.UtcNow);
                    SaveStoreCacheLocked();
                }
            }

            RefreshRows();
            switch (lookup.Status)
            {
                case StoreLookupStatus.Found:
                    SingleQueryStatusText = lookup.FromCache
                        ? $"商店中文名（来自缓存）：{lookup.ChineseName}"
                        : $"商店中文名：{lookup.ChineseName}";
                    AddLog($"单查商店中文名 {row.AppId} {row.CurrentName} -> {lookup.ChineseName}" +
                        (lookup.FromCache ? "（缓存命中，未发请求）。" : "。"));
                    ShowInfo("查询成功", $"{row.CurrentName} 的商店中文名：{lookup.ChineseName}" +
                        (lookup.FromCache ? "（来自本地缓存）" : string.Empty), InfoBarSeverity.Success);
                    break;
                case StoreLookupStatus.NoChineseName:
                    SingleQueryStatusText = "商店未提供中文名（已记录，30 天内批量查询不再重复请求；单查可强制刷新）。";
                    AddLog($"单查商店中文名 {row.AppId} {row.CurrentName}：商店无中文名。");
                    ShowInfo("无中文名", $"{row.CurrentName} 在 Steam 商店没有中文名，可用自定义译名手动设置。",
                        InfoBarSeverity.Informational);
                    break;
                default:
                    SingleQueryStatusText = "查询失败（网络或商店限流），可稍后重试；未写入缓存。";
                    AddLog($"单查商店中文名 {row.AppId} {row.CurrentName} 失败。");
                    ShowInfo("查询失败", "商店中文名查询失败（网络或限流），请稍后重试。其他功能不受影响。",
                        InfoBarSeverity.Error);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            SingleQueryStatusText = "查询已取消。";
            AddLog($"单查商店中文名 {row.AppId} 已取消。");
        }
        catch (Exception ex)
        {
            SingleQueryStatusText = $"查询失败：{ex.Message}";
            AddLog($"单查商店中文名失败：{ex.Message}");
            ShowInfo("查询失败", $"商店中文名查询失败：{ex.Message}。其他功能不受影响。", InfoBarSeverity.Error);
        }
        finally
        {
            IsQueryingSingle = false;
            _storeQueryCts.Dispose();
            _storeQueryCts = null;
        }
    }

    /// <summary>保存商店缓存；调用方须持有 _storeCacheGate。保存失败只记日志不中断查询。</summary>
    private void SaveStoreCacheLocked()
    {
        try
        {
            _gateway.SaveStoreCacheEntries(_storeCacheEntries);
        }
        catch (Exception ex)
        {
            AddLog($"保存商店译名缓存失败：{ex.Message}");
        }
    }

    private bool CanCancelStoreQuery() => IsQuerying;

    [RelayCommand(CanExecute = nameof(CanCancelStoreQuery))]
    private void CancelStoreQuery()
    {
        _storeQueryCts?.Cancel();
        AddLog("正在取消商店查询…");
    }
}
