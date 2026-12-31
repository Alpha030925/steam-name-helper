namespace SteamNameHelper.Core.Tests;

/// <summary>临时目录，Dispose 时递归删除。</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "steam-name-helper-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) =>
        System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    public string WriteFile(string relativePath, string content)
    {
        string fullPath = Combine(relativePath.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public string WriteBytes(string relativePath, byte[] bytes)
    {
        string fullPath = Combine(relativePath.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, bytes);
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // 测试清理失败不掩盖断言结果。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>VDF 文本转义：真实 Steam 文件中 Windows 路径以双反斜杠书写，测试插值路径时必须同样转义。</summary>
internal static class VdfText
{
    public static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
