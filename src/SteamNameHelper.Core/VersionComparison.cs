namespace SteamNameHelper.Core;

/// <summary>
/// 语义化版本解析与比较，供应用内检查更新使用。
/// 支持可选的 v 前缀、缺省的次/修订号（1.5 视为 1.5.0）、
/// 预发布后缀（1.6.0-beta.1 &lt; 1.6.0）与构建元数据（+build，比较时忽略）。
/// 无法解析时返回 false，调用方应静默处理，不打扰用户。
/// </summary>
public static class VersionComparison
{
    /// <summary>解析版本字符串；成功返回 true 并输出规范化结果。</summary>
    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        // 构建元数据不参与比较。
        int plusIndex = value.IndexOf('+');
        if (plusIndex >= 0)
        {
            value = value[..plusIndex];
        }

        string core = value;
        string? prerelease = null;
        int dashIndex = value.IndexOf('-');
        if (dashIndex >= 0)
        {
            core = value[..dashIndex];
            prerelease = value[(dashIndex + 1)..];
            if (prerelease.Length == 0)
            {
                return false;
            }
        }

        string[] parts = core.Split('.');
        if (parts.Length is < 1 or > 3)
        {
            return false;
        }

        var numbers = new int[3];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out numbers[i]) || numbers[i] < 0)
            {
                return false;
            }
        }

        string[] prereleaseParts = [];
        if (prerelease is not null)
        {
            prereleaseParts = prerelease.Split('.');
            if (prereleaseParts.Any(part => part.Length == 0))
            {
                return false;
            }
        }

        version = new SemanticVersion(numbers[0], numbers[1], numbers[2], prereleaseParts);
        return true;
    }

    /// <summary>latest 是否比 current 新；任一无法解析时返回 false。</summary>
    public static bool IsNewer(string? latest, string? current)
    {
        return TryParse(latest, out var latestVersion)
               && TryParse(current, out var currentVersion)
               && latestVersion.CompareTo(currentVersion) > 0;
    }
}

/// <summary>规范化后的语义化版本：主.次.修订 + 预发布标识符序列。</summary>
public readonly record struct SemanticVersion(
    int Major,
    int Minor,
    int Patch,
    IReadOnlyList<string> Prerelease) : IComparable<SemanticVersion>
{
    public bool IsPrerelease => Prerelease.Count > 0;

    public int CompareTo(SemanticVersion other)
    {
        int result = Major.CompareTo(other.Major);
        if (result != 0)
        {
            return result;
        }

        result = Minor.CompareTo(other.Minor);
        if (result != 0)
        {
            return result;
        }

        result = Patch.CompareTo(other.Patch);
        if (result != 0)
        {
            return result;
        }

        // 正式版高于同号预发布版。
        if (!IsPrerelease && !other.IsPrerelease)
        {
            return 0;
        }

        if (!IsPrerelease)
        {
            return 1;
        }

        if (!other.IsPrerelease)
        {
            return -1;
        }

        int count = Math.Min(Prerelease.Count, other.Prerelease.Count);
        for (int i = 0; i < count; i++)
        {
            result = CompareIdentifier(Prerelease[i], other.Prerelease[i]);
            if (result != 0)
            {
                return result;
            }
        }

        // 前缀相同时，标识符更多的预发布版更高（如 alpha.1 > alpha）。
        return Prerelease.Count.CompareTo(other.Prerelease.Count);
    }

    private static int CompareIdentifier(string left, string right)
    {
        bool leftNumeric = int.TryParse(left, out int leftNumber);
        bool rightNumeric = int.TryParse(right, out int rightNumber);
        if (leftNumeric && rightNumeric)
        {
            return leftNumber.CompareTo(rightNumber);
        }

        // 数字标识符低于非数字标识符（semver 规范）。
        if (leftNumeric)
        {
            return -1;
        }

        if (rightNumeric)
        {
            return 1;
        }

        return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
    }

    public override string ToString()
    {
        string core = $"{Major}.{Minor}.{Patch}";
        return IsPrerelease ? $"{core}-{string.Join('.', Prerelease)}" : core;
    }
}
