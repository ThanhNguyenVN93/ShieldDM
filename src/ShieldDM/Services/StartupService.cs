using System.Runtime.Versioning;
using Microsoft.Win32;

namespace ShieldDM.Services;

/// <summary>
/// Registers/unregisters ShieldDM to launch on Windows startup (--minimized)
/// with 2-tier fallback: HKCU\...\Run Registry -> User Startup folder.
/// </summary>
public sealed class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ShieldDM";

    public string SyncStartup(bool enable)
    {
        if (!OperatingSystem.IsWindows())
            return "Startup registration skipped (non-Windows).";

        string startupFolderFile = GetStartupFolderScriptPath();

        if (!enable)
        {
            TryDeleteRegistryValue();
            TryDeleteFile(startupFolderFile);
            return "Startup disabled (cleaned Registry & Startup folder).";
        }

        string command = BuildLaunchCommand();
        if (string.IsNullOrEmpty(command))
            return "Startup skipped (executable path not found).";

        // Tier 1: HKCU\Software\Microsoft\Windows\CurrentVersion\Run
        if (TrySetRegistryValue(command))
        {
            TryDeleteFile(startupFolderFile);
            return "Startup enabled via HKCU Run Registry.";
        }

        // Tier 2 Fallback: User Startup Folder (.cmd launcher)
        try
        {
            string? dir = Path.GetDirectoryName(startupFolderFile);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(startupFolderFile, $"@echo off\r\nstart \"\" {command}\r\n");
            return "Startup enabled via Startup folder fallback.";
        }
        catch (Exception ex)
        {
            return $"Startup registration skipped ({ex.Message}).";
        }
    }

    private static string BuildLaunchCommand()
    {
        string exePath = Path.Combine(AppContext.BaseDirectory, "ShieldDM.exe");
        if (File.Exists(exePath))
            return $"\"{exePath}\" --minimized";

        string dllPath = Path.Combine(AppContext.BaseDirectory, "ShieldDM.dll");
        if (File.Exists(dllPath))
            return $"\"dotnet\" \"{dllPath}\" --minimized";

        return string.Empty;
    }

    private static string GetStartupFolderScriptPath()
    {
        string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        return Path.Combine(startupDir, "ShieldDM.cmd");
    }

    [SupportedOSPlatform("windows")]
    private static bool TrySetRegistryValue(string command)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                         ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key is null) return false;
            key.SetValue(ValueName, command, RegistryValueKind.String);
            return true;
        }
        catch
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void TryDeleteRegistryValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch
        {
            // Ignore
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore
        }
    }
}
