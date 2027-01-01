using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SteamNameHelper.App.Services;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.ViewModels;

/// <summary>
/// 应用内检查更新：启动时自动检查（设置可关闭）与设置页手动检查。
/// 仅请求 GitHub Releases 接口；无新版或网络失败时自动检查静默，手动检查友好提示。
/// </summary>
public partial class MainViewModel
{
    [ObservableProperty]
    private bool _checkForUpdatesOnStart = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    private bool _isCheckingUpdate;

    [ObservableProperty]
    private bool _hasUpdate;

    [ObservableProperty]
    private string _updateStatusText = "尚未检查更新。";

    private string? _updateDownloadUrl;

    partial void OnCheckForUpdatesOnStartChanged(bool value)
    {
        if (!_loading)
        {
            SaveSettings();
            AddLog(value ? "已开启启动时检查更新。" : "已关闭启动时检查更新。");
        }
    }

    /// <summary>启动时自动检查：不阻塞初始化，无新版/失败均静默（仅记日志）。</summary>
    private async Task CheckForUpdatesOnStartAsync()
    {
        if (!CheckForUpdatesOnStart)
        {
            return;
        }

        await CheckForUpdatesInternalAsync(manual: false);
    }

    private bool CanCheckForUpdates() => !IsCheckingUpdate;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private Task CheckForUpdatesAsync() => CheckForUpdatesInternalAsync(manual: true);

    private async Task CheckForUpdatesInternalAsync(bool manual)
    {
        if (IsCheckingUpdate)
        {
            return;
        }

        IsCheckingUpdate = true;
        if (manual)
        {
            UpdateStatusText = "正在检查更新…";
        }

        try
        {
            var result = await UpdateCheckService.CheckAsync();
            _updateDownloadUrl = result.DownloadUrl;
            HasUpdate = result.HasUpdate;
            if (result.HasUpdate)
            {
                UpdateStatusText =
                    $"发现新版本 {result.LatestTag}（当前 {AppVersion}），点击「打开下载页」获取最新版。";
                AddLog($"检查更新：发现新版本 {result.LatestTag}（当前 {AppVersion}）。");
                ShowInfo(
                    "发现新版本",
                    $"最新版 {result.LatestTag} 已发布（当前 {AppVersion}），可在设置页打开下载页更新。",
                    InfoBarSeverity.Informational);
            }
            else
            {
                UpdateStatusText = $"已是最新版本（当前 {AppVersion}）。";
                AddLog($"检查更新：已是最新版本（当前 {AppVersion}，最新 {result.LatestTag ?? "未知"}）。");
                if (manual)
                {
                    ShowInfo("已是最新版本", UpdateStatusText, InfoBarSeverity.Success);
                }
            }
        }
        catch (Exception ex)
        {
            // 自动检查失败静默（离线/限速不打扰）；手动检查给出友好提示。
            UpdateStatusText = "检查更新失败，请确认网络后重试。";
            AddLog($"检查更新失败：{ex.Message}");
            if (manual)
            {
                ShowInfo("检查更新失败", "无法连接 GitHub，请确认网络后重试。", InfoBarSeverity.Warning);
            }
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    private void OpenUpdateDownloadPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _updateDownloadUrl ?? UpdateCheckService.ReleasesPageUrl,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowInfo("打开失败", $"无法打开下载页：{ex.Message}", InfoBarSeverity.Error);
            AddLog($"打开更新下载页失败：{ex.Message}");
        }
    }
}
