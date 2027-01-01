using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using SteamNameHelper.Core.Internal;

namespace SteamNameHelper.Core;

/// <summary>
/// 文件备份：布局 baseDirectory/backups/&lt;id&gt;/manifest.json + files/&lt;序号&gt;_&lt;原文件名&gt;。
/// id 形如 yyyyMMdd-HHmmss-fff（本地时间，同毫秒冲突加数字后缀）。
/// manifest 记录每个文件的原始绝对路径、备份内相对路径、大小、SHA-256、创建时间、描述，
/// 以及本次写入涉及的游戏明细（games：appid、备份前名称、写入名称）。
/// 旧版本 manifest 无 games 字段：按无明细处理（HasGameDetails=false），还原不受影响。
/// 还原前校验相对路径不穿越备份目录、原路径为绝对路径、备份文件哈希一致。
/// </summary>
public sealed class BackupService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _backupsDirectory;

    public BackupService(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        BaseDirectory = Path.GetFullPath(baseDirectory);
        _backupsDirectory = Path.Combine(BaseDirectory, "backups");
        Directory.CreateDirectory(_backupsDirectory);
    }

    public string BaseDirectory { get; }

    private sealed record ManifestFile(string OriginalPath, string RelativePath, long SizeBytes, string Sha256);

    private sealed record Manifest(
        string Id,
        DateTimeOffset CreatedAtUtc,
        string Description,
        List<ManifestFile> Files,
        // 旧版本 manifest 无此字段，反序列化为 null，表示无游戏明细记录。
        List<BackupGameDetail>? Games = null);

    /// <summary>
    /// 备份一组文件。任一源文件不存在抛 <see cref="SteamDataException"/>，不静默漏备。
    /// games 为本次写入涉及的游戏明细（可空），写入 manifest 供备份管理展示。
    /// </summary>
    public BackupInfo CreateBackup(
        IEnumerable<string> files,
        string description,
        IReadOnlyList<BackupGameDetail>? games = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(description);

        var sources = new List<string>();
        var seen = new HashSet<string>(PathUtil.Comparer);
        foreach (string file in files)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(file);
            string fullPath = Path.GetFullPath(file);
            if (seen.Add(fullPath))
            {
                sources.Add(fullPath);
            }
        }

        if (sources.Count == 0)
        {
            throw new SteamDataException("没有要备份的文件。");
        }

        var missing = sources.Where(path => !File.Exists(path)).ToList();
        if (missing.Count > 0)
        {
            throw new SteamDataException($"要备份的文件不存在：{string.Join("；", missing)}");
        }

        string id = AllocateId();
        string backupDirectory = Path.Combine(_backupsDirectory, id);
        string filesDirectory = Path.Combine(backupDirectory, "files");
        var createdAtUtc = DateTimeOffset.UtcNow;
        try
        {
            Directory.CreateDirectory(filesDirectory);
            var manifestFiles = new List<ManifestFile>(sources.Count);
            for (int i = 0; i < sources.Count; i++)
            {
                string relativePath = Path.Combine("files", $"{i:D4}_{Path.GetFileName(sources[i])}");
                string destination = Path.Combine(backupDirectory, relativePath);
                File.Copy(sources[i], destination, overwrite: false);
                var info = new FileInfo(destination);
                manifestFiles.Add(new ManifestFile(
                    sources[i],
                    relativePath,
                    info.Length,
                    ComputeSha256(destination)));
            }

            var manifest = new Manifest(
                id, createdAtUtc, description, manifestFiles,
                games is null ? null : new List<BackupGameDetail>(games));
            FileIo.WriteAllTextAtomic(
                Path.Combine(backupDirectory, "manifest.json"),
                JsonSerializer.Serialize(manifest, SerializerOptions) + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteDirectory(backupDirectory);
            throw new SteamDataException($"创建备份失败：{ex.Message}", ex);
        }

        return ToInfo(
            backupDirectory, id, createdAtUtc, sources.Count, description,
            games ?? Array.Empty<BackupGameDetail>(), games is not null);
    }

    /// <summary>列出全部备份，按创建时间倒序。manifest 损坏的备份目录跳过（无法确认其内容，不呈现）。</summary>
    public IReadOnlyList<BackupInfo> ListBackups()
    {
        var result = new List<BackupInfo>();
        if (!Directory.Exists(_backupsDirectory))
        {
            return result;
        }

        foreach (string directory in Directory.EnumerateDirectories(_backupsDirectory))
        {
            Manifest? manifest = TryReadManifest(directory);
            if (manifest is null)
            {
                continue;
            }

            result.Add(ToInfo(
                directory,
                Path.GetFileName(directory),
                manifest.CreatedAtUtc,
                manifest.Files.Count,
                manifest.Description,
                manifest.Games ?? (IReadOnlyList<BackupGameDetail>)Array.Empty<BackupGameDetail>(),
                manifest.Games is not null));
        }

        result.Sort((a, b) =>
        {
            int byTime = b.CreatedAtUtc.CompareTo(a.CreatedAtUtc);
            return byTime != 0 ? byTime : string.CompareOrdinal(b.Id, a.Id);
        });
        return result;
    }

    /// <summary>按 manifest 把文件拷回原路径（建目录，原子覆盖）。先全部校验再逐个拷贝。</summary>
    public void RestoreBackup(string backupId)
    {
        string backupDirectory = ResolveBackupDirectory(backupId);
        Manifest manifest = ReadManifest(backupDirectory, backupId);

        // 先全部校验：原路径须为绝对路径、相对路径解析后须仍在备份目录内、备份文件存在且哈希一致。
        var plan = new List<(string Source, string Destination)>(manifest.Files.Count);
        foreach (ManifestFile file in manifest.Files)
        {
            if (!Path.IsPathRooted(file.OriginalPath))
            {
                throw new SteamDataException(
                    $"备份 {backupId} 的 manifest 原始路径不是绝对路径：{file.OriginalPath}");
            }

            string source = Path.GetFullPath(Path.Combine(backupDirectory, file.RelativePath));
            if (!PathUtil.IsUnderDirectory(backupDirectory, source))
            {
                throw new SteamDataException(
                    $"备份 {backupId} 的 manifest 相对路径穿越备份目录，拒绝还原：{file.RelativePath}");
            }

            if (!File.Exists(source))
            {
                throw new SteamDataException($"备份 {backupId} 缺少文件：{file.RelativePath}");
            }

            string actualHash = ComputeSha256(source);
            if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new SteamDataException(
                    $"备份 {backupId} 的文件 {file.RelativePath} 哈希不一致，备份可能已损坏，拒绝还原。");
            }

            plan.Add((source, Path.GetFullPath(file.OriginalPath)));
        }

        try
        {
            foreach ((string source, string destination) in plan)
            {
                FileIo.CopyFileAtomic(source, destination);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"还原备份 {backupId} 失败：{ex.Message}", ex);
        }
    }

    public void DeleteBackup(string backupId)
    {
        string backupDirectory = ResolveBackupDirectory(backupId);
        if (!Directory.Exists(backupDirectory))
        {
            throw new SteamDataException($"备份不存在：{backupId}");
        }

        try
        {
            Directory.Delete(backupDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"删除备份 {backupId} 失败：{ex.Message}", ex);
        }
    }

    /// <summary>
    /// 纯函数：从按创建时间倒序的备份列表中选出应清理的备份 id。
    /// keepCount &lt;= 0 表示关闭自动清理（返回空）；keepCount &gt;= 1 时保留最近
    /// keepCount 份（最近一份即撤销所需，永不清理），其余全部选出。
    /// </summary>
    public static IReadOnlyList<string> SelectBackupsToDelete(
        IReadOnlyList<BackupInfo> backupsNewestFirst, int keepCount)
    {
        ArgumentNullException.ThrowIfNull(backupsNewestFirst);
        if (keepCount <= 0 || backupsNewestFirst.Count <= keepCount)
        {
            return Array.Empty<string>();
        }

        return backupsNewestFirst.Skip(keepCount).Select(backup => backup.Id).ToList();
    }

    /// <summary>按保留策略清理最旧备份，返回实际删除的备份 id。单份删除失败抛错由调用方记录。</summary>
    public IReadOnlyList<string> CleanupOldBackups(int keepCount)
    {
        IReadOnlyList<string> toDelete = SelectBackupsToDelete(ListBackups(), keepCount);
        foreach (string id in toDelete)
        {
            DeleteBackup(id);
        }

        return toDelete;
    }

    /// <summary>校验 backupId 并解析其目录；含路径分隔符或 .. 直接抛错。</summary>
    private string ResolveBackupDirectory(string backupId)
    {
        if (string.IsNullOrWhiteSpace(backupId)
            || backupId.Contains('/')
            || backupId.Contains('\\')
            || backupId.Contains("..", StringComparison.Ordinal)
            || backupId is "." or "..")
        {
            throw new SteamDataException($"非法备份 id：{backupId}");
        }

        string directory = Path.GetFullPath(Path.Combine(_backupsDirectory, backupId));
        if (!PathUtil.IsUnderDirectory(_backupsDirectory, directory))
        {
            throw new SteamDataException($"非法备份 id：{backupId}");
        }

        return directory;
    }

    private string AllocateId()
    {
        string baseId = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string id = baseId;
        int suffix = 2;
        while (Directory.Exists(Path.Combine(_backupsDirectory, id)))
        {
            id = $"{baseId}-{suffix++}";
        }

        return id;
    }

    private Manifest ReadManifest(string backupDirectory, string backupId)
    {
        Manifest? manifest = TryReadManifest(backupDirectory);
        return manifest ?? throw new SteamDataException($"备份不存在或 manifest 损坏：{backupId}");
    }

    private static Manifest? TryReadManifest(string backupDirectory)
    {
        string manifestPath = Path.Combine(backupDirectory, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<Manifest>(
                File.ReadAllText(manifestPath), SerializerOptions);
            if (manifest is null || manifest.Files is null)
            {
                return null;
            }

            foreach (ManifestFile file in manifest.Files)
            {
                if (string.IsNullOrWhiteSpace(file.OriginalPath)
                    || string.IsNullOrWhiteSpace(file.RelativePath)
                    || string.IsNullOrWhiteSpace(file.Sha256))
                {
                    return null;
                }
            }

            if (manifest.Games is not null
                && manifest.Games.Any(game => game is null
                    || string.IsNullOrWhiteSpace(game.OriginalName)
                    || string.IsNullOrWhiteSpace(game.NewName)))
            {
                // 游戏明细损坏只降级为「无明细」展示，文件备份本身仍可校验还原。
                return manifest with { Games = null };
            }

            return manifest;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static BackupInfo ToInfo(
        string directory,
        string id,
        DateTimeOffset createdAtUtc,
        int fileCount,
        string description,
        IReadOnlyList<BackupGameDetail> games,
        bool hasGameDetails)
    {
        long size = 0;
        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            size += new FileInfo(file).Length;
        }

        return new BackupInfo(
            id, directory, createdAtUtc, size, fileCount, description, games, hasGameDetails);
    }

    private static string ComputeSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败的半成品备份没有 manifest，ListBackups 会跳过它。
        }
    }
}
