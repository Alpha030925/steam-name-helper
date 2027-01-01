using System.Windows.Media;

namespace SteamNameHelper.App.ViewModels;

/// <summary>
/// 操作日志行：把 "[HH:mm:ss] 消息" 解析为时间 + 正文 + 分类，
/// 供时间轴式列表显示（时间灰色、分类胶囊）。原始行仍保留在 LogLines 供复制。
/// </summary>
public sealed class LogRowViewModel
{
    public LogRowViewModel(string line)
    {
        if (line.Length > 11 && line[0] == '[' && line[9] == ']')
        {
            TimeText = line[1..9];
            Message = line[11..];
        }
        else
        {
            TimeText = string.Empty;
            Message = line;
        }

        Category = Classify(Message);
    }

    public string TimeText { get; }

    public string Message { get; }

    public string Category { get; }

    /// <summary>分类色点与胶囊文字色。</summary>
    public Brush CategoryBrush => Category switch
    {
        "汉化" or "备份" => GreenBrush,
        "提示" => RedBrush,
        "扫描" or "导入" or "导出" => BlueBrush,
        _ => GrayBrush,
    };

    /// <summary>分类胶囊底色：同色半透明，浅/深主题下均成立。</summary>
    public Brush CategoryPillBrush => Category switch
    {
        "汉化" or "备份" => GreenPillBrush,
        "提示" => RedPillBrush,
        "扫描" or "导入" or "导出" => BluePillBrush,
        _ => GrayPillBrush,
    };

    private static string Classify(string message)
    {
        if (message.Contains("失败") || message.Contains("错误") || message.Contains("无效"))
        {
            return "提示";
        }

        if (message.Contains("备份") || message.Contains("还原"))
        {
            return "备份";
        }

        if (message.Contains("扫描"))
        {
            return "扫描";
        }

        if (message.Contains("导入"))
        {
            return "导入";
        }

        if (message.Contains("导出"))
        {
            return "导出";
        }

        if (message.Contains("汉化") || message.Contains("撤销") || message.Contains("译名"))
        {
            return "汉化";
        }

        return "系统";
    }

    private static readonly Brush GreenBrush = Frozen(0xFF, 0x2E, 0xA6, 0x4E);
    private static readonly Brush RedBrush = Frozen(0xFF, 0xD6, 0x45, 0x45);
    private static readonly Brush BlueBrush = Frozen(0xFF, 0x25, 0x63, 0xEB);
    private static readonly Brush GrayBrush = Frozen(0xFF, 0x8A, 0x8F, 0x98);
    private static readonly Brush GreenPillBrush = Frozen(0x2E, 0x2E, 0xA6, 0x4E);
    private static readonly Brush RedPillBrush = Frozen(0x2E, 0xD6, 0x45, 0x45);
    private static readonly Brush BluePillBrush = Frozen(0x2E, 0x25, 0x63, 0xEB);
    private static readonly Brush GrayPillBrush = Frozen(0x2E, 0x8A, 0x8F, 0x98);

    private static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
