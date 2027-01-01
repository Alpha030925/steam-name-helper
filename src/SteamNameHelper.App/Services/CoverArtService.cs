using System.IO;
using System.Net.Http;

namespace SteamNameHelper.App.Services;

/// <summary>
/// 游戏封面图获取：优先 Steam 本地缓存，其次本地下载缓存，
/// 最后从 Steam CDN 拉取 header 图并缓存到数据目录。失败返回 null，不抛异常。
/// </summary>
public static class CoverArtService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<byte[]?> GetCoverAsync(
        uint appId, string? steamPath, string dataDirectory, bool allowDownload)
    {
        try
        {
            // 1. Steam 本地缓存（新旧两种布局）
            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                var local = FindInSteamCache(appId, steamPath);
                if (local is not null)
                {
                    return await File.ReadAllBytesAsync(local).ConfigureAwait(false);
                }
            }

            // 2. 本地下载缓存
            var cacheDir = Path.Combine(dataDirectory, "covers");
            var cacheFile = Path.Combine(cacheDir, $"{appId}.jpg");
            if (File.Exists(cacheFile))
            {
                return await File.ReadAllBytesAsync(cacheFile).ConfigureAwait(false);
            }

            // 3. CDN 拉取并缓存（设置关闭封面图时不联网）
            if (!allowDownload)
            {
                return null;
            }

            foreach (var name in new[] { "header.jpg", "capsule_616x353.jpg", "library_600x900.jpg" })
            {
                var url = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/{name}";
                using var response = await Http.GetAsync(url).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (bytes.Length == 0)
                {
                    continue;
                }

                Directory.CreateDirectory(cacheDir);
                await File.WriteAllBytesAsync(cacheFile, bytes).ConfigureAwait(false);
                return bytes;
            }
        }
        catch
        {
            // 封面图是锦上添花，任何失败都静默占位。
        }

        return null;
    }

    private static string? FindInSteamCache(uint appId, string steamPath)
    {
        var root = Path.Combine(steamPath, "appcache", "librarycache");
        if (!Directory.Exists(root))
        {
            return null;
        }

        // 旧布局：{appid}_library_600x900.jpg / {appid}_header.jpg 等
        foreach (var suffix in new[] { "_header.jpg", "_library_600x900.jpg", "_capsule_616x353.jpg" })
        {
            var candidate = Path.Combine(root, $"{appId}{suffix}");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        // 新布局：{appid}/{hash}/library_capsule.jpg、header.jpg 等
        var appDir = Path.Combine(root, appId.ToString());
        if (Directory.Exists(appDir))
        {
            foreach (var pattern in new[] { "header.jpg", "library_capsule.jpg", "capsule_616x353.jpg", "library_600x900.jpg" })
            {
                var hit = Directory.EnumerateFiles(appDir, pattern, SearchOption.AllDirectories)
                    .FirstOrDefault();
                if (hit is not null)
                {
                    return hit;
                }
            }
        }

        return null;
    }
}
