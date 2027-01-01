using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SteamNameHelper.App.Services;
using SteamNameHelper.Core;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.ViewModels;

/// <summary>
/// 主窗口 ViewModel：Steam 定位、扫描、筛选统计、设置持久化与操作日志。
/// 汉化/撤销/商店查询见 MainViewModel.Apply.cs，导入导出/备份见 MainViewModel.Data.cs。
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly Dispatcher _dispatcher;
    private readonly CoreGateway _gateway;
    private readonly BackupService _backupService;
    private readonly ApplyService _applyService;
    private readonly LastApplyStore _lastApplyStore;
    private readonly List<GameRowViewModel> _allRows = [];

    private Dictionary<uint, string> _customNames = [];
    private Dictionary<uint, StoreCacheEntry> _storeCacheEntries = [];
    private readonly object _storeCacheGate = new();
    private Dictionary<uint, AppliedRecord> _appliedState = [];
    private DisplayMode _displayMode = DisplayMode.ChineseOnly;
    private bool _loading = true;
    private CancellationTokenSource? _storeQueryCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SteamPathDisplay))]
    private string _steamPath = string.Empty;

    [ObservableProperty]
    private string _steamPathInput = string.Empty;

    [ObservableProperty]
    private bool _isDemoMode;

    [ObservableProperty]
    private bool _autoScanOnStart;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplySelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoLastApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(QueryStoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(QueryStoreSingleCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _busyText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplySelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(QueryStoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelStoreQueryCommand))]
    [NotifyCanExecuteChangedFor(nameof(QueryStoreSingleCommand))]
    private bool _isQuerying;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(QueryStoreSingleCommand))]
    [NotifyCanExecuteChangedFor(nameof(QueryStoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplySelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoLastApplyCommand))]
    private bool _isQueryingSingle;

    [ObservableProperty]
    private string _singleQueryStatusText = string.Empty;

    [ObservableProperty]
    private int _storeProgressValue;

    [ObservableProperty]
    private int _storeProgressMax = 1;

    [ObservableProperty]
    private string _storeProgressText = string.Empty;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _selectedFilter = "全部";

    [ObservableProperty]
    private string _selectedSort = "状态";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(QueryStoreSingleCommand))]
    private GameRowViewModel? _selectedGame;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _localizedCount;

    [ObservableProperty]
    private int _notLocalizedCount;

    [ObservableProperty]
    private int _noTranslationCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverwritten))]
    [NotifyPropertyChangedFor(nameof(OverwrittenMessage))]
    private int _overwrittenCount;

    [ObservableProperty]
    private bool _isInfoOpen;

    [ObservableProperty]
    private string _infoTitle = string.Empty;

    [ObservableProperty]
    private string _infoMessage = string.Empty;

    [ObservableProperty]
    private InfoBarSeverity _infoSeverity = InfoBarSeverity.Informational;

    [ObservableProperty]
    private bool _hasScanError;

    [ObservableProperty]
    private string _scanErrorMessage = string.Empty;

    [ObservableProperty]
    private bool _showEmptyState = true;

    [ObservableProperty]
    private bool _showNoFilterResult;

    [ObservableProperty]
    private BackupRowViewModel? _selectedBackup;

    [ObservableProperty]
    private bool _hasBackups;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoLastApplyCommand))]
    private bool _hasLastApply;

    public MainViewModel()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        Directory.CreateDirectory(CrashLog.DataDirectory);
        _gateway = new CoreGateway(CrashLog.DataDirectory);
        _backupService = new BackupService(CrashLog.DataDirectory);
        _applyService = new ApplyService(_backupService);
        _lastApplyStore = new LastApplyStore(CrashLog.DataDirectory);

        LoadPersistedState();
        ResolveInitialSteamPath();
        RefreshBackups();
        UpdateLastApplyState();
        UpdateEmptyState();
        _loading = false;
        AddLog("应用启动完成。");
    }

    public ObservableCollection<GameRowViewModel> FilteredGames { get; } = [];

    public ObservableCollection<BackupRowViewModel> Backups { get; } = [];

    public ObservableCollection<string> LogLines { get; } = [];

    public IReadOnlyList<string> FilterOptions { get; } =
        ["全部", "已汉化", "未汉化", "无译名", "被覆盖"];

    public IReadOnlyList<string> SortOptions { get; } = ["状态", "名称", "AppId"];

    public string SteamPathDisplay =>
        string.IsNullOrWhiteSpace(SteamPath) ? "未设置 Steam 目录" : SteamPath;

    public bool HasOverwritten => OverwrittenCount > 0;

    public string OverwrittenMessage =>
        $"检测到 {OverwrittenCount} 个游戏的汉化名称已被覆盖（可能由 Steam 更新引起），可重新应用汉化。";

    public string EmptyStateText => IsDemoMode
        ? "演示模式下暂无数据。"
        : "暂无游戏数据。请先选择 Steam 目录并扫描，或开启演示模式查看示例数据。";

    public int SelectedCount => _allRows.Count(row => row.IsSelected);

    public string DataDirectory => CrashLog.DataDirectory;

    public string CrashLogPath => CrashLog.CrashLogPath;

    public string AppVersion => CrashLog.AppVersion;

    public int BuiltInCount
    {
        get
        {
            try
            {
                return BuiltInNames.Count;
            }
            catch
            {
                return 0;
            }
        }
    }

    /// <summary>显示模式：中英双语开关（工具栏）与设置页单选共用。</summary>
    public bool IsBilingual
    {
        get => _displayMode == DisplayMode.Bilingual;
        set => SetDisplayMode(value ? DisplayMode.Bilingual : DisplayMode.ChineseOnly);
    }

    public bool IsChineseOnly
    {
        get => _displayMode == DisplayMode.ChineseOnly;
        set
        {
            if (value)
            {
                SetDisplayMode(DisplayMode.ChineseOnly);
            }
        }
    }

    /// <summary>窗口 Loaded 后调用：按设置决定演示数据或自动扫描，重活不阻塞首帧。</summary>
    public async Task InitializeAsync()
    {
        try
        {
            if (IsDemoMode)
            {
                LoadDemoGames();
                ShowInfo("演示模式", "当前显示示例数据，不会写入任何 Steam 文件。", InfoBarSeverity.Informational);
                return;
            }

            if (string.IsNullOrWhiteSpace(SteamPath))
            {
                ShowInfo("未检测到 Steam", "未能从注册表定位 Steam，请手动选择 Steam 目录，或开启演示模式。", InfoBarSeverity.Warning);
                return;
            }

            if (!IsValidSteamRoot(SteamPath))
            {
                HasScanError = true;
                ScanErrorMessage = $"Steam 目录无效：{SteamPath}。请重新选择包含 steam.exe 与 steamapps 的目录。";
                ShowInfo("Steam 目录无效", ScanErrorMessage, InfoBarSeverity.Error);
                AddLog($"Steam 目录无效：{SteamPath}");
                return;
            }

            if (AutoScanOnStart)
            {
                await ScanInternalAsync();
            }
            else
            {
                ShowInfo("已定位 Steam", "点击「扫描」读取游戏库，或在设置中开启启动自动扫描。", InfoBarSeverity.Informational);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex, "MainViewModel.InitializeAsync");
            ShowInfo("初始化失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"初始化失败：{ex.Message}");
        }
    }

    /// <summary>窗口关闭时取消进行中的商店查询。</summary>
    public void Shutdown()
    {
        try
        {
            _storeQueryCts?.Cancel();
        }
        catch
        {
            // 关闭阶段忽略取消异常。
        }
    }

    private void LoadPersistedState()
    {
        AppSettings? settings = null;
        try
        {
            settings = _gateway.LoadSettings();
        }
        catch (Exception ex)
        {
            AddLog($"读取设置失败，使用默认设置：{ex.Message}");
        }

        try
        {
            _customNames = _gateway.LoadCustomNames() ?? [];
        }
        catch (Exception ex)
        {
            AddLog($"读取自定义译名失败：{ex.Message}");
        }

        try
        {
            _storeCacheEntries = _gateway.LoadStoreCacheEntries() ?? [];
        }
        catch (Exception ex)
        {
            AddLog($"读取商店译名缓存失败：{ex.Message}");
        }

        try
        {
            _appliedState = _gateway.LoadAppliedState() ?? [];
        }
        catch (Exception ex)
        {
            AddLog($"读取已应用状态失败：{ex.Message}");
        }

        if (settings is not null)
        {
            _displayMode = settings.DisplayMode;
            AutoScanOnStart = settings.AutoScanOnStart;
            IsDemoMode = settings.DemoMode;
            SteamPath = SteamLocator.NormalizePath(settings.SteamPath) ?? string.Empty;
        }
    }

    private void ResolveInitialSteamPath()
    {
        if (!string.IsNullOrWhiteSpace(SteamPath) && IsValidSteamRoot(SteamPath))
        {
            return;
        }

        var detected = SteamLocator.DetectSteamPath();
        if (!string.IsNullOrWhiteSpace(detected) && IsValidSteamRoot(detected))
        {
            SteamPath = detected;
            AddLog($"已从注册表定位 Steam：{detected}");
        }
        else if (string.IsNullOrWhiteSpace(SteamPath) && !string.IsNullOrWhiteSpace(detected))
        {
            // 保留候选路径供用户确认，InitializeAsync 会给出无效提示。
            SteamPath = detected;
        }
    }

    private static bool IsValidSteamRoot(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && SteamPaths.IsValidSteamRoot(path);
        }
        catch
        {
            return false;
        }
    }

    private void SetDisplayMode(DisplayMode mode)
    {
        if (_displayMode == mode)
        {
            return;
        }

        _displayMode = mode;
        OnPropertyChanged(nameof(IsBilingual));
        OnPropertyChanged(nameof(IsChineseOnly));
        if (!_loading)
        {
            SaveSettings();
            RefreshRows();
            AddLog(mode == DisplayMode.Bilingual ? "显示模式切换为中英双语。" : "显示模式切换为纯中文。");
        }
    }

    private void SaveSettings()
    {
        try
        {
            _gateway.SaveSettings(new AppSettings
            {
                SteamPath = string.IsNullOrWhiteSpace(SteamPath) ? null : SteamPath,
                DisplayMode = _displayMode,
                AutoScanOnStart = AutoScanOnStart,
                DemoMode = IsDemoMode,
            });
        }
        catch (Exception ex)
        {
            AddLog($"保存设置失败：{ex.Message}");
        }
    }

    partial void OnSteamPathChanged(string value)
    {
        SteamPathInput = value;
        if (!_loading)
        {
            SaveSettings();
        }
    }

    partial void OnAutoScanOnStartChanged(bool value)
    {
        if (!_loading)
        {
            SaveSettings();
            AddLog(value ? "已开启启动自动扫描。" : "已关闭启动自动扫描。");
        }
    }

    partial void OnIsDemoModeChanged(bool value)
    {
        OnPropertyChanged(nameof(EmptyStateText));
        if (_loading)
        {
            return;
        }

        SaveSettings();
        if (value)
        {
            LoadDemoGames();
            ShowInfo("演示模式", "当前显示示例数据，汉化、还原与商店查询仅模拟，不会写入 Steam 文件。", InfoBarSeverity.Informational);
        }
        else
        {
            AddLog("已关闭演示模式。");
            ClearGames();
            if (IsValidSteamRoot(SteamPath))
            {
                _ = ScanInternalAsync();
            }
            else
            {
                ShowInfo("已退出演示模式", "请选择有效的 Steam 目录并扫描。", InfoBarSeverity.Informational);
            }
        }
    }

    partial void OnSelectedGameChanged(GameRowViewModel? value)
    {
        if (!IsQueryingSingle)
        {
            SingleQueryStatusText = string.Empty;
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedSortChanged(string value) => ApplyFilter();

    private bool CanScan() => !IsBusy && !IsQuerying && !IsQueryingSingle;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        if (IsDemoMode)
        {
            LoadDemoGames();
            return;
        }

        await ScanInternalAsync();
    }

    /// <summary>真实扫描。内部捕获全部异常并反映到界面，不向上抛。</summary>
    private async Task ScanInternalAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SteamPath))
        {
            HasScanError = true;
            ScanErrorMessage = "尚未设置 Steam 目录，请先选择目录或开启演示模式。";
            ShowInfo("无法扫描", ScanErrorMessage, InfoBarSeverity.Warning);
            return;
        }

        if (!IsValidSteamRoot(SteamPath))
        {
            HasScanError = true;
            ScanErrorMessage = $"Steam 目录无效：{SteamPath}。请选择包含 steam.exe 与 steamapps 的目录。";
            ShowInfo("Steam 目录无效", ScanErrorMessage, InfoBarSeverity.Error);
            AddLog($"扫描中止，目录无效：{SteamPath}");
            return;
        }

        IsBusy = true;
        BusyText = "正在扫描游戏库…";
        HasScanError = false;
        try
        {
            var root = SteamPath;
            var result = await Task.Run(() => CoreGateway.ScanLibrary(root));
            foreach (var warning in result.Warnings)
            {
                AddLog($"扫描警告：{warning}");
            }

            SetGames(result.Games);
            var stats = result.Statistics;
            string filteredText = stats.FilteredNonGameCount > 0
                ? $"；已过滤非游戏 {stats.FilteredNonGameCount} 个（{stats.DescribeFiltered()}）"
                : "；已过滤非游戏 0 个";
            AddLog($"扫描完成：游戏 {stats.GameCount} 个{filteredText}，{result.LibraryPaths.Count} 个库目录，appinfo 版本 {result.AppInfoVersion}。");
            if (OverwrittenCount > 0)
            {
                AddLog($"检测到 {OverwrittenCount} 个游戏的汉化名称已被覆盖。");
            }
        }
        catch (SteamDataException ex)
        {
            HasScanError = true;
            ScanErrorMessage = $"扫描失败：{ex.Message}";
            ShowInfo("扫描失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"扫描失败：{ex.Message}");
        }
        catch (Exception ex)
        {
            HasScanError = true;
            ScanErrorMessage = $"扫描失败：{ex.Message}";
            ShowInfo("扫描失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"扫描失败：{ex.Message}");
            CrashLog.Write(ex, "MainViewModel.ScanInternalAsync");
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
            UpdateEmptyState();
        }
    }

    private void LoadDemoGames()
    {
        try
        {
            SetGames(DemoData.CreateGames());
            HasScanError = false;
            AddLog($"已载入演示数据：共 {TotalCount} 个示例游戏。");
        }
        catch (Exception ex)
        {
            ShowInfo("演示数据载入失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"演示数据载入失败：{ex.Message}");
        }
        finally
        {
            UpdateEmptyState();
        }
    }

    private void ClearGames()
    {
        SetGames([]);
        UpdateEmptyState();
    }

    private void SetGames(IReadOnlyList<GameEntry> games)
    {
        foreach (var row in _allRows)
        {
            row.PropertyChanged -= OnRowPropertyChanged;
        }

        _allRows.Clear();
        foreach (var game in games)
        {
            var row = new GameRowViewModel(game);
            row.PropertyChanged += OnRowPropertyChanged;
            _allRows.Add(row);
        }

        RefreshRows();
        SelectedGame = FilteredGames.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedCount));
        ApplySelectedCommand.NotifyCanExecuteChanged();
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GameRowViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(SelectedCount));
            ApplySelectedCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>译名来源或显示模式变化后刷新全部行、统计与筛选结果。</summary>
    private void RefreshRows()
    {
        Dictionary<uint, string> storeNames;
        lock (_storeCacheGate)
        {
            storeNames = _storeCacheEntries
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Value.ChineseName))
                .ToDictionary(pair => pair.Key, pair => pair.Value.ChineseName!);
        }

        var resolver = new NameResolver(_customNames, storeNames);
        foreach (var row in _allRows)
        {
            row.Refresh(resolver, _displayMode, _appliedState);
        }

        UpdateStatistics();
        ApplyFilter();
    }

    private void UpdateStatistics()
    {
        TotalCount = _allRows.Count;
        LocalizedCount = _allRows.Count(row => row.Status == GameStatus.Localized);
        NotLocalizedCount = _allRows.Count(row => row.Status == GameStatus.NotLocalized);
        NoTranslationCount = _allRows.Count(row => row.Status == GameStatus.NoTranslation);
        OverwrittenCount = _allRows.Count(row => row.Status == GameStatus.Overwritten);
    }

    private void ApplyFilter()
    {
        IEnumerable<GameRowViewModel> query = _allRows;
        query = SelectedFilter switch
        {
            "已汉化" => query.Where(row => row.Status == GameStatus.Localized),
            "未汉化" => query.Where(row => row.Status == GameStatus.NotLocalized),
            "无译名" => query.Where(row => row.Status == GameStatus.NoTranslation),
            "被覆盖" => query.Where(row => row.Status == GameStatus.Overwritten),
            _ => query,
        };

        var keyword = SearchText?.Trim();
        if (!string.IsNullOrEmpty(keyword))
        {
            query = query.Where(row =>
                row.CurrentName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || row.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || (row.ChineseName?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
                || (row.EnglishName?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
                || row.AppId.ToString().Contains(keyword, StringComparison.Ordinal));
        }

        query = SelectedSort switch
        {
            "名称" => query.OrderBy(row => row.CurrentName, StringComparer.OrdinalIgnoreCase),
            "AppId" => query.OrderBy(row => row.AppId),
            _ => query
                .OrderBy(row => StatusSortOrder(row.Status))
                .ThenBy(row => row.CurrentName, StringComparer.OrdinalIgnoreCase),
        };

        var selected = SelectedGame;
        FilteredGames.Clear();
        foreach (var row in query)
        {
            FilteredGames.Add(row);
        }

        if (selected is not null && !FilteredGames.Contains(selected))
        {
            SelectedGame = FilteredGames.FirstOrDefault();
        }

        UpdateEmptyState();
    }

    private static int StatusSortOrder(GameStatus status) => status switch
    {
        GameStatus.Overwritten => 0,
        GameStatus.NotLocalized => 1,
        GameStatus.NoTranslation => 2,
        _ => 3,
    };

    private void UpdateEmptyState()
    {
        ShowEmptyState = !IsBusy && _allRows.Count == 0;
        ShowNoFilterResult = _allRows.Count > 0 && FilteredGames.Count == 0;
        OnPropertyChanged(nameof(EmptyStateText));
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var row in FilteredGames)
        {
            row.IsSelected = true;
        }
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var row in _allRows)
        {
            row.IsSelected = false;
        }
    }

    [RelayCommand]
    private void SelectNotLocalized()
    {
        foreach (var row in FilteredGames)
        {
            row.IsSelected = row.Status == GameStatus.NotLocalized;
        }
    }

    [RelayCommand]
    private void SelectOverwritten()
    {
        SelectedFilter = "被覆盖";
        foreach (var row in _allRows)
        {
            row.IsSelected = row.Status == GameStatus.Overwritten;
        }

        AddLog($"已选中 {SelectedCount} 个被覆盖的游戏。");
    }

    [RelayCommand]
    private void ChooseSteamPath()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 Steam 安装目录",
        };
        if (!string.IsNullOrWhiteSpace(SteamPath) && Directory.Exists(SteamPath))
        {
            dialog.InitialDirectory = SteamPath;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        UseSteamPath(dialog.FolderName, "已选择 Steam 目录");
    }

    [RelayCommand]
    private void AutoDetectSteamPath()
    {
        var detected = SteamLocator.DetectSteamPath();
        if (string.IsNullOrWhiteSpace(detected))
        {
            ShowInfo("自动检测失败", "未在注册表中找到 Steam 安装路径，请手动选择目录。", InfoBarSeverity.Warning);
            AddLog("自动检测 Steam 目录失败：注册表无记录。");
            return;
        }

        UseSteamPath(detected, "已自动检测到 Steam 目录");
    }

    [RelayCommand]
    private void ApplySteamPathInput()
    {
        var path = SteamLocator.NormalizePath(SteamPathInput);
        if (path is null)
        {
            ShowInfo("路径为空", "请输入 Steam 安装目录路径。", InfoBarSeverity.Warning);
            return;
        }

        UseSteamPath(path, "已设置 Steam 目录");
    }

    private void UseSteamPath(string path, string logPrefix)
    {
        var normalized = SteamLocator.NormalizePath(path) ?? path;
        if (!IsValidSteamRoot(normalized))
        {
            HasScanError = true;
            ScanErrorMessage = $"所选目录不是有效的 Steam 根目录：{normalized}。请选择包含 steam.exe 与 steamapps 的目录。";
            ShowInfo("Steam 目录无效", ScanErrorMessage, InfoBarSeverity.Error);
            AddLog($"Steam 目录无效，未保存：{normalized}");
            return;
        }

        SteamPath = normalized;
        HasScanError = false;
        AddLog($"{logPrefix}：{normalized}");
        if (IsDemoMode)
        {
            // 关闭演示模式的副作用即按新路径扫描，避免重复触发。
            IsDemoMode = false;
        }
        else
        {
            _ = ScanInternalAsync();
        }
    }

    private void UpdateLastApplyState()
    {
        try
        {
            HasLastApply = _lastApplyStore.Load() is { Items.Count: > 0 };
        }
        catch (Exception ex)
        {
            HasLastApply = false;
            AddLog($"读取上次应用记录失败：{ex.Message}");
        }
    }

    internal void ShowInfo(string title, string message, InfoBarSeverity severity)
    {
        InfoTitle = title;
        InfoMessage = message;
        InfoSeverity = severity;
        IsInfoOpen = true;
    }

    internal void AddLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (_dispatcher.CheckAccess())
        {
            LogLines.Add(line);
        }
        else
        {
            _dispatcher.BeginInvoke(() => LogLines.Add(line));
        }
    }
}
