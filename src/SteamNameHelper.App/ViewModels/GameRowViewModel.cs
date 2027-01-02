using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows.Media;
using SteamNameHelper.Core;

namespace SteamNameHelper.App.ViewModels;

/// <summary>游戏库列表行：包装 Core 的 GameEntry，并计算译名、拟显示名与汉化状态。</summary>
public partial class GameRowViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChineseNameText))]
    private string? _chineseName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceText))]
    private NameSource _source;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayNameText))]
    private string _displayName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StatusBrush))]
    [NotifyPropertyChangedFor(nameof(StatusPillBrush))]
    private GameStatus _status = GameStatus.NoTranslation;

    public GameRowViewModel(GameEntry entry)
    {
        Entry = entry;
    }

    public GameEntry Entry { get; }

    public uint AppId => Entry.AppId;

    public string CurrentName => Entry.CurrentName;

    public string? EnglishName => Entry.EnglishName;

    public string EnglishNameText => string.IsNullOrWhiteSpace(Entry.EnglishName) ? "—" : Entry.EnglishName;

    public bool Installed => Entry.Installed;

    public string InstalledText => Entry.Installed ? "已安装" : "未安装";

    public string ChineseNameText => string.IsNullOrWhiteSpace(ChineseName) ? "—" : ChineseName;

    public string DisplayNameText => string.IsNullOrWhiteSpace(DisplayName) ? "—" : DisplayName;

    public string SourceText => Source switch
    {
        NameSource.Custom => "自定义",
        NameSource.BuiltIn => "内置词表",
        _ => "无",
    };

    // 界面状态只分已汉化/未汉化两种；内部细分（曾汉化被改回、暂无中文名）统一显示未汉化。
    public string StatusText => Status == GameStatus.Localized ? "已汉化" : "未汉化";

    /// <summary>状态色点颜色：已汉化绿、未汉化红；浅/深模式均清晰。</summary>
    public Brush StatusBrush => Status == GameStatus.Localized ? LocalizedBrush : NotLocalizedBrush;

    /// <summary>状态胶囊底色：同色半透明，浅/深主题下均成立。</summary>
    public Brush StatusPillBrush => Status == GameStatus.Localized ? LocalizedPillBrush : NotLocalizedPillBrush;

    private static readonly Brush LocalizedBrush = Frozen(0x16, 0xA3, 0x4A);
    private static readonly Brush NotLocalizedBrush = Frozen(0xDC, 0x26, 0x26);
    private static readonly Brush LocalizedPillBrush = FrozenAlpha(0x2E, 0x16, 0xA3, 0x4A);
    private static readonly Brush NotLocalizedPillBrush = FrozenAlpha(0x2E, 0xDC, 0x26, 0x26);

    private static Brush Frozen(byte r, byte g, byte b) => FrozenAlpha(0xFF, r, g, b);

    private static Brush FrozenAlpha(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>写入目标：已安装的 appmanifest 与 appinfo 中的条目文件。</summary>
    public IReadOnlyList<string> TargetFiles
    {
        get
        {
            var files = new List<string>(2);
            if (Entry.Installed && !string.IsNullOrWhiteSpace(Entry.ManifestPath))
            {
                files.Add(Entry.ManifestPath);
            }

            if (Entry.InAppInfo && !string.IsNullOrWhiteSpace(Entry.AppInfoPath))
            {
                files.Add(Entry.AppInfoPath);
            }

            return files;
        }
    }

    public string TargetFilesText =>
        TargetFiles.Count == 0 ? "无可写入目标文件" : string.Join(Environment.NewLine, TargetFiles);

    /// <summary>按当前自定义译名与显示模式刷新译名与状态。</summary>
    /// <summary>拼音搜索索引（中文名全拼+首字母），Refresh 时预计算。</summary>
    public string PinyinIndex { get; private set; } = string.Empty;

    public void Refresh(
        NameResolver resolver,
        DisplayMode mode,
        IReadOnlyDictionary<uint, AppliedRecord> appliedState,
        ChineseScript script = ChineseScript.Simplified)
    {
        var (chinese, source) = resolver.ResolveChinese(AppId);
        ChineseName = chinese;
        Source = source;

        var english = Entry.EnglishName;
        if (string.IsNullOrWhiteSpace(english) && BuiltInNames.TryGet(AppId, out var builtIn))
        {
            english = builtIn.English;
        }

        DisplayName = chinese is null
            ? string.Empty
            : NameResolver.FormatDisplayName(chinese, english, mode, script);
        PinyinIndex = PinyinSearch.BuildIndex(
            string.Join(" ", new[] { chinese, CurrentName }.Where(t => !string.IsNullOrWhiteSpace(t))));
        Status = ComputeStatus(appliedState);
    }

    private GameStatus ComputeStatus(IReadOnlyDictionary<uint, AppliedRecord> appliedState)
    {
        // 已被覆盖优先级最高：曾应用过汉化，但当前名已不是应用名、也不含拟显示名，
        // 说明 Steam 更新等外部因素把名称改了回去。
        if (appliedState.TryGetValue(AppId, out var record)
            && !string.Equals(CurrentName, record.AppliedName, StringComparison.Ordinal)
            && (DisplayName.Length == 0 || !CurrentName.Contains(DisplayName, StringComparison.Ordinal)))
        {
            return GameStatus.Overwritten;
        }

        if (ChineseName is null)
        {
            return GameStatus.NoTranslation;
        }

        return string.Equals(CurrentName, DisplayName, StringComparison.Ordinal)
            ? GameStatus.Localized
            : GameStatus.NotLocalized;
    }
}
