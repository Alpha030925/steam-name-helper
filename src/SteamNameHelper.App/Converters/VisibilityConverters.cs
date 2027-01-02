using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace SteamNameHelper.App.Converters;

/// <summary>true 时折叠、false 时显示（BooleanToVisibilityConverter 的反向版）。</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not Visibility.Visible;
}

/// <summary>
/// 主按钮前景色：启用白字、禁用灰字（中性灰 #6B7280，浅/深禁用底均可读）。
/// 必须走本地绑定值：WPF-UI 模板触发器会把主按钮文字设为黑色，
/// 优先级高于样式 setter（冒烟截图实测）；本地值才能压过模板触发器，
/// 同时随 IsEnabled 切换、不会重演灰底白字看不见的问题。
/// </summary>
public sealed class PrimaryButtonForegroundConverter : IValueConverter
{
    private static readonly Brush DisabledBrush =
        new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));

    static PrimaryButtonForegroundConverter() => DisabledBrush.Freeze();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Brushes.White : DisabledBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>值非 null 时显示，否则折叠（详情面板）。</summary>
public sealed class NotNullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not null ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
