using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using SteamNameHelper.Core;

namespace SteamNameHelper.App.Services;

/// <summary>一次检查更新的结果。HasUpdate 为 false 时 LatestTag 仍可能有值（已是最新）。</summary>
public sealed record UpdateCheckResult(bool HasUpdate, string? LatestTag, string? DownloadUrl);

/// <summary>
/// 应用内检查更新：请求 GitHub Releases 的 latest 接口，与当前版本比较。
/// 这是程序唯一的联网行为（词表与汉化均离线），可在设置页关闭自动检查。
/// 网络失败、限速、响应异常一律抛异常由调用方决定静默或提示，不在此吞掉。
/// </summary>
public static class UpdateCheckService
{
    private const string LatestReleaseApiUrl =
        "https://api.github.com/repos/Alpha030925/steam-name-helper/releases/latest";

    public const string ReleasesPageUrl =
        "https://github.com/Alpha030925/steam-name-helper/releases";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("SteamNameHelper", CrashLog.AppVersion.TrimStart('v')));
        http.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    /// <summary>检查是否有比当前版本更新的正式 Release。</summary>
    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Http.GetAsync(LatestReleaseApiUrl, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var root = document.RootElement;

        string? tag = root.TryGetProperty("tag_name", out var tagElement)
            ? tagElement.GetString()
            : null;
        string? pageUrl = root.TryGetProperty("html_url", out var urlElement)
            ? urlElement.GetString()
            : null;

        bool hasUpdate = VersionComparison.IsNewer(tag, CrashLog.AppVersion);
        return new UpdateCheckResult(
            hasUpdate,
            tag,
            string.IsNullOrWhiteSpace(pageUrl) ? ReleasesPageUrl : pageUrl);
    }
}
