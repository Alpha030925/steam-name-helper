using System.Diagnostics;
using Microsoft.Win32;

namespace SteamNameHelper.App.Services;

/// <summary>
/// Steam 安装目录定位（注册表）与 Steam 进程检测。运行期为 Windows 专属，
/// 所有调用均 try/catch，失败返回 null/false，由上层给出明确提示。
/// </summary>
public static class SteamLocator
{
    /// <summary>
    /// 依次读取 HKCU\Software\Valve\Steam 的 SteamPath、
    /// HKLM\SOFTWARE\WOW6432Node\Valve\Steam 与 HKLM\SOFTWARE\Valve\Steam 的 InstallPath。
    /// 返回第一个非空候选路径（有效性由 Core 的 SteamPaths.IsValidSteamRoot 校验）。
    /// </summary>
    public static string? DetectSteamPath()
    {
        return ReadRegistryValue(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath")
            ?? ReadRegistryValue(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
            ?? ReadRegistryValue(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
    }

    private static string? ReadRegistryValue(RegistryKey root, string subKey, string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(subKey);
            var value = key?.GetValue(valueName) as string;
            return NormalizePath(value);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>注册表中的 SteamPath 使用正斜杠，统一为反斜杠并去掉末尾分隔符。</summary>
    public static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var normalized = path.Trim().Trim('"').Replace('/', '\\');
        if (normalized.Length > 3)
        {
            normalized = normalized.TrimEnd('\\');
        }

        return normalized.Length == 0 ? null : normalized;
    }

    /// <summary>检测 Steam 客户端进程是否正在运行。</summary>
    public static bool IsSteamRunning()
    {
        try
        {
            var processes = Process.GetProcessesByName("steam");
            foreach (var process in processes)
            {
                process.Dispose();
            }

            return processes.Length > 0;
        }
        catch
        {
            return false;
        }
    }
}
