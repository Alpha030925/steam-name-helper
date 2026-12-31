using System.Text;

namespace SteamNameHelper.Core.Internal;

/// <summary>原子写文件：先写同目录临时文件，再 Move 覆盖，避免写一半损坏原文件。</summary>
internal static class FileIo
{
    public static void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> bytes)
    {
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath) ?? ".";
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.tmp-{Guid.NewGuid():N}");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static void WriteAllTextAtomic(string path, string text)
    {
        // UTF-8 无 BOM，与 Steam 自身写出的文本文件一致。
        WriteAllBytesAtomic(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));
    }

    public static void CopyFileAtomic(string sourcePath, string destinationPath)
    {
        string fullDestination = Path.GetFullPath(destinationPath);
        string directory = Path.GetDirectoryName(fullDestination) ?? ".";
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(fullDestination)}.tmp-{Guid.NewGuid():N}");
        try
        {
            File.Copy(sourcePath, tempPath, overwrite: false);
            File.Move(tempPath, fullDestination, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 清理临时文件失败不掩盖原始错误。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>路径比较与规范化。Windows 路径大小写不敏感，POSIX 路径原样保留。</summary>
internal static class PathUtil
{
    public static StringComparer Comparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static StringComparison Comparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>是否为 Windows 形态路径（盘符或 UNC）。</summary>
    public static bool IsWindowsStylePath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return true;
        }

        return path.Length >= 3
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && (path[2] == '\\' || path[2] == '/');
    }

    /// <summary>
    /// 规范化路径：Windows 形态统一为反斜杠并去掉尾部反斜杠（盘符根目录除外）；
    /// POSIX 路径仅去掉尾部斜杠（根目录 "/" 除外），不做其它改动。
    /// </summary>
    public static string Normalize(string path)
    {
        string trimmed = path.Trim();
        if (IsWindowsStylePath(trimmed))
        {
            string unified = trimmed.Replace('/', '\\');
            bool isUnc = unified.StartsWith(@"\\", StringComparison.Ordinal);
            // 折叠重复反斜杠（UNC 前缀的双反斜杠保留）。
            var builder = new StringBuilder(unified.Length);
            int start = isUnc ? 2 : 0;
            if (isUnc)
            {
                builder.Append(@"\\");
            }

            bool previousWasSlash = false;
            for (int i = start; i < unified.Length; i++)
            {
                char c = unified[i];
                if (c == '\\')
                {
                    if (previousWasSlash)
                    {
                        continue;
                    }

                    previousWasSlash = true;
                }
                else
                {
                    previousWasSlash = false;
                }

                builder.Append(c);
            }

            string result = builder.ToString();
            // 去掉尾部反斜杠，但保留 "D:\" 这样的根目录。
            while (result.Length > 3 && result.EndsWith('\\'))
            {
                result = result[..^1];
            }

            return result;
        }

        if (trimmed.Length > 1)
        {
            trimmed = trimmed.TrimEnd('/');
            if (trimmed.Length == 0)
            {
                return "/";
            }
        }

        return trimmed;
    }

    /// <summary>resolved 是否位于 directory 之内（防路径穿越）。两者都应为绝对路径。</summary>
    public static bool IsUnderDirectory(string directory, string resolved)
    {
        string dir = Path.GetFullPath(directory);
        string full = Path.GetFullPath(resolved);
        if (!dir.EndsWith(Path.DirectorySeparatorChar))
        {
            dir += Path.DirectorySeparatorChar;
        }

        return full.StartsWith(dir, Comparison);
    }
}

/// <summary>游戏名校验：写入 Steam 文件前拒绝空名与控制字符。</summary>
internal static class NameValidation
{
    public static void ValidateWritableName(string name, string context)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new SteamDataException($"{context}：名称为空。");
        }

        foreach (char c in name)
        {
            if (char.IsControl(c))
            {
                throw new SteamDataException($"{context}：名称包含控制字符 U+{(int)c:X4}。");
            }
        }
    }
}
