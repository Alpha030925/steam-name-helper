namespace SteamNameHelper.Core;

/// <summary>
/// 扫描 Steam 库：各库 steamapps/appmanifest_*.acf（已安装）+ appinfo（补全与未安装游戏）。
/// 单个 manifest / appinfo 文件损坏记入 Warnings 并跳过，不中断整体扫描。
/// 结果按 AppId 去重（已安装优先）、AppId 升序。
/// </summary>
public sealed class LibraryScanner
{
    public ScanResult Scan(string steamRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(steamRoot);
        if (!Directory.Exists(steamRoot))
        {
            throw new SteamDataException($"Steam 目录不存在：{steamRoot}");
        }

        var warnings = new List<string>();
        IReadOnlyList<string> libraryPaths;
        try
        {
            libraryPaths = SteamPaths.GetLibraryPaths(steamRoot);
        }
        catch (SteamDataException ex)
        {
            warnings.Add($"libraryfolders.vdf 解析失败，仅扫描 Steam 主目录：{ex.Message}");
            libraryPaths = new[] { steamRoot };
        }

        var games = new Dictionary<uint, GameEntry>();
        foreach (string libraryPath in libraryPaths)
        {
            ScanLibraryManifests(libraryPath, games, warnings);
        }

        (int appInfoVersion, int appInfoEntryCount, Dictionary<string, int> skippedUninstalled) =
            ScanAppInfo(steamRoot, games, warnings);

        // 合并完成后剔除已知非游戏：已安装 manifest 无条件加入（DLC/工具/Demo/原声带等
        // 也有 appmanifest），须按 appinfo 的 type 过滤，否则总数会多于 Steam 库游戏数。
        // type 未知（不在 appinfo 中）保留，避免误删真游戏；demo 与 Steam 客户端口径一致不计入。
        var filteredByType = new Dictionary<string, int>();
        foreach (GameEntry entry in games.Values.ToList())
        {
            string? type = entry.AppType?.Trim().ToLowerInvariant();
            if ((string.IsNullOrEmpty(type) || type == "game") && entry.ParentAppId == 0)
            {
                continue;
            }

            games.Remove(entry.AppId);
            string filterKey = entry.ParentAppId > 0 && type == "game" ? "有父应用" : type!;
            filteredByType[filterKey] = filteredByType.GetValueOrDefault(filterKey) + 1;
        }

        foreach (GameEntry game in games.Values)
        {
            game.EnglishName = ResolveEnglishName(game.CurrentName, game.AppId);
        }

        var sorted = games.Values.OrderBy(game => game.AppId).ToList();
        var statistics = new ScanStatistics(
            sorted.Count, filteredByType.Values.Sum(), filteredByType,
            InstalledCount: sorted.Count(game => game.Installed),
            UninstalledCount: sorted.Count(game => !game.Installed),
            UnknownTypeCount: sorted.Count(
                game => string.IsNullOrEmpty(game.AppType?.Trim())),
            AppInfoEntryCount: appInfoEntryCount,
            SkippedUninstalledByType: skippedUninstalled);
        return new ScanResult(sorted, libraryPaths, warnings, appInfoVersion, statistics);
    }

    private static void ScanLibraryManifests(
        string libraryPath, Dictionary<uint, GameEntry> games, List<string> warnings)
    {
        string steamApps = Path.Combine(libraryPath, "steamapps");
        if (!Directory.Exists(steamApps))
        {
            return;
        }

        string[] manifests;
        try
        {
            manifests = Directory.GetFiles(steamApps, "appmanifest_*.acf");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"无法列出库 {libraryPath} 的 appmanifest：{ex.Message}");
            return;
        }

        Array.Sort(manifests, StringComparer.OrdinalIgnoreCase);
        foreach (string manifestPath in manifests)
        {
            try
            {
                string text = File.ReadAllText(manifestPath);
                uint? appId = TextVdf.GetAppManifestAppId(text) ?? AppIdFromManifestFileName(manifestPath);
                string? name = TextVdf.GetAppManifestName(text);
                if (appId is null)
                {
                    warnings.Add($"跳过无法确定 appid 的 manifest：{manifestPath}");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    warnings.Add($"跳过缺少 name 的 manifest（appid {appId}）：{manifestPath}");
                    continue;
                }

                if (games.ContainsKey(appId.Value))
                {
                    warnings.Add($"appid {appId} 在多个库中重复出现，保留首个：{manifestPath}");
                    continue;
                }

                games[appId.Value] = new GameEntry
                {
                    AppId = appId.Value,
                    CurrentName = name.Trim(),
                    Installed = true,
                    LibraryPath = libraryPath,
                    ManifestPath = manifestPath,
                    InAppInfo = false,
                };
            }
            catch (Exception ex) when (ex is SteamDataException or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"跳过损坏的 manifest {manifestPath}：{ex.Message}");
            }
        }
    }

    /// <summary>
    /// 扫 appinfo 并合并；返回 appinfo 版本（无 appinfo 或无法识别时 0）、
    /// appinfo 条目总数、未安装非游戏跳过的分类计数（供总数构成诊断）。
    /// </summary>
    private static (int Version, int EntryCount, Dictionary<string, int> SkippedByType) ScanAppInfo(
        string steamRoot, Dictionary<uint, GameEntry> games, List<string> warnings)
    {
        var appInfoFiles = new List<string>();
        string? singleFile = SteamPaths.FindAppInfoFile(steamRoot);
        if (singleFile is not null)
        {
            appInfoFiles.Add(singleFile);
        }
        else
        {
            appInfoFiles.AddRange(SteamPaths.FindAppInfoShardFiles(steamRoot));
        }

        int version = 0;
        int entryCount = 0;
        var skippedByType = new Dictionary<string, int>();
        foreach (string appInfoPath in appInfoFiles)
        {
            IReadOnlyList<AppInfoEntry> entries;
            try
            {
                int fileVersion = AppInfoFile.DetectVersion(appInfoPath);
                if (version == 0)
                {
                    version = fileVersion;
                }

                entries = AppInfoFile.ReadEntries(appInfoPath);
            }
            catch (SteamDataException ex)
            {
                warnings.Add($"appinfo 读取失败，已跳过 {appInfoPath}：{ex.Message}");
                continue;
            }

            entryCount += entries.Count;
            foreach (AppInfoEntry entry in entries)
            {
                if (games.TryGetValue(entry.AppId, out GameEntry? existing))
                {
                    if (!existing.InAppInfo)
                    {
                        existing.InAppInfo = true;
                        existing.AppInfoPath = appInfoPath;
                        existing.AppType = entry.Type;
                        existing.ParentAppId = entry.ParentAppId;
                        // Steam 界面优先显示 name_localized 本地化名：当前名以它为准，
                        // 这样旧版只改 common/name、本地化名仍混排的游戏会被判为
                        // 未汉化/被覆盖，可一键重刷同步本地化名。
                        if (!string.IsNullOrWhiteSpace(entry.LocalizedName))
                        {
                            existing.CurrentName = entry.LocalizedName.Trim();
                        }
                    }

                    continue;
                }

                // 未安装条目仅当 type 为 game 且无父应用时作为未安装游戏加入；
                // 带 common/parent 的是 DLC 等附加内容（个别 type 误标 game），不计入游戏总数。
                if (!string.Equals(entry.Type, "game", StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrWhiteSpace(entry.Name)
                    || entry.ParentAppId > 0)
                {
                    string skipKey = entry.ParentAppId > 0
                        && string.Equals(entry.Type, "game", StringComparison.OrdinalIgnoreCase)
                        ? "有父应用"
                        : string.IsNullOrWhiteSpace(entry.Type)
                            ? "无类型"
                            : entry.Type.Trim().ToLowerInvariant();
                    skippedByType[skipKey] = skippedByType.GetValueOrDefault(skipKey) + 1;
                    continue;
                }

                games[entry.AppId] = new GameEntry
                {
                    AppId = entry.AppId,
                    CurrentName = string.IsNullOrWhiteSpace(entry.LocalizedName)
                        ? entry.Name.Trim()
                        : entry.LocalizedName.Trim(),
                    Installed = false,
                    LibraryPath = null,
                    ManifestPath = null,
                    AppInfoPath = appInfoPath,
                    InAppInfo = true,
                    AppType = entry.Type,
                };
            }
        }

        return (version, entryCount, skippedByType);
    }

    private static string? ResolveEnglishName(string currentName, uint appId)
    {
        if (BuiltInNames.TryGet(appId, out BuiltInName builtIn))
        {
            return builtIn.English;
        }

        return NameResolver.ContainsCjk(currentName) ? null : currentName;
    }

    private static uint? AppIdFromManifestFileName(string manifestPath)
    {
        string fileName = Path.GetFileNameWithoutExtension(manifestPath);
        const string prefix = "appmanifest_";
        if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(fileName[prefix.Length..], out uint appId)
            && appId > 0)
        {
            return appId;
        }

        return null;
    }
}
