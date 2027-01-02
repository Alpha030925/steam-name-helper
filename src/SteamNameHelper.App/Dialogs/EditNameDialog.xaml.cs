using System.Windows;
using SteamNameHelper.App.ViewModels;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.Dialogs;

/// <summary>编辑单款游戏的自定义译名，含非空、长度与控制字符校验。</summary>
public partial class EditNameDialog : FluentWindow
{
    public EditNameDialog(GameRowViewModel row, string? customName, bool hasCustom)
    {
        InitializeComponent();
        GameInfoText.Text =
            $"AppId：{row.AppId}\n英文名：{row.EnglishNameText}\n当前名称：{row.CurrentName}\n当前译名：{row.ChineseNameText}\n译名来源：{row.SourceText}";
        NameTextBox.Text = customName ?? row.ChineseName ?? string.Empty;
        ClearButton.Visibility = hasCustom ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            NameTextBox.Focus();
            NameTextBox.SelectAll();
        };
    }

    /// <summary>保存的中文名；清除或取消时为 null。</summary>
    public string? ResultName { get; private set; }

    /// <summary>用户选择清除自定义译名。</summary>
    public bool Cleared { get; private set; }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var name = NameTextBox.Text.Trim();
        var error = Validate(name);
        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        ResultName = name;
        DialogResult = true;
    }

    private static string? Validate(string name)
    {
        if (name.Length == 0)
        {
            return "中文名不能为空。";
        }

        if (name.Length > 200)
        {
            return "中文名不能超过 200 字。";
        }

        if (name.Any(char.IsControl))
        {
            return "中文名不能包含控制字符。";
        }

        return null;
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        Cleared = true;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
