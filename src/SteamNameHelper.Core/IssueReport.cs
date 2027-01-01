namespace SteamNameHelper.Core;

/// <summary>
/// 应用内译名纠错入口：拼 GitHub issue 表单预填链接
/// （.github/ISSUE_TEMPLATE/name-correction.yml 的字段 id 对应查询参数）。
/// 纯字符串拼接，不联网；打开浏览器由 App 层负责。
/// </summary>
public static class IssueReport
{
    public const string RepositoryUrl = "https://github.com/Alpha030925/steam-name-helper";

    /// <summary>构造译名纠错 issue 预填链接：标题、英文名、AppId、当前译名。</summary>
    public static string BuildNameCorrectionUrl(uint appId, string? englishName, string? currentChinese)
    {
        string english = string.IsNullOrWhiteSpace(englishName) ? string.Empty : englishName.Trim();
        string current = string.IsNullOrWhiteSpace(currentChinese) ? string.Empty : currentChinese.Trim();
        string title = english.Length > 0 ? $"[译名] {english}" : $"[译名] AppId {appId}";
        var query = new List<string>
        {
            "template=name-correction.yml",
            $"title={Uri.EscapeDataString(title)}",
            $"appid={appId}",
        };
        if (english.Length > 0)
        {
            query.Add($"game-name={Uri.EscapeDataString(english)}");
        }

        if (current.Length > 0)
        {
            query.Add($"current-name={Uri.EscapeDataString(current)}");
        }

        return $"{RepositoryUrl}/issues/new?{string.Join("&", query)}";
    }
}
