using System.Text;
using SteamNameHelper.Core.Internal;

namespace SteamNameHelper.Core;

/// <summary>
/// 批量应用改名：先整批备份全部目标文件，再逐文件写入
/// （.acf 走 <see cref="TextVdf.ReplaceAppManifestName"/>，appinfo .vdf 按文件聚合走
/// <see cref="AppInfoFile.RewriteNames"/>）。任一步失败用刚建的备份回滚全部文件。
/// 校验类错误（重复变更、目标文件为空、不支持的扩展名）抛 <see cref="SteamDataException"/>；
/// 运行期失败返回带 Errors 的 <see cref="ApplyResult"/>。
/// </summary>
public sealed class ApplyService
{
    private readonly BackupService _backups;

    public ApplyService(BackupService backups)
    {
        _backups = backups ?? throw new ArgumentNullException(nameof(backups));
    }

    public ApplyResult Apply(IReadOnlyList<PlannedChange> changes, string description)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(description);
        if (changes.Count == 0)
        {
            return new ApplyResult(0, null, Array.Empty<string>());
        }

        // 按文件聚合 appid -> 新名，并做全部前置校验。
        var perFile = new Dictionary<string, Dictionary<uint, string>>(PathUtil.Comparer);
        var fileOrder = new List<string>();
        var changeIndexByFileApp = new Dictionary<(string File, uint AppId), int>();
        for (int i = 0; i < changes.Count; i++)
        {
            PlannedChange change = changes[i];
            NameValidation.ValidateWritableName(change.NewName, $"appid {change.AppId} 的新名称");
            if (change.TargetFiles is null || change.TargetFiles.Count == 0)
            {
                throw new SteamDataException($"appid {change.AppId} 的变更没有目标文件。");
            }

            foreach (string targetFile in change.TargetFiles)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(targetFile);
                string fullPath = Path.GetFullPath(targetFile);
                string extension = Path.GetExtension(fullPath);
                if (!extension.Equals(".acf", StringComparison.OrdinalIgnoreCase)
                    && !extension.Equals(".vdf", StringComparison.OrdinalIgnoreCase))
                {
                    throw new SteamDataException($"不支持的目标文件类型（仅 .acf / .vdf）：{fullPath}");
                }

                var key = (fullPath, change.AppId);
                if (changeIndexByFileApp.TryGetValue(key, out int existingIndex) && existingIndex != i)
                {
                    throw new SteamDataException(
                        $"同一文件同一 appid 出现重复变更（{fullPath}，appid {change.AppId}），拒绝应用。");
                }

                changeIndexByFileApp[key] = i;
                if (!perFile.TryGetValue(fullPath, out Dictionary<uint, string>? names))
                {
                    names = new Dictionary<uint, string>();
                    perFile[fullPath] = names;
                    fileOrder.Add(fullPath);
                }

                names[change.AppId] = change.NewName;
            }
        }

        foreach ((string file, Dictionary<uint, string> names) in perFile)
        {
            if (Path.GetExtension(file).Equals(".acf", StringComparison.OrdinalIgnoreCase) && names.Count > 1)
            {
                throw new SteamDataException($"appmanifest 只能对应一个 appid，却收到 {names.Count} 个：{file}");
            }
        }

        BackupInfo backup;
        try
        {
            backup = _backups.CreateBackup(
                fileOrder,
                description,
                changes
                    .Select(change => new BackupGameDetail(
                        change.AppId, change.CurrentName, change.NewName))
                    .ToList());
        }
        catch (SteamDataException ex)
        {
            return new ApplyResult(0, null, new[] { $"备份失败，未做任何修改：{ex.Message}" });
        }

        try
        {
            foreach (string file in fileOrder)
            {
                Dictionary<uint, string> names = perFile[file];
                if (Path.GetExtension(file).Equals(".acf", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyToManifest(file, names.Values.Single());
                }
                else
                {
                    AppInfoFile.RewriteNames(file, names);
                }
            }
        }
        catch (Exception ex) when (ex is SteamDataException or IOException or UnauthorizedAccessException)
        {
            var errors = new List<string> { $"应用失败，已回滚：{ex.Message}" };
            try
            {
                _backups.RestoreBackup(backup.Id);
            }
            catch (SteamDataException rollbackEx)
            {
                errors.Add($"回滚也失败，请手动用备份 {backup.Id} 还原：{rollbackEx.Message}");
            }

            return new ApplyResult(0, backup.Id, errors);
        }

        return new ApplyResult(changes.Count, backup.Id, Array.Empty<string>());
    }

    private static void ApplyToManifest(string manifestPath, string newName)
    {
        byte[] originalBytes;
        try
        {
            originalBytes = File.ReadAllBytes(manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"读取 appmanifest 失败：{manifestPath}（{ex.Message}）", ex);
        }

        bool hasBom = originalBytes.Length >= 3
            && originalBytes[0] == 0xEF && originalBytes[1] == 0xBB && originalBytes[2] == 0xBF;
        string text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false)
            .GetString(originalBytes);
        if (hasBom && text.StartsWith('\uFEFF'))
        {
            // BOM 在写回时由编码前导字节补回，正文里去掉避免双 BOM。
            text = text[1..];
        }
        string updated = TextVdf.ReplaceAppManifestName(text, newName);

        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom);
        byte[] updatedBytes = encoding.GetBytes(updated);
        if (hasBom)
        {
            // GetBytes 不含 BOM 前导字节，手动补回以保持文件原有形态。
            byte[] preamble = encoding.GetPreamble();
            var withBom = new byte[preamble.Length + updatedBytes.Length];
            preamble.CopyTo(withBom, 0);
            updatedBytes.CopyTo(withBom, preamble.Length);
            updatedBytes = withBom;
        }

        try
        {
            FileIo.WriteAllBytesAtomic(manifestPath, updatedBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SteamDataException($"写入 appmanifest 失败：{manifestPath}（{ex.Message}）", ex);
        }
    }
}
