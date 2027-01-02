using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SteamNameHelper.App.Services;
using SteamNameHelper.Core;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.ViewModels;

/// <summary>
/// 主窗口 ViewModel：Steam 定位、扫描、筛选统计、设置持久化与操作日志。
/// 汉化/撤销见 MainViewModel.Apply.cs，导入导出/备份见 MainViewModel.Data.cs。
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
    private Dictionary<uint, AppliedRecord> _appliedState = [];
    private DisplayMode _displayMode = DisplayMode.ChineseOnly;
    private AppTheme _theme = AppTheme.Dark;
    private ChineseScript _script = ChineseScript.Simplified;
    private bool _loading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SteamPathDisplay))]
    private string _steamPath = string.Empty;

    [ObservableProperty]
    private string _steamPathInput = string.Empty;

    [ObservableProperty]
    private bool _autoScanOnStart;

    [ObservableProperty]
    private bool _autoRepairOnLogon;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackupPolicyText))]
    private int _backupRetentionCount = 10;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplySelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoLastApplyCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _busyText = string.Empty;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _selectedFilter = "全部";

    [ObservableProperty]
    private string _selectedSort = "名称";

    [ObservableProperty]
    private GameRowViewModel? _selectedGame;

    [ObservableProperty]
    private bool _showCoverArt = true;

    [ObservableProperty]
    private BitmapImage? _coverImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGames))]
    [NotifyPropertyChangedFor(nameof(LocalizedPercent))]
    [NotifyPropertyChangedFor(nameof(LocalizedProgressText))]
    private int _totalCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocalizedPercent))]
    [NotifyPropertyChangedFor(nameof(LocalizedProgressText))]
    private int _localizedCount;

    [ObservableProperty]
    private int _notLocalizedCount;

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
        ApplyTheme();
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

    /// <summary>日志时间轴行（与 LogLines 同步，LogLines 保留原始文本供复制）。</summary>
    public ObservableCollection<LogRowViewModel> LogEntries { get; } = [];

    public bool HasLogEntries => LogEntries.Count > 0;

    public IReadOnlyList<string> FilterOptions { get; } =
        ["全部", "已汉化", "未汉化"];

    public IReadOnlyList<string> SortOptions { get; } = ["名称", "AppId"];

    public string SteamPathDisplay =>
        string.IsNullOrWhiteSpace(SteamPath) ? "未设置 Steam 目录" : SteamPath;

    public bool HasOverwritten => OverwrittenCount > 0;

    /// <summary>侧边栏汉化进度卡（真实扫描数据；未扫描时不显示）。</summary>
    public bool HasGames => TotalCount > 0;

    public double LocalizedPercent =>
        TotalCount > 0 ? LocalizedCount * 100.0 / TotalCount : 0;

    public string LocalizedProgressText => $"已汉化 {LocalizedCount} / {TotalCount}";

    public string OverwrittenMessage =>
        $"检测到 {OverwrittenCount} 个游戏未汉化（可能由 Steam 更新引起），可重新汉化。";

    public string EmptyStateText =>
        "暂无游戏数据。未检测到 Steam 时，请点击下方「选择 Steam 目录」手动选择 Steam 安装目录" +
        "（包含 steam.exe 与 steamapps 的文件夹），随后自动扫描；也可在「设置」页修改目录。";

    public int SelectedCount => _allRows.Count(row => row.IsSelected);

    public string DataDirectory => CrashLog.DataDirectory;

    public string CrashLogPath => CrashLog.CrashLogPath;

    public string AppVersion => CrashLog.AppVersion;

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

    /// <summary>浅色模式（设置页单选），选择持久化到 settings.json（theme=Light）。</summary>
    public bool IsLightTheme
    {
        get => _theme == AppTheme.Light;
        set => SetTheme(value ? AppTheme.Light : AppTheme.Dark);
    }

    public bool IsDarkTheme
    {
        get => _theme == AppTheme.Dark;
        set
        {
            if (value)
            {
                SetTheme(AppTheme.Dark);
            }
        }
    }

    /// <summary>繁体显示（设置页单选）：拟显示名转繁体，持久化。</summary>
    public bool IsTraditional
    {
        get => _script == ChineseScript.Traditional;
        set => SetScript(value ? ChineseScript.Traditional : ChineseScript.Simplified);
    }

    public bool IsSimplified
    {
        get => _script == ChineseScript.Simplified;
        set
        {
            if (value)
            {
                SetScript(ChineseScript.Simplified);
            }
        }
    }

    private void SetScript(ChineseScript script)
    {
        if (_script == script)
        {
            return;
        }

        _script = script;
        OnPropertyChanged(nameof(IsTraditional));
        OnPropertyChanged(nameof(IsSimplified));
        if (!_loading)
        {
            SaveSettings();
            RefreshRows();
            AddLog(script == ChineseScript.Traditional
                ? "显示脚本切换为繁体中文。"
                : "显示脚本切换为简体中文。");
        }
    }

    /// <summary>备份自动清理策略说明（备份页与设置页共用）。</summary>
    public string BackupPolicyText => BackupRetentionCount > 0
        ? $"自动清理：保留最近 {BackupRetentionCount} 次备份，超限删最旧（最近一次永不清理）。"
        : "自动清理：已关闭，备份全部保留。";

    private void SetTheme(AppTheme theme)
    {
        if (_theme == theme)
        {
            return;
        }

        _theme = theme;
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsDarkTheme));
        ApplyTheme();
        if (!_loading)
        {
            SaveSettings();
            AddLog(theme == AppTheme.Light ? "已切换为浅色模式。" : "已切换为深色模式。");
        }
    }

    /// <summary>用 WPF-UI 主题机制切换浅色/深色资源字典；背景保持纯色以保证文字对比度。</summary>
    private void ApplyTheme()
    {
        try
        {
            ApplicationThemeManager.Apply(
                _theme == AppTheme.Light ? ApplicationTheme.Light : ApplicationTheme.Dark,
                WindowBackdropType.None,
                updateAccent: false);
            // 设计系统主色令牌 #2563EB：锁定 WPF-UI 强调色，避免跟随系统
            // 浅蓝导致主按钮偏色；悬停/按下用同色系深一档（#1D4ED8/#1E40AF）。
            ApplicationAccentColorManager.Apply(
                Color.FromRgb(0x25, 0x63, 0xEB),
                Color.FromRgb(0x1D, 0x4E, 0xD8),
                Color.FromRgb(0x25, 0x63, 0xEB),
                Color.FromRgb(0x1E, 0x40, 0xAF));
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex, "MainViewModel.ApplyTheme");
            AddLog($"切换主题失败：{ex.Message}");
        }
    }

    /// <summary>窗口 Loaded 后调用：按设置自动扫描，重活不阻塞首帧。</summary>
    public async Task InitializeAsync()
    {
        if (SmokeTest.IsSmokeMode)
        {
            // 冒烟模式不联网、不扫描，只验证界面加载。
            return;
        }

        // 检查更新与扫描并行，不阻塞首帧；失败静默。
        _ = CheckForUpdatesOnStartAsync();
        try
        {
            if (string.IsNullOrWhiteSpace(SteamPath))
            {
                ShowInfo("未检测到 Steam", "未能从注册表定位 Steam，请在游戏库页点击「选择 Steam 目录」手动选择安装目录。", InfoBarSeverity.Warning);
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
            _appliedState = _gateway.LoadAppliedState() ?? [];
        }
        catch (Exception ex)
        {
            AddLog($"读取已应用状态失败：{ex.Message}");
        }

        if (settings is not null)
        {
            _displayMode = settings.DisplayMode;
            _theme = settings.Theme;
            AutoScanOnStart = settings.AutoScanOnStart;
            CheckForUpdatesOnStart = settings.CheckForUpdatesOnStart;
            _script = settings.Script;
            AutoRepairOnLogon = settings.AutoRepairOnLogon;
            BackupRetentionCount = settings.BackupRetentionCount;
            ShowCoverArt = settings.ShowCoverArt;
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
                CheckForUpdatesOnStart = CheckForUpdatesOnStart,
                Theme = _theme,
                Script = _script,
                AutoRepairOnLogon = AutoRepairOnLogon,
                BackupRetentionCount = BackupRetentionCount,
                ShowCoverArt = ShowCoverArt,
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

    partial void OnAutoRepairOnLogonChanged(bool value)
    {
        if (_loading)
        {
            return;
        }

        SaveSettings();
        string? error = value
            ? AutoRepairService.RegisterTask()
            : AutoRepairService.UnregisterTask();
        if (error is null)
        {
            AddLog(value
                ? "已开启登录时自动修复（计划任务已注册，登录后无界面运行）。"
                : "已关闭登录时自动修复（计划任务已删除）。");
        }
        else
        {
            AddLog($"计划任务{(value ? "注册" : "删除")}失败：{error}");
            ShowInfo("计划任务操作失败", error, InfoBarSeverity.Warning);
        }
    }

    partial void OnBackupRetentionCountChanged(int value)
    {
        if (_loading)
        {
            return;
        }

        SaveSettings();
        CleanupBackups();
        AddLog(BackupPolicyText);
    }

    /// <summary>按保留策略清理旧备份并刷新列表；失败只记日志不打扰。</summary>
    internal void CleanupBackups()
    {
        try
        {
            IReadOnlyList<string> cleaned = _backupService.CleanupOldBackups(BackupRetentionCount);
            if (cleaned.Count > 0)
            {
                AddLog($"已自动清理旧备份 {cleaned.Count} 份（保留最近 {BackupRetentionCount} 次）。");
                RefreshBackups();
            }
        }
        catch (Exception ex)
        {
            AddLog($"自动清理旧备份失败：{ex.Message}");
        }
    }

    partial void OnShowCoverArtChanged(bool value)
    {
        if (_loading)
        {
            return;
        }

        SaveSettings();
        AddLog(value ? "已开启游戏封面图。" : "已关闭游戏封面图，不再联网取图。");
        _ = LoadCoverAsync(SelectedGame);
    }

    partial void OnSelectedGameChanged(GameRowViewModel? value) => _ = LoadCoverAsync(value);

    private int _coverRequestId;

    /// <summary>选中游戏时异步加载封面图；快速切换时以最后一次请求为准，失败占位不报错。</summary>
    private async Task LoadCoverAsync(GameRowViewModel? game)
    {
        var requestId = ++_coverRequestId;
        CoverImage = null;
        if (game is null || !ShowCoverArt)
        {
            return;
        }

        var bytes = await CoverArtService.GetCoverAsync(
            game.AppId, SteamPath, CrashLog.DataDirectory,
            allowDownload: !SmokeTest.IsSmokeMode);
        if (bytes is null || requestId != _coverRequestId)
        {
            return;
        }

        try
        {
            var image = new BitmapImage();
            using var stream = new MemoryStream(bytes);
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            if (requestId == _coverRequestId)
            {
                CoverImage = image;
            }
        }
        catch
        {
            // 图片损坏时占位显示。
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedSortChanged(string value) => ApplyFilter();

    private bool CanScan() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task ScanAsync() => ScanInternalAsync();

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
            ScanErrorMessage = "尚未设置 Steam 目录，请先手动选择 Steam 安装目录。";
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
            AddLog($"总数构成：{stats.DescribeComposition()}。若与 Steam 入库数不一致，请把本行发给开发者核对。");
            if (OverwrittenCount > 0)
            {
                AddLog($"检测到 {OverwrittenCount} 个游戏未汉化。");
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
        var resolver = new NameResolver(_customNames);
        foreach (var row in _allRows)
        {
            row.Refresh(resolver, _displayMode, _appliedState, _script);
        }

        UpdateStatistics();
        ApplyFilter();
    }

    private void UpdateStatistics()
    {
        TotalCount = _allRows.Count;
        LocalizedCount = _allRows.Count(row => row.Status == GameStatus.Localized);
        NotLocalizedCount = _allRows.Count(row => row.Status != GameStatus.Localized);
        OverwrittenCount = _allRows.Count(row => row.Status == GameStatus.Overwritten);
    }

    private void ApplyFilter()
    {
        IEnumerable<GameRowViewModel> query = _allRows;
        query = SelectedFilter switch
        {
            "已汉化" => query.Where(row => row.Status == GameStatus.Localized),
            // 未汉化含内部细分状态，界面统一显示未汉化。
            "未汉化" => query.Where(row => row.Status != GameStatus.Localized),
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
                || row.AppId.ToString().Contains(keyword, StringComparison.Ordinal)
                || PinyinSearch.MatchesIndex(row.PinyinIndex, keyword));
        }

        query = SelectedSort switch
        {
            "AppId" => query.OrderBy(row => row.AppId),
            _ => query.OrderBy(row => row.CurrentName, StringComparer.OrdinalIgnoreCase),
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

    private void UpdateEmptyState()
    {
        ShowEmptyState = !IsBusy && _allRows.Count == 0;
        ShowNoFilterResult = _allRows.Count > 0 && FilteredGames.Count == 0;
        OnPropertyChanged(nameof(EmptyStateText));
    }

    [RelayCommand]
    private void CloseDetail() => SelectedGame = null;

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
        SelectedFilter = "未汉化";
        foreach (var row in _allRows)
        {
            row.IsSelected = row.Status == GameStatus.Overwritten;
        }

        AddLog($"已选中 {SelectedCount} 个未汉化的游戏。");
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
        _ = ScanInternalAsync();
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

    private DispatcherTimer? _infoTimer;

    internal void ShowInfo(string title, string message, InfoBarSeverity severity)
    {
        InfoTitle = title;
        InfoMessage = message;
        InfoSeverity = severity;
        IsInfoOpen = true;
        // 成功/提示横幅数秒后自动消失，不跨页常驻；警告/错误保留到
        // 用户手动关闭，避免重要信息一闪而过。手动关闭同样停表。
        _infoTimer?.Stop();
        if (severity is InfoBarSeverity.Success or InfoBarSeverity.Informational)
        {
            _infoTimer ??= CreateInfoTimer();
            _infoTimer.Start();
        }
    }

    private DispatcherTimer CreateInfoTimer()
    {
        var timer = new DispatcherTimer(
            TimeSpan.FromSeconds(6), DispatcherPriority.Normal,
            (_, _) =>
            {
                _infoTimer?.Stop();
                IsInfoOpen = false;
            },
            _dispatcher);
        return timer;
    }

    partial void OnIsInfoOpenChanged(bool value)
    {
        if (!value)
        {
            _infoTimer?.Stop();
        }
    }

    /// <summary>切页时收起成功/提示横幅，警告/错误保留。</summary>
    internal void OnNavigated()
    {
        if (InfoSeverity is InfoBarSeverity.Success or InfoBarSeverity.Informational)
        {
            IsInfoOpen = false;
        }
    }

    /// <summary>
    /// 冒烟截图示例数据（仅 --smoke-test 调用，隔离临时目录）：
    /// 中英文名、已汉化/未汉化混合、备份记录与日志条目，
    /// 让浅/深四页截图能核对真实数据下的控件外观。封面为程序生成示例图。
    /// </summary>
    internal void SeedSmokeSampleData()
    {
        SteamPath = @"C:\Program Files (x86)\Steam";
        SetGames(
        [
            new() { AppId = 2358720, CurrentName = "黑神话：悟空", EnglishName = "Black Myth: Wukong", Installed = true, InAppInfo = true },
            new() { AppId = 282800, CurrentName = "100% Orange Juice", EnglishName = "100% Orange Juice", InAppInfo = true },
            new() { AppId = 1112260, CurrentName = "潜水员戴夫", EnglishName = "Dave the Diver", Installed = true, InAppInfo = true },
            new() { AppId = 503560, CurrentName = "911 Operator", EnglishName = "911 Operator", InAppInfo = true },
            new() { AppId = 550, CurrentName = "求生之路 2", EnglishName = "Left 4 Dead 2", InAppInfo = true },
            new() { AppId = 1245620, CurrentName = "Elden Ring", EnglishName = "Elden Ring", InAppInfo = true },
            new() { AppId = 730, CurrentName = "反恐精英 2", EnglishName = "Counter-Strike 2", Installed = true, InAppInfo = true },
            new() { AppId = 1086940, CurrentName = "Baldur's Gate 3", EnglishName = "Baldur's Gate 3", InAppInfo = true },
            new() { AppId = 367520, CurrentName = "空洞骑士", EnglishName = "Hollow Knight", InAppInfo = true },
            new() { AppId = 1174180, CurrentName = "Red Dead Redemption 2", EnglishName = "Red Dead Redemption 2", InAppInfo = true },
            new() { AppId = 570, CurrentName = "刀塔 2", EnglishName = "Dota 2", InAppInfo = true },
            new() { AppId = 271590, CurrentName = "Grand Theft Auto V", EnglishName = "Grand Theft Auto V", InAppInfo = true },
        ]);
        // 勾选两款未汉化，截图里汉化主按钮为启用态；选中一款看详情面板。
        foreach (var row in _allRows.Where(r => r.AppId is 282800 or 503560))
        {
            row.IsSelected = true;
        }

        SelectedGame = _allRows.FirstOrDefault(r => r.AppId == 282800);
        CoverImage = CreateSmokeCoverImage();

        Backups.Clear();
        var sampleGames = new List<BackupGameDetail>
        {
            new(70, "Half-Life", "半条命"),
            new(220, "Half-Life 2", "半条命 2"),
            new(400, "Portal", "传送门"),
            new(440, "Team Fortress 2", "军团要塞 2"),
            new(500, "Left 4 Dead", "求生之路"),
            new(550, "Left 4 Dead 2", "求生之路 2"),
            new(570, "Dota 2", "刀塔 2"),
            new(730, "Counter-Strike 2", "反恐精英 2"),
        };
        Backups.Add(new BackupRowViewModel(new BackupInfo(
            "smoke-latest", CrashLog.DataDirectory, DateTimeOffset.Now.AddHours(-1),
            6_760_000, 226, "汉化 557 个游戏：半条命、半条命 2、半条命2：死亡竞赛 等",
            sampleGames, true)) { IsLatest = true });
        Backups.Add(new BackupRowViewModel(new BackupInfo(
            "smoke-older", CrashLog.DataDirectory, DateTimeOffset.Now.AddDays(-2),
            5_120_000, 180, "汉化 412 个游戏：求生之路、刀塔 2、反恐精英 2 等",
            sampleGames, true)));
        SelectedBackup = Backups[0];
        HasBackups = true;

        AddLog("扫描完成：游戏 749 个；已过滤非游戏 1 个（工具 1），1 个库目录，appinfo 版本 42。");
        AddLog("汉化 557 个游戏：半条命、半条命 2、半条命2：死亡竞赛 等：成功 557 个，备份 smoke-latest。");
        AddLog("已备份 appinfo 文件，写入前备份已保存在备份管理中。");
        AddLog("检查更新：已是最新版本。");
    }

    /// <summary>程序生成的示例封面（渐变 + 标题），冒烟截图专用，不联网。</summary>
    private static BitmapImage CreateSmokeCoverImage()
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var gradient = new LinearGradientBrush(
                Color.FromRgb(0x25, 0x63, 0xEB), Color.FromRgb(0x0E, 0xA5, 0xA4),
                new Point(0, 0), new Point(1, 1));
            context.DrawRectangle(gradient, null, new Rect(0, 0, 496, 248));
            context.DrawEllipse(
                new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), null,
                new Point(420, 40), 90, 90);
            var text = new FormattedText(
                "示例封面", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei"), 44, Brushes.White, 1.0);
            context.DrawText(text, new Point(32, 84));
        }

        var bitmap = new RenderTargetBitmap(496, 248, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal void AddLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (_dispatcher.CheckAccess())
        {
            LogLines.Add(line);
            LogEntries.Add(new LogRowViewModel(line));
            OnPropertyChanged(nameof(HasLogEntries));
        }
        else
        {
            _dispatcher.BeginInvoke(() =>
            {
                LogLines.Add(line);
                LogEntries.Add(new LogRowViewModel(line));
            OnPropertyChanged(nameof(HasLogEntries));
            });
        }
    }
}
